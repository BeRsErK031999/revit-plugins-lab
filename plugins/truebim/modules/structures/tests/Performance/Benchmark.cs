using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class Benchmark
    {
        private const int Repeats = 100;
        private const int Warmup = 10;

        internal static void Run()
        {
            Console.WriteLine("SlabEngine.Build only | x64={0} | CLR {1} | logical CPU {2} | Stopwatch {3} Hz",
                Environment.Is64BitProcess, Environment.Version, Environment.ProcessorCount, Stopwatch.Frequency);
            Console.WriteLine("Warmup={0}, sample n={1}, times in ms. No Revit or WPF calls.", Warmup, Repeats);
            Measure(100, 6000, 4000, 200, 100, 50);
            Measure(1000, 6000, 4000, 20, 10, 4);
            Measure(10000, 60000, 40000, 20, 10, 4);
            Console.WriteLine("Only TopX pitch changes. Same slab snapshot.");
            Measure(100, 6000, 4000, 200, 100, 50, true);
            Measure(1000, 6000, 4000, 20, 10, 4, true);
            Measure(10000, 60000, 40000, 20, 10, 4, true);
        }

        private static void Measure(int expected, double length, double width, double pitch,
                                    double first, double side, bool oneDirection = false)
        {
            var slab = Samples.Slab(length: length, width: width);
            var results = new double[Repeats];
            long allocated = 0;
            for (int i = -Warmup; i < Repeats; i++)
            {
                // Либо новый отступ торца для всех осей, либо правка одной сетки.
                double end = oneDirection ? 100 : 100 + (i & 1);
                SlabSettings s = Samples.Config(Samples.Grid(pitch, first), side: side, end: end);
                double edited = pitch - (oneDirection ? 0.001 * (i & 1) : 0);
                if (oneDirection)
                    s = new SlabSettings(Samples.Grid(edited, first), s.TopY, s.BottomX, s.BottomY,
                        s.TopCover, s.BottomCover, side, s.TopXOuter, s.BottomXOuter,
                        s.LayerGap, s.OpeningCover, s.Frame, end);
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                LayoutPlan plan = SlabEngine.Build(slab, s, CancellationToken.None, i + Warmup);
                long elapsed = Stopwatch.GetTimestamp() - start;
                if (i >= 0) allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                double total = 2 * ((length - 2*end) * (width/pitch) + (width - 2*end) * (length/pitch));
                if (!plan.IsValid || plan.Bars.Count != expected || plan.HostKey != slab.Key ||
                    plan.Revision != i + Warmup || plan.Bars[expected / 2 + 1].Points[0].Y != first + edited ||
                    Math.Abs(plan.Bars.Sum(b => b.Length) - total) > 1e-6)
                    throw new Exception("Invalid benchmark layout: " + string.Join(", ", plan.Errors));
                if (i >= 0) results[i] = elapsed * 1000.0 / Stopwatch.Frequency;
            }
            Array.Sort(results);
            Console.WriteLine("{0,5} segments  median={1:F4}  p95={2:F4}  max={3:F4}  allocated={4} B/op",
                expected, (results[49] + results[50]) * 0.5, results[94], results[99], allocated / Repeats);
        }
    }
}
