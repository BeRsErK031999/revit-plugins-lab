using System;
using System.IO;
using System.Linq;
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
