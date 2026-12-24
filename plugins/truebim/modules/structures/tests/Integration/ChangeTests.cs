using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Revit;
using Changes = TrueBIM.Structures.Revit.RebarWriter.Changes;

public static class ChangeTests
{
    private static int passed;
    private static void Check(bool success, string scenario)
    {
        if (!success) throw new Exception(scenario);
        passed++;
    }

    private static void Reject(Action test, string scenario)
    {
        try { test(); }
        catch (InvalidOperationException) { passed++; return; }
        throw new Exception("Expected rejection: " + scenario);
    }

    private static LayoutPlan Plan(params BarPath[] bars)
    {
        return new LayoutPlan(bars, new string[0], new string[0], "demo", 1);
    }

    public static void Main()
    {
        CultureInfo old = Thread.CurrentThread.CurrentCulture;
        try
        {
            passed = 0;
            var a = new PointMm(0, 0, 0);
            var b = new PointMm(0, 1000.25, 0);
            var c = new PointMm(0, 1200, 0);
            var slab = new SlabSnapshot("demo", "slab", 6000, 4000, 200, null, a,
                new PointMm(1, 0, 0), new PointMm(0, 1, 0));
            var type = new BarTypeSpec("type", "bar", 12, 48);
            var bar0 = new BarPath("0", "TopX", type, new[] { a, b }, 1000.25);
            var bar1 = new BarPath("1", "TopX", type, new[] { a, c }, 1200);
            var bar2 = new BarPath("2", "TopX", type, new[] { a, b }, 1000.25);
            var blank = new Dictionary<string, string>();
            var empty = new WriteState("demo", "", blank, "");
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            var one = new Changes(slab, Plan(bar0), empty);
            Check(one.AddCount == 1 && one.Remove.Count == 0, "initial placement");
            var occupied = new WriteState("demo", "",
                new Dictionary<string, string> { { one.Paths.Keys.Single(), "uid0" } }, "");
            var repeat = new Changes(slab, Plan(bar0), occupied);
            Check(repeat.AddCount == 0 && repeat.Remove.Count == 0 && repeat.Kept.Count == 1, "repeat");
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            var same = new Changes(slab, Plan(bar2), occupied);
            Check(same.AddCount == 0 && same.Remove.Count == 0 && same.Kept.Count == 1, "renumber and culture");
            var diff = new Changes(slab, Plan(bar1), occupied);
            Check(diff.AddCount == 1 && diff.Remove.Single() == "uid0" && diff.Kept.Count == 0, "replace");
            var extra = new Changes(slab, Plan(bar1, bar2), occupied);
            Check(extra.AddCount == 1 && extra.Kept.Values.Single() == "uid0", "preserve unaffected ID");
            var nextType = new BarTypeSpec("other", "bar", 12, 48);
            var typeEdit = new BarPath("0", "TopX", nextType, new[] { a, b }, 1000.25);
            Check(new Changes(slab, Plan(typeEdit), occupied).Remove.Count == 1, "type ID changed");
            Reject(() => new Changes(slab, Plan(bar0, bar2), occupied), "duplicate");
            Reject(() => new Changes(slab, Plan(bar0), new WriteState("demo", "", blank, "conflict")), "blocked");
            Reject(() => new Changes(slab, Plan(bar0), new WriteState("other", "", blank, "")), "other host");
            var foreign = new LayoutPlan(new[] {bar0}, new string[0], new string[0], "other", 2);
            Reject(() => new Changes(slab, foreign, occupied), "plan for another host");
            Reject(() => new Changes(slab, Plan(), occupied), "empty layout");
            var invalid = new BarPath("0", "TopX", type, new[] { a, b, c }, 1200);
            Reject(() => new Changes(slab, Plan(invalid), occupied), "unsupported shape");
            var moved = new SlabSnapshot("demo", "slab", 6000, 4000, 200, null, b,
                new PointMm(1, 0, 0), new PointMm(0, 1, 0));
            Check(new Changes(moved, Plan(bar0), occupied).Remove.Count == 1, "world coordinates");
            var set = new BarPath(bar0, 3, 200);
            var grouped = new Changes(slab, Plan(set), occupied);
            Check(grouped.Remove.Single() == "uid0" && grouped.AddCount == 1, "single to set");
            var array = new WriteState("demo", "",
                new Dictionary<string, string> { { grouped.Paths.Keys.Single(), "set0" } }, "");
            var reapply = new Changes(slab, Plan(new BarPath(bar2, 3, 200)), array);
            Check(reapply.AddCount == 0 && reapply.Kept.Values.Single() == "set0", "preserve set ID");
            Check(RebarWriter.DescribeChanges(reapply).Contains("стержней — 3"), "physical bar count");
            Check(new Changes(slab, Plan(new BarPath(bar0, 3, 250)), array).Remove.Single() == "set0", "set pitch");
            Check(new Changes(slab, Plan(new BarPath(bar0, 4, 200)), array).Remove.Single() == "set0", "set size");
            Check(new Changes(slab, Plan(bar0), array).Remove.Single() == "set0", "set to single");
            Console.WriteLine("PASS " + passed + " writer change-set checks (no Revit).");
        }
        finally { Thread.CurrentThread.CurrentCulture = old; }
    }
}
