using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Revit.IsoFields
{
    // One embedded, view-specific image per slab. The rasterizer has already
    // rotated the field in view coordinates, keeping the labels horizontal.
    internal static class IsoOverlay
    {
#if KR_REBAR_INTEGRATION_PROBE
        private static readonly Guid StorageId = new Guid("1ef95f3b-6552-43cf-be37-60b0636df9f8");
        private const string SchemaName = "KRRebarIsoOverlayProbeV1";
#else
        private static readonly Guid StorageId = new Guid("3171d16a-9567-4367-bf78-ef78e9c81ac8");
        private const string SchemaName = "KRRebarIsoOverlayV1";
#endif
        // The numerical map and the DXF can coexist on the same host and plan.
        // Never reinterpret a legacy numerical map as a drawing.
        private static readonly Guid DxfId = new Guid("38c9a9cb-2217-4e50-a7cc-f301e441644c");
        private const string DxfName = "TrueBimDxfPlanV1";
        private const double FeetPerMm = 1.0 / 304.8;
        private const double Tolerance = 0.01 * FeetPerMm;

        internal static double Angle(SlabSnapshot slab, View view)
        {
            ValidatePlan(view);
            var x = new XYZ(slab.AxisX.X, slab.AxisX.Y, 0);
            return Math.Atan2(x.DotProduct(view.UpDirection), x.DotProduct(view.RightDirection));
        }

        internal static bool Has(Floor floor, View view)
        {
            if (floor == null || !floor.IsValidObject || view == null || !view.IsValidObject ||
                !floor.Document.Equals(view.Document) || !Supported(view)) return false;
            return Find(floor, view, Storage(false)) != null;
        }

        internal static string Place(Floor floor, View view, SlabSnapshot slab, byte[] png,
                                     double widthMm, double heightMm, double offsetRightMm, double offsetUpMm,
                                     string field)
        {
            return Store(floor, view, slab, png, widthMm, heightMm, offsetRightMm, offsetUpMm, field, false);
        }

        internal static string Store(Floor floor, View view, SlabSnapshot slab, byte[] png,
                                     double widthMm, double heightMm, double offsetRightMm, double offsetUpMm,
                                     string field, bool dxf)
        {
            var doc = CheckTarget(floor, view);
            var current = SlabReader.Read(floor);
            if (slab == null || !SameSlab(current, slab))
                throw new InvalidOperationException("Плита изменилась. Откройте предпросмотр изополя заново.");
            if (!Visible(floor, view))
                throw new InvalidOperationException("Плита не видна на плане. Проверьте уровень, секущий диапазон и видимость категории.");
            if (string.IsNullOrWhiteSpace(field) || field.Length > 256)
                throw new InvalidOperationException("Уточните название изополя.");
            CheckPng(png);
            var bounds = new Bounds(current, view, widthMm, heightMm, offsetRightMm, offsetUpMm,
                Size(png, 16), Size(png, 20));
            var schema = Storage(true, dxf);
            var old = Find(floor, view, schema);
            string digest;
            using (var sha = SHA256.Create()) digest = Convert.ToBase64String(sha.ComputeHash(png));
            string subject = dxf ? "Изображение DXF" : "Изополе";
            if (old != null)
            {
                CheckOwned(old, schema);
                if (old.IsHidden(view))
                    throw new InvalidOperationException("Подложка скрыта вручную. Включите её видимость на плане перед обновлением.");
                using (var tag = ModelStorage.Read(old, schema))
                    if (tag.Get<string>("Png") == digest && tag.Get<string>("Field") == field &&
                        bounds.Matches(old) && Visible(old, view))
                        return subject + " уже совпадает с предпросмотром. Изменений нет." + bounds.CropNotice;
            }

            // Revit reads from a path. Open a unique file exclusively for writing,
            // then hold it read-only and hash it again before calling ImageType.Create.
            var path = Path.Combine(Path.GetTempPath(), "KR-As-" + Guid.NewGuid().ToString("N") + ".png");
            bool created = false;
            try
            {
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    output.Write(png, 0, png.Length);
                }
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var options = new ImageTypeOptions(path, false, ImageTypeSource.Import))
                {
                    using (var sha = SHA256.Create())
                        if (Convert.ToBase64String(sha.ComputeHash(input)) != digest)
                            throw new InvalidOperationException("Изображение изменилось после предпросмотра.");
                    if (!options.IsValid(doc))
                        throw new InvalidOperationException("Revit не смог прочитать изображение изополя.");
                    ImageInstance image = null;
                    new AtomicUpdate(dxf ? "TrueBIM · КР — подложка DXF" : "TrueBIM · КР — изополе на плане", "Разместить подложку", "Проверить привязку")
                        .Run(doc, delegate
                        {
                            if (old != null) DeleteOwned(doc, old, schema);
                            var type = ImageType.Create(doc, options);
                            if (type == null || type.Source != ImageTypeSource.Import ||
                                type.WidthInPixels != Size(png, 16) || type.HeightInPixels != Size(png, 20))
                                throw new InvalidOperationException("Размер изображения изменился при импорте в Revit.");
                            using (var placement = new ImagePlacementOptions(bounds.Center, BoxPlacement.Center))
                                image = ImageInstance.Create(doc, view, type.Id, placement);
                            image.DrawLayer = DrawLayer.Foreground;
                            image.LockProportions = false;
                            image.Width = bounds.Width;
                            image.Height = bounds.Height;
                            image.LockProportions = true;
                            image.SetLocation(bounds.Center, BoxPlacement.Center);
                        }, delegate
                        {
                            bounds.Verify(image);
                            var type = (ImageType)doc.GetElement(image.GetTypeId());
                            using (var tag = new Entity(schema))
                            {
                                tag.Set<string>("Host", floor.UniqueId);
                                tag.Set<string>("Plan", view.UniqueId);
                                tag.Set<string>("Image", image.UniqueId);
                                tag.Set<string>("Type", type.UniqueId);
                                tag.Set<string>("Field", field);
                                tag.Set<string>("Png", digest);
                                tag.Set<string>("Geometry", Geometry(image));
                                tag.Set<string>("Pixels", Pixels(type));
                                tag.Set<string>("Dependents", string.Join("|", Children(image, type)
                                    .Select(child => child.UniqueId).OrderBy(key => key, StringComparer.Ordinal)));
                                image.SetEntity(tag);
                            }
                        }, delegate
                        {
                            bounds.Verify(image);
                            var stored = Find(floor, view, schema);
                            if (stored == null || stored.Id != image.Id || !Visible(image, view))
                                throw new InvalidOperationException("Изополе не видно на плане. Проверьте видимость растровых изображений и границы обрезки.");
                        });
                }
            }
            finally
            {
                if (created)
                {
                    try { File.Delete(path); }
                    catch (IOException ex) { Log.Error("iso.temp", ex); }
                    catch (UnauthorizedAccessException ex) { Log.Error("iso.temp", ex); }
                }
            }
            return subject + (old == null ? " добавлено" : " обновлено") + " на плане «" + view.Name + "»." +
                bounds.CropNotice;
        }

        internal static string Remove(Floor floor, View view)
        {
            return Erase(floor, view, false);
        }

        internal static string Erase(Floor floor, View view, bool dxf)
        {
            var doc = CheckTarget(floor, view);
            var schema = Storage(false, dxf);
            var image = Find(floor, view, schema);
            if (image == null) return dxf ? "Для этой плиты на плане нет подложки DXF." : "На этом плане нет изополя TrueBIM · КР для выбранной плиты.";
            CheckOwned(image, schema);
            new AtomicUpdate(dxf ? "TrueBIM · КР — снять DXF" : "TrueBIM · КР — снять изополе", "Снять подложку", "Проверить удаление")
                .Run(doc, delegate { DeleteOwned(doc, image, schema); }, delegate { }, delegate
                {
                    if (Find(floor, view, schema) != null)
                        throw new InvalidOperationException("Не удалось подтвердить удаление изополя.");
                });
            return (dxf ? "Изображение DXF" : "Изополе") + " снято с плана «" + view.Name + "».";
        }

        internal static bool Supported(View view)
        {
            return view is ViewPlan && !view.IsTemplate &&
                (view.ViewType == ViewType.FloorPlan || view.ViewType == ViewType.EngineeringPlan) &&
                view.RightDirection.CrossProduct(view.UpDirection).Z > 1.0 - 1e-8 &&
                view.GetPrimaryViewId() == ElementId.InvalidElementId && ImageInstance.IsValidView(view);
        }

        private static void ValidatePlan(View view)
        {
            if (view == null || !view.IsValidObject || !Supported(view))
                throw new InvalidOperationException("Откройте независимый план этажа или несущих конструкций с направлением взгляда сверху.");
        }

        private static Document CheckTarget(Floor floor, View view)
        {
            ValidatePlan(view);
            var doc = view.Document;
            if (floor == null || !floor.IsValidObject || !floor.Document.Equals(doc) ||
                doc.IsLinked || doc.IsFamilyDocument || doc.IsReadOnly || doc.IsModifiable || AtomicUpdate.IsPending)
                throw new InvalidOperationException("Проверьте плиту и доступ к записи на выбранном плане.");
            CheckCurrent(floor);
            CheckCurrent(view);
            return doc;
        }

        private static void CheckCurrent(Element item)
        {
            var doc = item.Document;
            if (!doc.IsWorkshared) return;
            var state = WorksharingUtils.GetModelUpdatesStatus(doc, item.Id);
            if (state == ModelUpdatesStatus.DeletedInCentral || state == ModelUpdatesStatus.UpdatedInCentral)
                throw new InvalidOperationException("Данные на сервере изменились. Обновите модель и снова откройте предпросмотр.");
        }

        private static bool Visible(Element item, View view)
        {
            using (var collector = new FilteredElementCollector(item.Document, view.Id))
            using (var filter = new ElementIdSetFilter(new[] { item.Id }))
                return collector.WherePasses(filter).FirstElementId() == item.Id;
        }

        internal static bool SameSlab(SlabSnapshot a, SlabSnapshot b)
        {
            const double epsilon = SlabGeometry.Epsilon;
            if (a.Key != b.Key || Math.Abs(a.Length - b.Length) > epsilon || Math.Abs(a.Width - b.Width) > epsilon ||
                Math.Abs(a.Thickness - b.Thickness) > epsilon || !SamePoint(a.Origin, b.Origin, epsilon) ||
                !SamePoint(a.AxisX, b.AxisX, 1e-9) || !SamePoint(a.AxisY, b.AxisY, 1e-9) ||
                !a.IsRectangular || !b.IsRectangular || a.Openings.Count != b.Openings.Count) return false;
            for (int i = 0; i < a.Openings.Count; i++)
            {
                var x = a.Openings[i];
                var y = b.Openings[i];
                if (Math.Abs(x.X0 - y.X0) > epsilon || Math.Abs(x.X1 - y.X1) > epsilon ||
                    Math.Abs(x.Y0 - y.Y0) > epsilon || Math.Abs(x.Y1 - y.Y1) > epsilon) return false;
            }
            return true;
        }

        private static bool SamePoint(PointMm a, PointMm b, double epsilon)
        {
            return Math.Abs(a.X - b.X) <= epsilon && Math.Abs(a.Y - b.Y) <= epsilon && Math.Abs(a.Z - b.Z) <= epsilon;
        }

        private sealed class Bounds
        {
            internal readonly XYZ Center;
            internal readonly double Width, Height;
            internal readonly string CropNotice = "";
            private readonly View view;
            internal Bounds(SlabSnapshot slab, View plan, double width, double height, double dx, double dy,
                            int pixelsX, int pixelsY)
            {
                if (!(width > 0 && height > 0 && width <= 9000000 && height <= 9000000 &&
                    Math.Abs(dx) <= width / 2 && Math.Abs(dy) <= height / 2))
                    throw new InvalidOperationException("Недопустимый размер или отступ изображения на плане.");
                view = plan;
                var angle = Angle(slab, view);
                var c = Math.Abs(Math.Cos(angle));
                var s = Math.Abs(Math.Sin(angle));
                double pixel = Math.Max(width / pixelsX, height / pixelsY);
                if (Math.Abs(width * pixelsY - height * pixelsX) > Math.Max(width, height) + 1e-6 ||
                    c * slab.Length + s * slab.Width + 2 * Math.Abs(dx) > width + pixel ||
                    s * slab.Length + c * slab.Width + 2 * Math.Abs(dy) > height + pixel)
                    throw new InvalidOperationException("Изображение и габариты плиты в проекции не совпали. Обновите предпросмотр.");
                Width = width * FeetPerMm;
                Height = height * FeetPerMm;
                var origin = slab.ToWorld(new PointMm(slab.Length / 2, slab.Width / 2, 0));
                Center = new XYZ(origin.X, origin.Y, origin.Z) * FeetPerMm +
                    view.RightDirection * (dx * FeetPerMm) + view.UpDirection * (dy * FeetPerMm);
                if (!view.CropBoxActive) return;
                using (var region = view.GetCropRegionShapeManager())
                using (var box = view.CropBox)
                {
                    if (region.Split)
                        throw new InvalidOperationException("Для совмещения изополя нужен план без разрывов области обрезки.");
                    var p = box.Transform.Inverse.OfPoint(Center);
                    if (region.ShapeSet || p.X - Width / 2 < box.Min.X || p.X + Width / 2 > box.Max.X ||
                        p.Y - Height / 2 < box.Min.Y || p.Y + Height / 2 > box.Max.Y)
                        CropNotice = " Проверьте область обрезки вида. Она может скрыть часть изополя или легенду.";
                }
            }

            internal bool Matches(ImageInstance image)
            {
                if (image == null || !image.IsValidObject || image.OwnerViewId != view.Id ||
                    image.DrawLayer != DrawLayer.Foreground || Math.Abs(image.Width - Width) > Tolerance ||
                    Math.Abs(image.Height - Height) > Tolerance) return false;
                var right = view.RightDirection * (Width / 2);
                var up = view.UpDirection * (Height / 2);
                return Near(image.GetLocation(BoxPlacement.Center), Center) &&
                       Near(image.GetLocation(BoxPlacement.BottomLeft), Center - right - up) &&
                       Near(image.GetLocation(BoxPlacement.TopRight), Center + right + up);
            }

            private static bool Near(XYZ a, XYZ b)
            {
                return Math.Abs(a.X - b.X) <= Tolerance && Math.Abs(a.Y - b.Y) <= Tolerance;
            }

            internal void Verify(ImageInstance image)
            {
                if (!Matches(image))
                    throw new InvalidOperationException("Масштаб или расположение изополя в Revit не совпали с предпросмотром. Запись отменена.");
            }
        }

        private static Schema Storage(bool create, bool dxf = false)
        {
            var key = dxf ? DxfId : StorageId;
            var nameOfSchema = dxf ? DxfName : SchemaName;
            var schema = Schema.Lookup(key);
            if (schema == null && create)
            {
                using (var builder = new SchemaBuilder(key))
                {
                    builder.SetSchemaName(nameOfSchema);
                    ModelStorage.Configure(builder);
                    foreach (var name in new[] { "Host", "Plan", "Image", "Type", "Field", "Png", "Geometry", "Pixels", "Dependents" })
                        builder.AddSimpleField(name, typeof(string));
                    schema = builder.Finish();
                }
            }
            return ModelStorage.Resolve(schema, key, nameOfSchema);
        }

        internal static string DxfField(Floor floor, View view)
        {
            var schema = Storage(false, true);
            var image = Find(floor, view, schema);
            if (image == null) return null;
            using (var tag = ModelStorage.Read(image, schema)) return tag.Get<string>("Field");
        }

        internal static IEnumerable<KeyValuePair<string,string>> DxfHosts(View view)
        {
            var schema = Storage(false, true);
            if (schema == null) yield break;
            using (var collector = new FilteredElementCollector(view.Document))
            using (var filter = new ExtensibleStorageFilter(schema.GUID))
            foreach (var image in collector.WherePasses(filter).OwnedByView(view.Id).OfType<ImageInstance>())
            using (var tag = ModelStorage.Read(image, schema))
                if (tag != null && tag.IsValid() && tag.Get<string>("Plan") == view.UniqueId &&
                    tag.Get<string>("Image") == image.UniqueId)
                    yield return new KeyValuePair<string,string>(tag.Get<string>("Host"), tag.Get<string>("Field"));
        }

        private static ImageInstance Find(Floor floor, View view, Schema schema)
        {
            if (schema == null) return null;
            ImageInstance result = null;
            foreach (var source in ModelStorage.Sources(schema))
            using (var collector = new FilteredElementCollector(view.Document))
            using (var filter = new ExtensibleStorageFilter(source.GUID))
            {
                foreach (var image in collector.WherePasses(filter).OwnedByView(view.Id).OfType<ImageInstance>())
                using (var tag = ModelStorage.Read(image, schema))
                {
                    if (tag == null || !tag.IsValid() || tag.Get<string>("Host") != floor.UniqueId ||
                        tag.Get<string>("Plan") != view.UniqueId || tag.Get<string>("Image") != image.UniqueId) continue;
                    if (result != null && result.Id != image.Id)
                        throw new InvalidOperationException("У плиты несколько изополей на одном плане. Проверьте изображения.");
                    result = image;
                }
            }
            return result;
        }

        private static void CheckOwned(ImageInstance image, Schema schema)
        {
            CheckCurrent(image);
            using (var tag = ModelStorage.Read(image, schema))
            {
                var type = image.Document.GetElement(image.GetTypeId()) as ImageType;
                if (type != null) CheckCurrent(type);
                if (image.Pinned || image.GroupId != ElementId.InvalidElementId ||
                    type == null || type.UniqueId != tag.Get<string>("Type") || type.Source != ImageTypeSource.Import ||
                    Geometry(image) != tag.Get<string>("Geometry") || Pixels(type) != tag.Get<string>("Pixels"))
                    throw new InvalidOperationException("Подложка изменена вручную, закреплена или входит в группу. Проверьте изображение на плане.");
            }
        }

        // Revit may delete its own auxiliary records along with a raster. Only
        // accept children identified when the image and its new type were created.
        private static IEnumerable<Element> Children(ImageInstance image, ImageType type)
        {
            var doc = image.Document;
            return image.GetDependentElements(null).Concat(type.GetDependentElements(null))
                .Distinct().Where(id => id != image.Id && id != type.Id)
                .Select(id => doc.GetElement(id)).Where(child => child != null && !(child is ImageInstance));
        }

        private static void DeleteOwned(Document doc, ImageInstance image, Schema schema)
        {
            var id = image.Id;
            var type = image.GetTypeId();
            // The type may also be used by a manually copied image on another plan.
            bool shared;
            using (var collector = new FilteredElementCollector(doc))
                shared = collector.OfClass(typeof(ImageInstance)).Cast<ImageInstance>()
                    .Any(x => x.Id != id && x.GetTypeId() == type);
            var expected = new HashSet<ElementId> { id };
            if (!shared) expected.Add(type);
            var allowed = new HashSet<ElementId>(expected);
            using (var tag = ModelStorage.Read(image, schema))
            {
                var original = new HashSet<string>(tag.Get<string>("Dependents").Split('|'));
                foreach (var child in Children(image, (ImageType)doc.GetElement(type)))
                    if (original.Contains(child.UniqueId)) allowed.Add(child.Id);
            }
            var removed = doc.Delete(expected);
            if (!allowed.IsSupersetOf(removed) || !expected.IsSubsetOf(removed))
                throw new InvalidOperationException("Удаление слоя влияет на другие элементы. Запись отменена.");
        }

        private static string Geometry(ImageInstance image)
        {
            var a = image.GetLocation(BoxPlacement.BottomLeft);
            var b = image.GetLocation(BoxPlacement.TopRight);
            var comment = image.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
            return string.Format(CultureInfo.InvariantCulture, "{0:F7}|{1:F7}|{2:F7}|{3:F7}|{4:F7}|{5:F7}|{6}|{7}|{8}",
                a.X, a.Y, b.X, b.Y, image.Width, image.Height, image.DrawLayer, image.LockProportions,
                comment == null ? "" : comment.AsString());
        }

        // Hash normalized rows in bounded strips so a user reload of the same size
        // is detected without allocating a second bitmap-sized managed buffer.
        private static string Pixels(ImageType type)
        {
            CheckSize(type.WidthInPixels, type.HeightInPixels);
            using (var bitmap = type.GetImage())
            using (var sha = new SHA256CryptoServiceProvider())
            {
                if (bitmap == null) throw new InvalidOperationException("Не удалось проверить изображение изополя.");
                var data = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int stride = bitmap.Width * 4;
                    var row = new byte[stride];
                    for (int y = 0; y < bitmap.Height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, stride);
                        sha.TransformBlock(row, 0, stride, row, 0);
                    }
                    sha.TransformFinalBlock(row, 0, 0);
                    return bitmap.Width + "x" + bitmap.Height + "/" + Convert.ToBase64String(sha.Hash);
                }
                finally { bitmap.UnlockBits(data); }
            }
        }

        private static void CheckPng(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 45 || bytes.Length > 84 * 1024 * 1024 ||
                !bytes.Take(16).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82 }))
                throw new InvalidOperationException("Ожидалось изображение PNG для изополя.");
            CheckSize(Size(bytes, 16), Size(bytes, 20));
        }

        private static void CheckSize(int width, int height)
        {
            if (width <= 0 || height <= 0 || width > 8192 || height > 8192 || width * height > 20000000)
                throw new InvalidOperationException("Слишком крупное или пустое изополе. Уменьшите разрешение.");
        }

        private static int Size(byte[] bytes, int i)
        {
            return (bytes[i] << 24) | (bytes[i + 1] << 16) | (bytes[i + 2] << 8) | bytes[i + 3];
        }
    }
}
