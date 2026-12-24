using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Revit.Sheets;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class SheetsTests
    {
        private static void Check(bool value, string name)
        {
            if (!value) throw new InvalidOperationException("Sheets: " + name);
        }

        private static void Reject(Action action)
        {
            try { action(); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("Expected a sheet validation error.");
        }

        internal static void Run()
        {
            var empty = new string[0];
            Check(SheetRules.Sequence(3,"099","КЖ-","а",empty)
                .SequenceEqual(new[] { "КЖ-099а", "КЖ-100а", "КЖ-101а" }), "padded sequence");
            Reject(() => SheetRules.Sequence(3,"01","КЖ-","", new[] {"кж-02"}));
            Reject(() => SheetRules.Sequence(1,"-1","","",empty));
            Reject(() => SheetRules.Sequence(1,"","","",empty));
            Reject(() => SheetRules.Sequence(1,"1234567890","","",empty));
            var codes = new[] { "КЖ-10", "КЖ-1", "КЖ-2" };
            Check(codes.OrderBy(SheetRules.SortKey, SheetRules.Names)
                .SequenceEqual(new[] { "КЖ-1", "КЖ-2", "КЖ-10" }), "natural order");
            Check(SheetRules.OutputName("CON.txt","") == "_CON.txt", "device");
            Check(SheetRules.OutputName("..","") == "Лист", "empty");
            Check(SheetRules.OutputName("1","Узел/А:Б.") == "1 Узел_А_Б", "safe names");
            Check(SheetRules.FileStem("1","План.PDF.pdf",".pdf") == "1 План", "avoid doubled output extension");
            Check(SheetRules.FileStem("CON.pdf","",".pdf") == "_CON", "strip extension safely");
            Check(SheetRules.FileStem("1","Лист.pdf",".dwg") == "1 Лист.pdf", "keep other extensions");
            var longName = SheetRules.OutputName("1", new string('x',90) + "🔩");
            Check(longName.Length <= 93 && !char.IsHighSurrogate(longName.Last()), "safe unicode truncation");
            Check(SheetRules.UniqueOutputNames(new[] { "А", "а", "А" })
                .SequenceEqual(new[] { "А", "а (2)", "А (3)" }), "collision");
            var many = SheetRules.UniqueOutputNames(Enumerable.Repeat("КЖ",5000).Concat(new[] { "КЖ (2)", "кж" }));
            Check(many.Distinct(StringComparer.OrdinalIgnoreCase).Count()==many.Length &&
                many.Last()=="кж (5001)", "large sets and explicit suffixes");
            var p = new[] { new { X = 10.0, Y = 40.0 }, new { X = 0.0, Y = 39.0 },
                new { X = -1.0, Y = 38.0 }, new { X = 4.0, Y = 0.0 }};
            var spatial = SheetRules.InRows(p,r=>r.X,r=>r.Y,1.1);
            Check(spatial.SequenceEqual(new[] { p[1],p[0],p[2],p[3] }), "stable non-drifting rows");
            var stations = SheetRules.DistinctStations(new[] { 10.0, 0.0, 0.49, 0.98, 10.1 }, x => x, 0.5);
            Check(stations.SequenceEqual(new[] { 0.0,0.98,10.0 }), "coincident dimension references");
            Check(!SheetRules.Overlap(0,0,9,10,9,2,12,8,0), "touch");
            Check(SheetRules.Overlap(0,0,9,10,8,2,12,8,0), "overlap");
            Check(SheetRules.Overlap(0,0,9,10,1,1,2,2,0), "contained");
            Check(!SheetRules.Overlap(0,0,9,10,8,12,12,14,0), "separated");
            var sheet = new SheetRules.Box(20,60,410,287);
            var busy = new List<SheetRules.Box> { new SheetRules.Box(20,110,220,287) };
            var right = sheet.Place(180,120,busy,5);
            Check(right != null && right.Left == 225 && right.Top == 287, "clearance");
            busy.Add(right);
            var below = sheet.Place(155,99,busy,5);
            Check(below != null && below.Top == 162 && below.Bottom >= 60, "row below");
            Check(sheet.Place(391,12,busy,5) == null, "outside border");
            Check(sheet.Place(390,46,busy,5) == null, "no space above title block");
            var rng = new Random(23);
            busy.Clear();
            for (int i=0; i<120; ++i)
            {
                var candidate = sheet.Place(rng.Next(1,75),rng.Next(1,85),busy,2.5);
                if (candidate == null) continue;
                Check(candidate.Left>=20 && candidate.Bottom>=60 && candidate.Top<=287 && candidate.Right<=410,
                    "inside bounds");
                Check(busy.All(o => candidate.Left>=o.Right+2.5 || candidate.Right+2.5<=o.Left ||
                    candidate.Bottom>=o.Top+2.5 || candidate.Top+2.5<=o.Bottom),"isolated placements");
                busy.Add(candidate);
            }
        }
    }
}
