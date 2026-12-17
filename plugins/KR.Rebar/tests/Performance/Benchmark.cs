using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using KR.Rebar.Core;

namespace KR.Rebar.Slabs.Tests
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
        }

        private static void Measure(int expected, double length, double width, double pitch,
                                    double first, double side)
        {
            var slab = Samples.Slab(length: length, width: width);
            var results = new double[Repeats];
            for (int i = -Warmup; i < Repeats; i++)
            {
                // Каждый вызов меняет отступ торца. Контроль содержимого не входит в замер.
                double end = 100 + (i & 1);
                SlabSettings s = Samples.Config(Samples.Grid(pitch, first), side: side, end: end);
                long start = Stopwatch.GetTimestamp();
                LayoutPlan plan = SlabEngine.Build(slab, s, CancellationToken.None);
                long elapsed = Stopwatch.GetTimestamp() - start;
                double total = 2 * ((length - 2*end) * (width/pitch) + (width - 2*end) * (length/pitch));
                if (!plan.IsValid || plan.Bars.Count != expected || Math.Abs(plan.Bars.Sum(b => b.Length) - total) > 1e-6)
                    throw new Exception("Invalid benchmark layout: " + string.Join(", ", plan.Errors));
                if (i >= 0) results[i] = elapsed * 1000.0 / Stopwatch.Frequency;
            }
            Array.Sort(results);
            Console.WriteLine("{0,5} segments  median={1:F4}  p95={2:F4}  max={3:F4}",
                expected, (results[49] + results[50]) * 0.5, results[94], results[99]);
        }
    }
}
