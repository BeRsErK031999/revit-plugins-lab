using System;
using System.Collections.Generic;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;

namespace TrueBIM.Structures.Revit.IsoFields
{
    // Geometry-only derivative. Never resolve INSERTs, images or external paths.
    internal sealed class GripDrawing
    {
        public GripPatch[] Parts;
        public double Unit;

        private readonly List<Face> unchanged = new();
        public int Inclined => unchanged.Count;

        private sealed class Face
        {
            public CadPoint[] Points;
            public int Color;
        }

        public static GripDrawing Open(string file, double unit)
        {
            if (!Path.GetExtension(file).Equals(".dxf", StringComparison.OrdinalIgnoreCase) || unit <= 0)
                throw new InvalidDataException("Для подгонки нужен текстовый DXF ЛИРА с гранями 3DFACE и выбранными единицами.");
            var faces = new List<Face>();
            var fills = new List<(CadPoint Center, int Color)>();
            using (var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new StreamReader(stream, Encoding.ASCII))
            {
                bool inside = false, ended = false;
                string kind = "";
                var data = new List<(int Code, string Value)>();
                double Number(int code, double fallback = 0)
                {
                    var value = data.FirstOrDefault(d => d.Code == code).Value;
                    return value == null ? fallback : CadPoint.Number(value);
                }
                void Consume()
                {
                    int color = (int)Number(420, -1);
                    if (kind == "3DFACE")
                    {
                        if (faces.Count >= 350000) throw new InvalidDataException("Больше 350 000 граней. Выгрузите отдельный этаж.");
                        var vertices = new List<CadPoint>();
                        for (int i = 0; i < 4; i++)
                        {
                            if (!data.Any(d => d.Code == 10 + i)) break;
                            var p = new CadPoint(Number(10 + i) * unit, Number(20 + i) * unit, Number(30 + i) * unit);
                            if (vertices.All(v => (v - p).Length > .0001)) vertices.Add(p);
                        }
                        if (vertices.Count < 3) throw new InvalidDataException("В DXF есть грань без площади.");
                        faces.Add(new Face { Points = vertices.ToArray(), Color = color });
                    }
                    else if (kind == "HATCH" && color >= 0)
                    {
                        // LIRA solid edge loops are expressed in the hatch OCS.
                        double nx = Number(210), ny = Number(220), nz = Number(230, 1), h = Number(30);
                        bool verticalAxis = Math.Abs(nx) < 1.0 / 64 && Math.Abs(ny) < 1.0 / 64;
                        var ax = verticalAxis ? new CadPoint(nz, 0, -nx) : new CadPoint(-ny, nx, 0);
                        ax = Scale(ax, 1 / ax.Length);
                        var ay = new CadPoint(ny * ax.Z - nz * ax.Y, nz * ax.X - nx * ax.Z, nx * ax.Y - ny * ax.X);
                        var basis = new CadPoint(nx * h, ny * h, nz * h);
                        var pts = new List<CadPoint>();
                        for (int j = data.FindIndex(d => d.Code == 93) + 1; j > 0 && j + 1 < data.Count && data[j].Code != 97; j++)
                        {
                            if (data[j].Code != 10 || data[j + 1].Code != 20) continue;
                            var p = basis + Scale(ax, CadPoint.Number(data[j].Value)) +
                                Scale(ay, CadPoint.Number(data[j + 1].Value));
                            pts.Add(Scale(p, unit));
                        }
                        if (pts.Count >= 3) fills.Add((Center(pts), color));
                    }
                }
                while (reader.ReadLine() is string line && reader.ReadLine() is string value)
                {
                    if (!int.TryParse(line.Trim(), out int code))
                        throw new InvalidDataException("Ожидается текстовый DXF с кодами групп.");
                    if (!inside) { inside = code == 2 && value.Trim() == "ENTITIES"; continue; }
                    if (code == 0)
                    {
                        Consume();
                        data.Clear();
                        kind = value.Trim();
                        if (kind == "ENDSEC") { ended = true; break; }
                    }
                    else if (kind is "3DFACE" or "HATCH") data.Add((code, value));
                }
                if (!ended || faces.Count == 0) throw new InvalidDataException("В разделе ENTITIES нет читаемой мозаики 3DFACE.");
            }
            var drawing = new GripDrawing { Unit = unit };
            var planes = new Dictionary<string, (GripPlane Plane, List<GripCell> Cells)>();
            for (int i = 0; i < faces.Count; i++)
            {
                var face = faces[i];
                if (face.Color < 0 && fills.Count != 0)
                {
                    if (fills.Count != faces.Count || (Center(face.Points) - fills[i].Center).Length > .05)
                        throw new InvalidDataException("Порядок штриховок не соответствует граням. Выгрузите DXF с цветными 3DFACE.");
                    face.Color = fills[i].Color;
                }
                if (face.Color < 0 || face.Color > 0xffffff)
                    throw new InvalidDataException("Не определён RGB ячейки. Выгрузите цветные грани ЛИРА.");
                if (GripPlane.From(face.Points) is not GripPlane plane)
                {
                    drawing.unchanged.Add(face);
                    continue;
                }
                if (!planes.TryGetValue(plane.Key, out var item)) planes[plane.Key] = item = (plane, new List<GripCell>());
                item.Cells.Add(new GripCell { Index = i, Color = face.Color, P = face.Points.Select(item.Plane.Local).ToArray() });
            }
            drawing.Parts = planes.Values.SelectMany(p => GripContours.Split(p.Plane, p.Cells))
                .OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
            if (drawing.Parts.Length == 0)
                throw new InvalidDataException("В файле нет горизонтальных плит или вертикальных стен.");
            return drawing;
        }

        private static CadPoint Scale(CadPoint p, double scale) => new(p.X * scale, p.Y * scale, p.Z * scale);
        private static CadPoint Center(IEnumerable<CadPoint> p) => new(p.Average(v => v.X), p.Average(v => v.Y), p.Average(v => v.Z));

        public void Write(Stream stream, IList<GripEdit> edits)
        {
            var byKey = edits.ToDictionary(e => e.Key);
            if (edits.Any(edit => Parts.Count(part => part.Key == edit.Key) != 1))
                throw new InvalidDataException("После обновления DXF участок изменился или неоднозначен. Сбросьте его подгонку и укажите заново.");
            using var output = new StreamWriter(stream, Encoding.ASCII, 65536, true);
            var faces = new List<Tuple<int, PointMm[]>>();
            PointMm Vertex(CadPoint p) => new(p.X / Unit, p.Y / Unit, p.Z / Unit);
            void Face(int color, CadPoint a, CadPoint b, CadPoint c, CadPoint d) =>
                faces.Add(Tuple.Create(color, new[] { Vertex(a), Vertex(b), Vertex(c), Vertex(d) }));
            foreach (var part in Parts)
            {
                byKey.TryGetValue(part.Key, out var edit);
                var warp = edit == null ? null : part.Warp(edit);
                var plane = edit?.Plane ?? part.Plane;
                foreach (var cell in part.Cells)
                {
                    var perimeter = warp == null ? cell.P : cell.Perimeter();
                    var points = warp == null ? perimeter : perimeter.Select(p => warp[p]).ToArray();
                    var v = points.Select(plane.World).ToArray();
                    if (perimeter.Length == cell.P.Length)
                        Face(cell.Color, v[0], v[1], v[2], v[v.Length - 1]);
                    else
                    {
                        // Share subdivided edges with their neighbours after non-affine moves.
                        var mid = new Point(points.Average(p => p.X), points.Average(p => p.Y));
                        var center = plane.World(mid);
                        for (int i = 0; i < v.Length; i++)
                        {
                            int j = (i + 1) % v.Length;
                            if (GripGeometry.Cross(points[i] - mid, points[j] - mid) * GripGeometry.Area(cell.P) <= 0)
                                throw new InvalidDataException("Недопустимый сдвиг на стыке ячеек.");
                            Face(cell.Color, center, v[i], v[j], v[j]);
                        }
                    }
                }
            }
            foreach (var face in unchanged)
            {
                var v = face.Points;
                Face(face.Color, v[0], v[1], v[2], v[v.Length - 1]);
            }
            int units = Unit switch { 1000 => 6, 10 => 5, 25.4 => 1, 304.8 => 2, _ => 4 };
            IsoDxf.WriteMosaic(output, units, faces);
        }
    }
}
