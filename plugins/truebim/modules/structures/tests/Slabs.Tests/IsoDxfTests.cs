using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    internal static class IsoDxfTests
    {
        private static readonly SlabSnapshot Slab = new SlabSnapshot("k", "DXF", 1500, 800, 200, null,
            new PointMm(10000, -3000, 1200), new PointMm(0, 1, 0), new PointMm(-1, 0, 0));
        private static readonly IsoScale Scale = new IsoScale(0.1, 1.3, 3, 5, 7, 9);
        private static readonly IsoFace[] Faces = {
            new IsoFace(1, 400, new double[] {100, 200, 200, 100}, new double[] {50, 50, 100, 100},
                0.1, 12.5, 1.3, 7, true),
            // Outside the slab footprint and on a different floor. The full export must retain it.
            new IsoFace(2, 3400, new double[] {2500, 2520, 2500}, new double[] {50, 50, 100},
                14.777, 0.1, 2.1, 3.2, false)
        };

        private static void Require(bool ok, string detail)
        {
            if (!ok) throw new Exception("DXF: " + detail);
        }

        private static void Write(TextWriter writer, IsoFace[] faces, int turn, int layer, CancellationToken token)
        {
            IsoDxf.Write(writer, faces, Slab, new IsoRegistration(100, 50, 400, turn), layer, Scale, token);
        }

        private static List<Dictionary<int, string>> Read(int turn, int layer)
        {
            var output = new StringWriter(CultureInfo.GetCultureInfo("ru-RU"));
            Write(output, Faces, turn, layer, CancellationToken.None);
            string text = output.ToString();
            Require(text.All(c => c < 128) && text.EndsWith("0\r\nEOF\r\n", StringComparison.Ordinal), "ASCII, EOF");
            Require(text.Contains("$INSUNITS\r\n70\r\n4\r\n") && text.Contains("AC1018"), "mm, DXF 2004");

            var rows = new List<Dictionary<int, string>>();
            using (var input = new StringReader(text))
            {
                string key;
                while ((key = input.ReadLine()) != null)
                {
                    int code = int.Parse(key, CultureInfo.InvariantCulture);
                    string value = input.ReadLine();
                    Require(value != null, "missing value");
                    if (code == 0) rows.Add(new Dictionary<int, string>());
                    rows[rows.Count - 1][code] = value;
                }
            }

            var handles = new HashSet<string>();
            foreach (var r in rows.Where(r => r[0] != "SECTION" && r.ContainsKey(5)))
                Require(handles.Add(r[5]), "duplicate handle");
            foreach (var r in rows.Where(r => r.ContainsKey(330)))
                Require(r[330] == "0" || handles.Contains(r[330]), "unknown owner");
            string model = rows.Single(r => r[0] == "BLOCK_RECORD" && r[2] == "*Model_Space")[5];
            var layers = rows.Where(r => r[0] == "LAYER" && r[2] != "0").ToArray();
            Require(layers.Length == 2 && layers.All(r => r[70] == "0" && int.Parse(r[62]) > 0),
                "one enabled layer per level");
            var items = rows.Where(r => r[0] == "SOLID" || r[0] == "TEXT").ToList();
            Require(items.All(r => r[330] == model && layers.Any(l => l[2] == r[8])), "entity ownership");
            return items;
        }

        internal static void Run()
        {
            var rows = Read(1, 0);
            var solids = rows.Where(r => r[0] == "SOLID").ToArray();
            Require(solids.Length == 2 + 2 * 7, "mesh + two legends");
            var quad = solids[0];
            var tri = solids[1];
            Require(quad[8].Contains("TOP_X_Z1400") && !quad[8].Contains("UNVERIFIED"), "verified Z");
            Require(tri[8].Contains("Z4400") && tri[8].Contains("UNVERIFIED"), "unverified Z");
            Require(Enumerable.Range(30, 4).All(i => quad[i] == "1400" && tri[i] == "4400"), "world Z");
            Require(quad[10] == "10000" && quad[20] == "-3000" && quad[11] == "10100" &&
                quad[21] == "-3000" && quad[12] == "10000" && quad[22] == "-2950" &&
                quad[13] == "10100" && quad[23] == "-2950", "registration or swapped SOLID corners");
            Require(tri[10] == "12400" && tri[12] == tri[13] && tri[22] == tri[23], "third corner repeated");
            Require(int.Parse(quad[420]) == IsoScale.Colors[6] && int.Parse(tri[420]) == IsoScale.Colors[0],
                "odd turn swaps component, inclusive boundary and overflow");
            Require(solids.All(s => int.Parse(s[62]) > 0 && int.Parse(s[62]) <= 255), "indexed colours");
            Require(solids.Skip(2).Take(7).Select(s => int.Parse(s[420])).SequenceEqual(IsoScale.Colors),
                "legend colours");
            var texts = rows.Where(r => r[0] == "TEXT").ToArray();
            Require(texts.Single(r => r[1].Contains("UNVERIFIED"))[8] == tri[8], "warning label");
            Require(texts.Any(r => r[1].Contains("cm2/m")) && texts.Any(r => r[1] == "MAX = 12.5") &&
                texts.Any(r => r[1] == "> 9") && texts.Any(r => r[1] == "(0.1, 1.3]"), "legend values");
            var lower = Read(0, 2).First(r => r[0] == "SOLID");
            Require(lower[8].Contains("BOTTOM_X") && int.Parse(lower[420]) == IsoScale.Colors[1] &&
                lower[11] == "10000" && lower[21] == "-2900", "slab rotation and lower component");

            var output = new StringWriter();
            bool cancelled = false;
            try { Write(output, Faces, 0, 0, new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            Require(cancelled && output.ToString().Length == 0, "pre-cancelled export");
            bool rejected = false;
            var bow = new IsoFace(3, 0, new double[] {0, 1, 1, 0}, new double[] {0, 1, 0, 1}, 0, 0, 0, 0, true);
            try { Write(output, new[] { Faces[0], bow }, 0, 0, CancellationToken.None); }
            catch (InvalidDataException) { rejected = true; }
            Require(rejected && output.ToString().Length == 0, "invalid contour rejected before writing");
        }
    }
}
