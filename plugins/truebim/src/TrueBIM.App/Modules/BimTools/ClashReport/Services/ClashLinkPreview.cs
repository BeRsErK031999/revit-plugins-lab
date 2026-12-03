using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Autodesk.Revit.DB.ExternalService;

namespace TrueBIM.App.Modules.BimTools.ClashReport.Services;

// Temporary isolation accepts host IDs. Draw the linked participants in the host coordinate
// system so the rest of their link can stay hidden, without adding geometry to either model.
internal sealed class ClashLinkPreview : IDirectContext3DServer
{
    private static readonly ClashLinkPreview Server = new();
    private readonly Dictionary<Document, Scene> scenes = new();
    private readonly object sceneLock = new();
    private sealed record Scene(ElementId ViewId, BoundingBoxXYZ Bounds, IReadOnlyList<Batch> Batches);

    public static void Register(Document document)
    {
        var service = (MultiServerService)ExternalServiceRegistry.GetService(Server.GetServiceId());
        if (!service.IsRegisteredServerId(Server.GetServerId()))
        {
            service.AddServer(Server);
            document.Application.DocumentClosed += (_, _) =>
            {
                lock (Server.sceneLock)
                {
                    foreach (Document doc in Server.scenes.Keys.Where(d => !d.IsValidObject).ToList())
                        Server.Remove(doc);
                }
            };
        }
        var active = service.GetActiveServerIds();
        if (!active.Contains(Server.GetServerId()))
        {
            active.Add(Server.GetServerId());
            service.SetActiveServers(active);
        }
    }

    public static void Set(View3D view, BoundingBoxXYZ bounds, IReadOnlyList<Batch> batches)
    {
        lock (Server.sceneLock)
        {
            Server.Remove(view.Document);
            if (batches.Count > 0) Server.scenes[view.Document] = new Scene(view.Id, bounds, batches);
        }
    }

    private void Remove(Document document)
    {
        if (!scenes.TryGetValue(document, out var scene)) return;
        scenes.Remove(document);
        foreach (var batch in scene.Batches) batch.Dispose();
    }

    public static IReadOnlyList<Batch> Build(ClashEndpoint endpoint, Color color)
    {
        var batches = new List<Batch>();
        List<XYZ> points = new();
        void Flush()
        {
            if (points.Count == 0) return;
            batches.Add(new Batch(points, color));
            points = new List<XYZ>();
        }

        void ReadMesh(Mesh mesh, Transform transform)
        {
            for (int i = 0; i < mesh.NumTriangles; i++)
            {
                MeshTriangle triangle = mesh.get_Triangle(i);
                for (int j = 0; j < 3; j++)
                    points.Add(transform.OfPoint(triangle.get_Vertex(transform.HasReflection ? 2 - j : j)));
                // Indices in a DirectContext buffer are 16-bit.
                if (points.Count >= 30000) Flush();
            }
        }

        void ReadGeometry(GeometryElement geometry, Transform transform)
        {
            foreach (GeometryObject obj in geometry)
            {
                if (obj is Solid solid)
                    foreach (Face face in solid.Faces) ReadMesh(face.Triangulate(), transform);
                else if (obj is Mesh mesh)
                    ReadMesh(mesh, transform);
                else if (obj is GeometryInstance instance && instance.GetSymbolGeometry() is { } nested)
                    ReadGeometry(nested, transform.Multiply(instance.Transform));
            }
        }

        using Options options = new() { DetailLevel = ViewDetailLevel.Fine };
        if (endpoint.Element.get_Geometry(options) is { } geometry)
            ReadGeometry(geometry, endpoint.Link!.GetTotalTransform());
        Flush();
        return batches;
    }

    public bool CanExecute(View view)
    {
        lock (sceneLock)
            return view is View3D && scenes.TryGetValue(view.Document, out var scene)
                && view.Id == scene.ViewId && view.IsTemporaryHideIsolateActive();
    }

    public Outline? GetBoundingBox(View view)
    {
        lock (sceneLock)
            return scenes.TryGetValue(view.Document, out var scene) && scene.ViewId == view.Id
                ? new Outline(scene.Bounds.Min, scene.Bounds.Max) : null;
    }

    public void RenderScene(View view, DisplayStyle displayStyle)
    {
        lock (sceneLock)
        {
            if (!CanExecute(view)) return;
            foreach (var batch in scenes[view.Document].Batches)
            {
                if (DrawContext.IsInterrupted()) return;
                batch.Draw();
            }
        }
    }

    public Guid GetServerId() => new("AA114045-1272-4A80-AAC4-3451B3FF013B");
    public ExternalServiceId GetServiceId() => ExternalServices.BuiltInExternalServices.DirectContext3DService;
    public string GetName() => "TrueBIM · Элементы коллизии";
    public string GetDescription() => "Элементы RVT-связи на виде отчёта коллизий";
    public string GetVendorId() => "TrueBIM";
    public string GetApplicationId() => "";
    public string GetSourceId() => "";
    public bool UsesHandles() => false;
    public bool UseInTransparentPass(View view) => false;

    internal sealed class Batch : IDisposable
    {
        private readonly List<XYZ> points;
        private readonly Color color;
        private VertexBuffer? vertices;
        private IndexBuffer? indices;
        private VertexFormat? format;
        private EffectInstance? effect;

        internal Batch(List<XYZ> points, Color color)
        {
            this.points = points;
            this.color = color;
        }

        public void Dispose()
        {
            vertices?.Dispose();
            indices?.Dispose();
            format?.Dispose();
            effect?.Dispose();
        }

        internal void Draw()
        {
            if (vertices?.IsValid() != true || indices?.IsValid() != true || format?.IsValid() != true || effect?.IsValid() != true)
            {
                Dispose();
                int size = points.Count * VertexPositionColored.GetSizeInFloats();
                vertices = new VertexBuffer(size);
                vertices.Map(size);
                var stream = vertices.GetVertexStreamPositionColored();
                indices = new IndexBuffer(points.Count);
                indices.Map(points.Count);
                var triangles = indices.GetIndexStreamTriangle();
                XYZ light = new XYZ(-0.35, -0.65, 1).Normalize();
                for (int i = 0; i < points.Count; i += 3)
                {
                    XYZ normal = (points[i + 1] - points[i]).CrossProduct(points[i + 2] - points[i]).Normalize();
                    // Hidden-line views can have no material lighting. Keep faces distinguishable there too.
                    double shade = 0.55 + 0.45 * Math.Abs(normal.DotProduct(light));
                    using ColorWithTransparency faceColor = new((byte)(color.Red * shade), (byte)(color.Green * shade), (byte)(color.Blue * shade), 0);
                    for (int j = 0; j < 3; j++) stream.AddVertex(new VertexPositionColored(points[i + j], faceColor));
                    triangles.AddTriangle(new IndexTriangle(i, i + 1, i + 2));
                }
                vertices.Unmap();
                indices.Unmap();
                format = new VertexFormat(VertexFormatBits.PositionColored);
                effect = new EffectInstance(VertexFormatBits.PositionColored);
            }
            DrawContext.FlushBuffer(vertices, points.Count, indices, points.Count, format, effect,
                PrimitiveType.TriangleList, 0, points.Count / 3);
        }
    }
}
