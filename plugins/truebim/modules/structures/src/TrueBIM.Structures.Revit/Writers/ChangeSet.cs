using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Revit
{
    // This state can outlive a Revit callback. Do not retain native API objects.
    internal sealed class WriteState
    {
        public string Fingerprint { get; private set; }
        public string BlockReason { get; private set; }
        public int OwnedCount { get { return IdByPath.Count; } }
        internal string HostKey { get; private set; }
        internal string ShapeCatalog { get; private set; }
        internal IReadOnlyDictionary<string, string> IdByPath { get; private set; }

        internal WriteState(string host, string fingerprint, IDictionary<string, string> ids, string reason,
            string shapes = "")
        {
            HostKey = host;
            ShapeCatalog = shapes;
            Fingerprint = fingerprint;
            BlockReason = reason;
            IdByPath = new ReadOnlyDictionary<string, string>(ids);
        }
    }

    internal static partial class RebarWriter
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private const string Algorithm = "slab.single.v1";

        private static string Rounded(double value)
        {
            return Math.Round(value, 4, MidpointRounding.AwayFromZero).ToString("F4", Inv);
        }

        private static string Hash(string value)
        {
            using (SHA256 h = SHA256.Create())
                return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(value)));
        }

        private static string Digest(IEnumerable<string> values)
        {
            return Hash(string.Join("\n", values.OrderBy(x => x, StringComparer.Ordinal)));
        }

        // The layout key deliberately excludes the sequence index. An unchanged
        // physical bar must retain its Revit identity when a neighbour is split.
        private static string PathKey(SlabSnapshot slab, BarPath bar)
        {
            var key = new StringBuilder(Algorithm);
            if (bar.Positions > 1)
                key.Append(".set.").Append(bar.Positions.ToString(Inv)).Append('.').Append(Rounded(bar.Pitch));
            key.Append('|').Append(slab.Key).Append('|').Append(bar.Group).Append('|').Append(bar.Type.Key)
                .Append('|').Append(Rounded(bar.Type.Diameter)).Append('|').Append(Rounded(bar.Type.BendDiameter))
                .Append('|').Append(Rounded(bar.Length));
            foreach (PointMm point in bar.Points)
            {
                PointMm p = slab.ToWorld(point);
                key.Append('|').Append(Rounded(p.X)).Append(',').Append(Rounded(p.Y)).Append(',').Append(Rounded(p.Z));
            }
            return Hash(key.ToString());
        }

        internal sealed class Changes
        {
            // The confirmation and write refer to this exact immutable plan and baseline.
            internal readonly SlabSnapshot Snapshot;
            internal readonly WriteState Original;
            internal readonly IReadOnlyDictionary<string, BarPath> Paths;
            internal readonly IReadOnlyDictionary<string, string> Kept;
            internal readonly IReadOnlyList<string> Remove;
            internal int AddCount { get { return Paths.Count - Kept.Count; } }

            internal Changes(SlabSnapshot slab, LayoutPlan plan, WriteState original)
            {
                if (!string.IsNullOrEmpty(original.BlockReason)) throw new InvalidOperationException(original.BlockReason);
                if (!plan.IsValid || original.HostKey != slab.Key || plan.HostKey != slab.Key)
                    throw new InvalidOperationException("Выберите плиту и проверьте раскладку заново.");
                Snapshot = slab;
                Original = original;
                var paths = new Dictionary<string, BarPath>(plan.Elements.Count, StringComparer.Ordinal);
                var kept = new Dictionary<string, string>(StringComparer.Ordinal);
                var remove = new List<string>();
                foreach (BarPath bar in plan.Elements)
                {
                    if (bar.Points.Count != 2 && bar.Points.Count != 4)
                        throw new InvalidOperationException("Недопустимая форма стержня " + bar.Key + ".");
                    string key = PathKey(slab, bar);
                    if (paths.ContainsKey(key))
                        throw new InvalidOperationException("Раскладка содержит совпадающие стержни. Проверьте " + bar.Key + ".");
                    paths.Add(key, bar);
                }
                foreach (var old in original.IdByPath)
                {
                    if (paths.ContainsKey(old.Key)) kept.Add(old.Key, old.Value);
                    else remove.Add(old.Value);
                }
                Paths = new ReadOnlyDictionary<string, BarPath>(paths);
                Kept = new ReadOnlyDictionary<string, string>(kept);
                Remove = remove.AsReadOnly();
            }
        }

        internal static string DescribeChanges(SlabSnapshot snapshot, LayoutPlan plan, WriteState original)
        {
            return DescribeChanges(new Changes(snapshot, plan, original));
        }

        internal static string DescribeChanges(Changes delta)
        {
            if (delta.AddCount == 0 && delta.Remove.Count == 0)
                return string.Format(Inv, "Изменений нет. Элементов Revit — {0}, физических стержней — {1}.",
                    delta.Kept.Count, delta.Paths.Values.Sum(p => p.Positions));
            return string.Format(Inv, "Создать {0}, удалить {1}, оставить без изменения {2}. " +
                "Элементов Revit — {3}, физических стержней — {4}. Изменённые элементы TrueBIM · КР заменяются.",
                delta.AddCount, delta.Remove.Count, delta.Kept.Count,delta.Paths.Count,delta.Paths.Values.Sum(p=>p.Positions));
        }
    }
}
