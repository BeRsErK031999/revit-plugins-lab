using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Revit.IsoFields;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    internal static class CadTests
    {
        private static void Check(bool success, string message)
        {
            if (!success) throw new Exception(message);
        }

        private static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Invalid CAD request accepted.");
        }

        public static void Grips()
        {
            var plane = new GripPlane(default, new Vector(1, 0), false);
            GripCell Box(double x, double y, double w, double h) =>
                new() { P = GripGeometry.Box(new Rect(x, y, w, h)) };
            var cells = new List<GripCell> { Box(0, 0, 200, 400), Box(200, 0, 200, 100), Box(200, 100, 200, 100) };
            var patch = GripContours.Split(plane, cells).Single();
            Check(patch.Ring.Length == 6 && cells[0].Perimeter().Length == 6, "outer corners and T junctions");
            var edit = patch.Start(0);
            edit.Target = GripGeometry.Move(edit.Target, 1, 30);
            var moved = patch.Warp(edit);
            Check((moved[new Point(400, 100)] - new Point(430, 100)).Length < .001, "side midpoint");
            Check(moved[new Point(0, 400)] == new Point(0, 400), "fixed corner");
            Reject(() => GripGeometry.Move(edit.Target, 1, -250));
            var rectangle = GripGeometry.Box(new Rect(0, 0, 400, 500));
            var next = GripGeometry.Move(rectangle, 2, 100);
            Check((GripGeometry.Map(new Point(230, 150), rectangle, next) - new Point(230, 180)).Length < .001, "affine warp");
            var bevel = new[] { new Point(0, 0), new Point(500, 0), new Point(500, 200), new Point(200, 500), new Point(0, 500) };
            var chamfer = GripGeometry.Move(bevel, 2, 10);
            Check(Math.Abs(Vector.Multiply(chamfer[2] - bevel[2], GripGeometry.Normal(bevel, 2)) - 10) < .001 &&
                chamfer[2].X == 500 && chamfer[3].Y == 500, "offset inclined edge");
            var holed = new List<GripCell> { Box(0, 0, 300, 100), Box(0, 100, 100, 100),
                Box(200, 100, 100, 100), Box(0, 200, 300, 100), Box(300, 300, 50, 50) };
            var islands = GripContours.Split(plane, holed).ToArray();
            Check(islands.Length == 2 && islands[0].Ring.Length == 4, "hole or isolated vertex counted as exterior seam");
        }

        public static void Pairing()
        {
            var plane = new GripPlane(default, new Vector(1, 0), true);
            var r = new Rect(0, 100, 3000, 3450);
            var patch = GripContours.Split(plane, new List<GripCell> { new() { P = GripGeometry.Box(r) } }).Single();
            var host = new GripHost { Id = "w", Label = "Wall", Width = 200, Plane =
                new GripPlane(new CadPoint(3000, 10, 0), new Vector(-1, 0), true),
                Loops = new[] { GripGeometry.Box(new Rect(0, 100, 2900, 3200)) } };
            Check(GripHost.Matches(new[] { host }, new[] { patch }, 1).Count == 1, "wall match");
            Check(GripHost.Matches(new[] { host }, new[] { patch, patch }, 1).Count == 0, "ambiguous wall");
            var e = host.Align(patch, 0, true);
            Check(e.Plane.U.X == 1 && Math.Abs(e.Plane.World(e.Target[0]).X - 100) < .01, "wall flipped");
            var data = new CadSet { Files = new[] { "Wall.dxf" }, Edits = { e }, Copies = { [0] = "copy.dxf" } };
            var restored = CadSet.Read(data.Serialize());
            Check(restored.Linked(0) == "copy.dxf" && restored.Edits.Single().Host == "w" &&
                restored.Edits[0].Target.SequenceEqual(e.Target), "lost grips");
            var changed = restored.Edits[0];
            changed.Original[1] += new Vector(1, 0);
            Reject(() => patch.Warp(changed));
        }

        public static void Derivative()
        {
            var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var path = Path.Combine(root, "Slab.dxf");
                void Write(int rgb, int width)
                {
                    using var output = File.CreateText(path);
                    IsoDxf.WriteMosaic(output, 4, new[] { Tuple.Create(rgb, new[] { new PointMm(0, 0, 2000),
                        new PointMm(width, 0, 2000), new PointMm(width, 200, 2000), new PointMm(0, 200, 2000) }),
                        Tuple.Create(0x334455, new[] { new PointMm(600, 0, 100), new PointMm(800, 0, 100),
                            new PointMm(800, 200, 200), new PointMm(600, 200, 200) }) });
                }
                Write(0x001122, 400);
                var input = File.ReadAllBytes(path);
                var e = GripDrawing.Open(path, 1).Parts.Single().Start(0);
                e.Target = GripGeometry.Move(e.Target, 1, 20);
                e.Plane = new GripPlane(new CadPoint(.000000435, .000000056, 2000), new Vector(1, 0), false);
                var set = new CadSet { Files = new[] { path }, Unit = 1, Edits = { e } };
                string preview;
                using (var temp = new GripCopies())
                {
                    temp.Prepare(set, "", -1, true);
                    preview = set.Linked(0);
                    var result = GripDrawing.Open(preview, 1);
                    Check(result.Inclined == 1, "slanted face lost");
                    var p = result.Parts.Single();
                    Check(Math.Abs(p.Bounds.Width - 420) < .001 && p.Cells.Single().Color == 0x001122 && p.Plane.Origin.Z == 2000, "derivative");
                }
                Check(!File.Exists(preview) && File.ReadAllBytes(path).SequenceEqual(input), "preview changed source");
                using var files = new GripCopies { Keep = true };
                var project = Path.Combine(root, "Test.rvt");
                files.Prepare(set, project, -1, false);
                var copy = set.Linked(0);
                set = CadSet.Read(set.Serialize());
                files.Prepare(set, project, -1, false);
                Check(copy == set.Linked(0), "unstable derivative");
                Write(0x112233, 400);
                files.Prepare(set, project, -1, false);
                var current = GripDrawing.Open(set.Linked(0), 1).Parts.Single();
                Check(current.Cells.Single().Color == 0x112233 && Math.Abs(current.Bounds.Width - 420) < .001 && File.Exists(copy), "reload");
                Write(0x112233, 405);
                Reject(() => files.Prepare(set, project, -1, false));
            }
            finally { Directory.Delete(root, true); }
        }

        public static void Registration()
        {
            var set = new CadSet
            {
                Files = new[] { @"D:\Стены & плиты\Пример.dwg" }, Unit = 1000, ByPoints = true,
                Points = new[] { "100; 200; 0", "1000; 2000; 6000", "6100; 200; 0", "1000; 14000; 6000",
                    "100; 3200; 250,5", "-5000; 2000; 6501" }
            };
            var fixedScale = set.Registration();
            Check(Math.Abs(fixedScale.Angle - Math.PI / 2) < 1e-10 && fixedScale.Scale == 1, "fixed scale/yaw");
            Check((fixedScale.Forward(set.Point(2)) - set.Point(3)).Length == 6000, "residual was concealed");
            set.Proportional = true;
            var fit = set.Registration();
            Check(fit.Scale == 2 && (fit.Forward(set.Point(4)) - set.Point(5)).Length < 1e-6, "third point or Z scale");
            Check((fit.Inverse(set.Point(5)) - set.Point(4)).Length < 1e-6, "inverse");
            set.Dz = -250.5;
            var saved = CadSet.Read(set.Serialize());
            Check(saved.Id == set.Id && saved.Files.SequenceEqual(set.Files) && saved.Points.SequenceEqual(set.Points) &&
                saved.Unit == 1000 && saved.Proportional && saved.ByPoints && saved.Registration().Offset.Z == 5749.5, "lost settings");
            set.Points[5] = "";
            Reject(() => set.Registration());
            Reject(() => CadRegistration.Fit(default, new CadPoint(0, 0, 1000), default, set.Point(3), true));
            Reject(() => CadRegistration.Fit(default, set.Point(2), default, default, false));
            Reject(() => CadPoint.Parse("10;20"));
            Reject(() => CadPoint.Parse("NaN;20;0"));
            Reject(() => new CadRegistration(default, 0, -1));
            set.ByPoints = false;
            set.Turn = -90;
            set.Factor = 0.5;
            Check((set.Registration().Forward(new CadPoint(10, 0, 0)) - new CadPoint(0, -5, -250.5)).Length < 1e-6, "origin mode");
        }

        public static void Files()
        {
            var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                foreach (var name in new[] { "Plate_As_X1", "Plate_As_Y1", "Plate_As_X2", "Plate_As_Y2", "Wall_As_X", "Wall_As_Y", "Other" })
                    File.WriteAllText(Path.Combine(folder, name + ".dxf"), "0\nSECTION\n2\nHEADER\n  9\n$INSUNITS\n 70\n 4\n0\nENDSEC\n");
                var files = CadFiles.Folder(folder);
                Check(files.Length == 6 && Path.GetFileName(files[1]) == "Plate_As_X2.dxf" &&
                    Path.GetFileName(files[4]) == "Wall_As_X.dxf" && files.All(f => CadFiles.Units(f) == 4), "map order or units");
                var set = CadSet.Read(new CadSet { Files = files }.Serialize());
                Check(set.Files.SequenceEqual(files), "group round trip");
                File.WriteAllText(files[0], "0\nSECTION\n2\nHEADER\n0\nENDSEC\n");
                Check(CadFiles.Units(files[0]) == 0, "unknown unit");
                File.Delete(files[2]);
                Reject(() => CadFiles.Folder(folder));
            }
            finally { Directory.Delete(folder, true); }
        }
    }
}
