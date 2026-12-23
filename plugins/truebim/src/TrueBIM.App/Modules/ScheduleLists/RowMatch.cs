#if REVIT2022_OR_GREATER && NET48
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace TrueBIM.App.Modules.ScheduleLists
{
    // Do not assume that FilteredElementCollector and the body of a schedule have the same order.
    internal sealed class RowMatch
    {
        private class Bucket
        {
            public int[] Items, Rows;
        }
        private List<Bucket> buckets;
        private readonly int count;

        public RowMatch(int count)
        {
            this.count = count;
            int[] all = Enumerable.Range(0, count).ToArray();
            buckets = new List<Bucket> { new Bucket { Items = all, Rows = all } };
        }
        public bool Unique { get { return buckets.Count == count; } }

        public bool Refine(string[] items, string[] rows)
        {
            if (items.Length != count || rows.Length != count) return false;
            var next = new List<Bucket>();
            foreach (var b in buckets)
            {
                var byText = b.Rows.ToLookup(i => rows[i], StringComparer.Ordinal);
                foreach (var set in b.Items.GroupBy(i => items[i], StringComparer.Ordinal))
                {
                    int[] match = byText[set.Key].ToArray();
                    int[] indices = set.ToArray();
                    if (match.Length != indices.Length) return false;
                    next.Add(new Bucket { Items = indices, Rows = match });
                }
            }
            buckets = next;
            return true;
        }

        public Value[] Resolve(Value[] cells, int[][] groups)
        {
            var result = new Value[count];
            int[] groupOf = Enumerable.Range(0,count).ToArray();
            if (groups != null)
                for (int i = 0; i < groups.Length; ++i)
                    foreach (var member in groups[i]) groupOf[member] = i;
            foreach (var b in buckets)
            {
                // A permutation is harmless only within one result group or for equal values.
                if (b.Items.Any(i => groupOf[i] != groupOf[b.Items[0]]) &&
                    b.Rows.Any(r => cells[r].Text != cells[b.Rows[0]].Text))
                    throw new InvalidOperationException("Строки нельзя однозначно связать с элементами. Добавьте в спецификацию уникальный номер или марку. Поле можно скрыть.");
                for (int i = 0; i < b.Items.Length; i++) result[b.Items[i]] = cells[b.Rows[i]];
            }
            return result;
        }
    }
}
#endif
