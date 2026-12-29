using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // One component in slab axes, all elevations. Nothing is clipped to the selected host.
    // The host supplies the rigid registration between LIRA and Revit internal coordinates.
    public static class IsoDxf
    {
        // Write adjusted geometry using the same tables, block owners and
        // handles as the spatial LIRA export. Coordinates are in the source unit.
        public static void WriteMosaic(TextWriter output, int units, IList<Tuple<int, PointMm[]>> faces)
        {
            if (faces.Count == 0) throw new InvalidDataException("Нет граней для записи.");
            var points = faces.SelectMany(f => f.Item2).ToArray();
            var level = new Level(points.Min(p => p.Z))
            {
                Left = points.Min(p => p.X), Right = points.Max(p => p.X),
                Bottom = points.Min(p => p.Y), Top = points.Max(p => p.Y), Layer = "LIRA"
            };
            var writer = new Drawing(output, null);
            writer.Begin(new[] { level }, faces.Count, CancellationToken.None, points.Max(p => p.Z), units);
            foreach (var face in faces) writer.Face(level, 7, face.Item1, face.Item2);
            writer.End();
        }

        private static readonly string[] Components = { "TOP_X", "TOP_Y", "BOTTOM_X", "BOTTOM_Y" };
        private static readonly int[] Aci = { 151, 142, 123, 71, 41, 20, 240 };
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static string Number(double n) { return n.ToString("G15", Inv); }

        private sealed class Level
        {
            internal readonly double Z;
            internal bool Unverified, Rotated;
            internal double Peak, Left = double.MaxValue, Right = double.MinValue;
            internal double Bottom = double.MaxValue, Top = double.MinValue;
            internal string Layer;
            internal double Size { get { return Math.Max(1, Math.Max(Right - Left, Top - Bottom) / 100); } }
            internal Level(double z) { Z = z; }

            internal void Measure(PointMm[] p, int count, IsoFace face, double value)
            {
                double sign = 0;
                for (int i = 0; i < count; ++i)
                {
                    double cross = IsoMap.Cross(p[i], p[(i + 1) % count], p[(i + 2) % count]);
                    if (!(Math.Abs(cross) > 1e-8) || double.IsInfinity(cross) || sign * cross < 0)
                        throw new InvalidDataException("Проверьте контур КЭ " + face.Id + " перед выгрузкой DXF.");
                    sign = cross;
                    Left = Math.Min(Left, p[i].X); Right = Math.Max(Right, p[i].X);
                    Bottom = Math.Min(Bottom, p[i].Y); Top = Math.Max(Top, p[i].Y);
                }
                Unverified |= face.AxisAligned && !face.Verified;
                Rotated |= !face.AxisAligned;
                if (face.AxisAligned) Peak = Math.Max(Peak, value);
            }
        }

        // Two linear passes, one summary per level and a reusable vertex buffer.
        // Leave the caller's writer open. Publish the temporary file only after success.
        public static void Write(TextWriter writer, IReadOnlyList<IsoFace> faces, SlabSnapshot slab,
            IsoRegistration transform, int layer, IsoScale scale, CancellationToken token)
        {
            if (writer == null) throw new ArgumentNullException("writer");
            if (slab == null) throw new ArgumentNullException("slab");
            if (transform == null) throw new ArgumentNullException("transform");
            if (scale == null) throw new ArgumentNullException("scale");
            if (layer < 0 || layer >= Components.Length) throw new ArgumentOutOfRangeException("layer");
            token.ThrowIfCancellationRequested();
            if (faces == null || faces.Count == 0 || faces.Count > IsoSource.Limit)
                throw new InvalidDataException("Для DXF требуется от 1 до 500 000 горизонтальных элементов.");
            int component = transform.Component(layer);
            double reference = slab.Origin.Z + slab.Thickness;
            if (!(slab.Thickness > 0) || double.IsNaN(reference) || double.IsInfinity(reference))
                throw new InvalidDataException("Проверьте отметку верха плиты.");
            var levels = new Dictionary<double, Level>();
            var points = new PointMm[4];
            foreach (var face in faces)
            {
                token.ThrowIfCancellationRequested();
                if (face == null) throw new InvalidDataException("В наборе КЭ обнаружена пустая запись.");
                Level z;
                if (!levels.TryGetValue(face.Z, out z))
                {
                    if (levels.Count >= 4096) throw new InvalidDataException("В DXF больше 4096 отметок.");
                    levels.Add(face.Z, z = new Level(reference + (face.Z - transform.Z)));
                }
                Project(face, slab, transform, points);
                z.Measure(points, face.X.Length, face, face.Value(component));
            }
            var ordered = levels.Values.OrderBy(x => x.Z).ToArray();
            string field = Components[layer];
            for (int i = 0; i < ordered.Length; ++i)
            {
                var z = ordered[i];
                z.Layer = "KR_AS_" + field + "_Z" + z.Z.ToString("0.###", Inv) + "_" + (i + 1).ToString("D3", Inv) +
                    (z.Unverified ? "_UNVERIFIED" : "");
            }
            var dxf = new Drawing(writer,scale);
            dxf.Begin(ordered, faces.Count, token);
            foreach (var face in faces)
            {
                token.ThrowIfCancellationRequested();
                Project(face, slab, transform, points);
                var z = levels[face.Z];
                // A SOLID stores the second edge in the opposite order to the perimeter.
                // For a triangle DXF requires the last vertex twice.
                dxf.Solid(z, face.AxisAligned ? scale.Bin(face.Value(component)) : -1, points[0], points[1],
                    points[face.X.Length - 1], points[2]);
            }
            foreach (var z in ordered)
            {
                token.ThrowIfCancellationRequested();
                dxf.Legend(z, field, scale);
            }
            token.ThrowIfCancellationRequested();
            dxf.End();
        }

        // Separate selected-plan export. Match the raster's geometric mask and
        // its bin order, including overlapping cells and the grey exclusions.
        public static void WritePlan(TextWriter writer,IsoMap map,int layer,IsoScale scale,CancellationToken cancel)
        {
            if(map==null || map.Slab.Key=="LIRA:All")
                throw new InvalidDataException("Для подрезки DXF нужна привязка к плите.");
            var slab=map.Slab;
            var faces=new List<IsoFace>();
            double z=map.Registration.Z;
            var windows=slab.Openings.Select(h=>new[]{new RectMm(0,0,h.X0,slab.Width),
                new RectMm(h.X1,0,slab.Length,slab.Width),new RectMm(h.X0,0,h.X1,h.Y0),
                new RectMm(h.X0,h.Y1,h.X1,slab.Width)}).ToArray();
            long work=0;
            foreach(var patch in map.Patches.OrderBy(p=>p.AxisAligned?scale.Bin(p.Cell.Value(layer)):7))
            {
                cancel.ThrowIfCancellationRequested();
                var c=patch.Cell;
                var polygons=new List<PointMm[]> {patch.Vertices};
                for(int i=0;i<windows.Length && polygons.Count!=0;i++)
                {
                    var h=slab.Openings[i];
                    if(h.X0>=c.X1 || h.X1<=c.X0 || h.Y0>=c.Y1 || h.Y1<=c.Y0)continue;
                    var next=new List<PointMm[]>();
                    foreach(var polygon in polygons)
                    {
                        if(++work>2000000)throw new InvalidDataException("Слишком много фрагментов после подрезки. Разделите выгрузку.");
                        cancel.ThrowIfCancellationRequested();
                        if(polygon.All(p=>p.X<=h.X0) || polygon.All(p=>p.X>=h.X1) ||
                           polygon.All(p=>p.Y<=h.Y0) || polygon.All(p=>p.Y>=h.Y1)){next.Add(polygon);continue;}
                        foreach(var region in windows[i])
                        {
                            var piece=IsoMap.Clip(polygon,region);
                            if(piece.Length>=3)next.Add(piece);
                        }
                    }
                    polygons=next;
                }
                foreach(var vertices in polygons)
                    for(int i=2;i<vertices.Length;i++)
                    {
                        var a=vertices[0];var b=vertices[i-1];var v=vertices[i];
                        if(IsoMap.Cross(a,b,v)<=1e-8)continue;
                        if(faces.Count>=IsoSource.Limit)throw new InvalidDataException("Для DXF плиты превышен лимит фрагментов.");
                        faces.Add(new IsoFace(patch.Id,z,new[]{a.X,b.X,v.X},new[]{a.Y,b.Y,v.Y},
                            c.TopX,c.TopY,c.BottomX,c.BottomY,map.Unverified==map.Rotated,patch.AxisAligned));
                    }
            }
            Write(writer,faces,slab,new IsoRegistration(0,0,z,0),layer,scale,cancel);
        }

        // 3DFACE uses WCS vertices in perimeter order. Unlike SOLID, this
        // preserves vertical planes and normals without an OCS conversion.
        public static void WriteWalls(TextWriter writer,IsoWalls source,double low,double high,int direction,
            WallFace side,IsoScale scale,SlabSnapshot slab,IsoRegistration transform,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if((slab==null)!=(transform==null))throw new InvalidDataException("Проверьте привязку стен.");
            var panels=source.Floor(low,high);
            string field="WALL_"+(direction==0?"X1":"Y1")+"_"+side.ToString().ToUpperInvariant();
            var bounds=new Level(slab==null?low:slab.Origin.Z+slab.Thickness+(low-transform.Z))
            {
                Layer="KR_VIEW_"+field+(source.Verified?"":"_UNVERIFIED")+(source.Skipped>0?"_PARTIAL":""),
                Unverified=!source.Verified
            };
            double upper=double.MinValue;
            var points=new PointMm[4];
            foreach(var face in panels)
            {
                cancel.ThrowIfCancellationRequested();
                bounds.Peak=Math.Max(bounds.Peak,face.Value(direction,side));
                PlaceWall(face,side,slab,transform,points);
                foreach(var p in points)
                {
                    bounds.Left=Math.Min(bounds.Left,p.X);bounds.Right=Math.Max(bounds.Right,p.X);
                    bounds.Bottom=Math.Min(bounds.Bottom,p.Y);bounds.Top=Math.Max(bounds.Top,p.Y);
                    upper=Math.Max(upper,p.Z);
                }
            }
            var drawing=new Drawing(writer,scale);
            drawing.Begin(new[]{bounds},panels.Length,cancel,upper);
            foreach(var face in panels)
            {
                cancel.ThrowIfCancellationRequested();
                PlaceWall(face,side,slab,transform,points);
                drawing.Wall(bounds,scale.Bin(face.Value(direction,side)),points);
            }
            drawing.Legend(bounds,field,scale);
            drawing.Note(bounds,"LOCAL AXES / VIEW ONLY / SKIPPED: "+source.Skipped.ToString(Inv));
            cancel.ThrowIfCancellationRequested();
            drawing.End();
        }
        static void PlaceWall(IsoWallPanel panel,WallFace side,SlabSnapshot slab,IsoRegistration transform,PointMm[] points)
        {
            for(int i=0;i<4;i++)
            {
                var p=panel.Point(Math.Min(i,panel.Nodes.Count-1),side);
                if(slab!=null)
                {
                    var q=transform.Local(p.X,p.Y,p.Z);
                    p=slab.ToWorld(new PointMm(q.X,q.Y,q.Z+slab.Thickness));
                }
                points[i]=p;
            }
        }

        private static void Project(IsoFace face, SlabSnapshot slab, IsoRegistration transform, PointMm[] points)
        {
            for (int i = 0; i < face.X.Length; ++i)
                points[i] = slab.ToWorld(transform.Local(face.X[i], face.Y[i], face.Z));
        }

        // ASCII DXF 2004: model-space ownership, millimetres, true colour + indexed fallback.
        private sealed class Drawing
        {
            private static readonly string[] Codes = Enumerable.Range(0, 421).Select(i => i.ToString(Inv) + "\r\n").ToArray();
            private readonly TextWriter writer;
            private int handle = 1;
            private string model;

            private readonly IsoScale palette;
            internal Drawing(TextWriter output,IsoScale scale) { writer = output; palette=scale; }

            private void Pair(int code, string value)
            {
                writer.Write(Codes[code]); writer.Write(value); writer.Write("\r\n");
            }

            private void Point(int index, double x, double y, double z)
            {
                Pair(10 + index, Number(x)); Pair(20 + index, Number(y)); Pair(30 + index, Number(z));
            }

            private void Section(string name) { Pair(0, "SECTION"); Pair(2, name); }
            private void Close() { Pair(0, "ENDSEC"); }

            private string Identity(string owner)
            {
                string id = (handle++).ToString("X", Inv);
                Pair(5, id); Pair(330, owner);
                return id;
            }

            private string Table(string name, int count)
            {
                Pair(0, "TABLE"); Pair(2, name);
                string id = Identity("0");
                Pair(100, "AcDbSymbolTable"); Pair(70, count.ToString(Inv));
                return id;
            }

            private string Record(string kind, string table, string subclass, string name)
            {
                Pair(0, kind);
                string id = Identity(table);
                Pair(100, "AcDbSymbolTableRecord"); Pair(100, subclass); Pair(2, name);
                if (kind != "BLOCK_RECORD") Pair(70, "0");
                return id;
            }

            private void Layer(string table, string name)
            {
                Record("LAYER", table, "AcDbLayerTableRecord", name);
                Pair(62, "7"); Pair(6, "Continuous"); Pair(370, "-3");
                if (palette == null) Pair(390, "0");
            }

            private void Block(string id, string name)
            {
                Pair(0, "BLOCK"); Identity(id); Pair(100, "AcDbEntity"); Pair(8, "0");
                Pair(100, "AcDbBlockBegin"); Pair(2, name); Pair(70, "0");
                Point(0, 0, 0, 0); Pair(3, name); Pair(1, "");
                Pair(0, "ENDBLK"); Identity(id); Pair(100, "AcDbEntity"); Pair(8, "0"); Pair(100, "AcDbBlockEnd");
            }

            internal void Begin(Level[] levels, int count, CancellationToken token,double? maxZ=null, int units=4)
            {
                double left = levels.Min(z => z.Left), right = levels.Max(z => z.Right + 62 * z.Size);
                double bottom = levels.Min(z => Math.Min(z.Bottom, z.Top - 27 * z.Size)), top = levels.Max(z => z.Top);
                Section("HEADER");
                Pair(9, "$ACADVER"); Pair(1, "AC1018");
                Pair(9, "$HANDSEED"); Pair(5, (count + 24 * levels.Length + 100).ToString("X", Inv));
                Pair(9, "$INSUNITS"); Pair(70, units.ToString(Inv));
                Pair(9, "$MEASUREMENT"); Pair(70, "1");
                Pair(9, "$FILLMODE"); Pair(70, "1");
                Pair(9, "$INSBASE"); Point(0, 0, 0, 0);
                Pair(9, "$EXTMIN"); Point(0, left, bottom, levels[0].Z);
                Pair(9, "$EXTMAX"); Point(0, right, top, maxZ??levels[levels.Length - 1].Z);
                Close();
                Section("CLASSES"); Close();
                Section("TABLES");
                string table = Table("VPORT", 1);
                Record("VPORT", table, "AcDbViewportTableRecord", "*Active");
                Pair(10, "0"); Pair(20, "0"); Pair(11, "1"); Pair(21, "1");
                Pair(12, Number((left + right) / 2)); Pair(22, Number((bottom + top) / 2));
                Point(6, 0, 0, 1); Point(7, 0, 0, 0);
                Pair(40, Number(1.1 * Math.Max(top - bottom, (right - left) / 1.33)));
                Pair(41, "1.33"); Pair(0, "ENDTAB");
                table = Table("LTYPE", 3);
                foreach (string name in new[] { "ByBlock", "ByLayer", "Continuous" })
                {
                    Record("LTYPE", table, "AcDbLinetypeTableRecord", name);
                    Pair(3, ""); Pair(72, "65"); Pair(73, "0"); Pair(40, "0");
                }
                Pair(0, "ENDTAB");
                table = Table("LAYER", levels.Length + 1);
                Layer(table, "0");
                foreach (var z in levels)
                {
                    token.ThrowIfCancellationRequested();
                    Layer(table, z.Layer);
                }
                Pair(0, "ENDTAB");
                table = Table("STYLE", 1);
                Record("STYLE", table, "AcDbTextStyleTableRecord", "Standard");
                Pair(40, "0"); Pair(41, "1"); Pair(50, "0"); Pair(71, "0"); Pair(42, "2.5");
                Pair(3, "txt"); Pair(4, ""); Pair(0, "ENDTAB");
                // The native CAD link reader requires the complete table set
                // and an explicit plot style handle even on a geometry-only DXF.
                if (palette == null)
                {
                    Table("VIEW", 0); Pair(0, "ENDTAB");
                    Table("UCS", 0); Pair(0, "ENDTAB");
                    Table("DIMSTYLE", 0); Pair(100, "AcDbDimStyleTable"); Pair(71, "0"); Pair(0, "ENDTAB");
                }
                table = Table("APPID", 1);
                Record("APPID", table, "AcDbRegAppTableRecord", "ACAD");
                Pair(0, "ENDTAB");
                table = Table("BLOCK_RECORD", 2);
                model = Record("BLOCK_RECORD", table, "AcDbBlockTableRecord", "*Model_Space");
                var paper = Record("BLOCK_RECORD", table, "AcDbBlockTableRecord", "*Paper_Space");
                Pair(0, "ENDTAB"); Close();
                Section("BLOCKS"); Block(model, "*Model_Space"); Block(paper, "*Paper_Space"); Close();
                Section("ENTITIES");
            }

            internal void End()
            {
                Close();
                Section("OBJECTS");
                Pair(0, "DICTIONARY"); Identity("0"); Pair(100, "AcDbDictionary"); Pair(281, "1");
                Close(); Pair(0, "EOF");
            }

            internal void Solid(Level z, int bin, PointMm a, PointMm b, PointMm c, PointMm d)
            {
                Pair(0, "SOLID"); Identity(model); Pair(100, "AcDbEntity"); Pair(8, z.Layer);
                Pair(62, (bin < 0 ? 8 : Aci[bin]).ToString(Inv));
                Pair(420, (bin < 0 ? IsoScale.RotatedColor : palette.Palette[bin]).ToString(Inv));
                Pair(100, "AcDbTrace");
                Point(0, a.X, a.Y, z.Z); Point(1, b.X, b.Y, z.Z);
                Point(2, c.X, c.Y, z.Z); Point(3, d.X, d.Y, z.Z);
            }

            internal void Wall(Level z,int bin,PointMm[] p)
            {
                Face(z, Aci[bin], palette.Palette[bin], p);
            }

            internal void Face(Level z, int aci, int rgb, PointMm[] p)
            {
                Pair(0,"3DFACE");Identity(model);Pair(100,"AcDbEntity");Pair(8,z.Layer);
                Pair(62,aci.ToString(Inv));Pair(420,rgb.ToString(Inv));
                Pair(100,"AcDbFace");
                for(int i=0;i<4;i++)Point(i,p[i].X,p[i].Y,p[i].Z);
                Pair(70,"0"); // keep boundaries visible in wireframe viewers
            }
            internal void Note(Level z,string text)
            {Text(z,z.Right+4*z.Size,z.Top-26*z.Size,z.Size,text);}

            private void Text(Level z, double x, double y, double h, string label)
            {
                Pair(0, "TEXT"); Identity(model); Pair(100, "AcDbEntity"); Pair(8, z.Layer);
                Pair(100, "AcDbText"); Point(0, x, y, z.Z); Pair(40, Number(h));
                Pair(1, label); Pair(7, "Standard"); Pair(100, "AcDbText");
            }

            internal void Legend(Level z, string field, IsoScale scale)
            {
                double h = z.Size, x = z.Right + 4 * h, y = z.Top - 1.5 * h;
                Text(z, x, y, h * 1.25, "As " + field.Replace('_', ' ') + " [cm2/m]");
                Text(z, x, y - 2.3 * h, h, "Z = " + z.Z.ToString("0.###", Inv) + " mm");
                Text(z, x, y - 4.5 * h, h, "MAX = " + z.Peak.ToString("G6", Inv));
                if (z.Unverified) Text(z, x, y - 6.7 * h, h, "UNVERIFIED - VIEW ONLY");
                if (z.Rotated) Text(z, x, y - 25 * h, h, "GREY = ROTATED AXES / NO GLOBAL As");
                var limits = scale.Limits;
                for (int i = 0; i <= limits.Length; ++i)
                {
                    double v = y - (9.5 + 2.35 * i) * h;
                    Solid(z, i, new PointMm(x, v, z.Z), new PointMm(x + 4 * h, v, z.Z),
                        new PointMm(x, v + 1.35 * h, z.Z), new PointMm(x + 4 * h, v + 1.35 * h, z.Z));
                    string range = i == limits.Length ? "> " + scale.Caption(i-1,Inv) :
                        (i == 0 ? "[0" : "(" + scale.Caption(i-1,Inv)) +
                        ", " + scale.Caption(i,Inv) + "]";
                    Text(z, x + 5.5 * h, v + 0.15 * h, h, range);
                }
            }
        }
    }
}
