#if REVIT2022_OR_GREATER && NET48
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TrueBIM.App.Modules.ScheduleLists
{
    internal static class GroupingRules
    {
        // A shared field may be marked Instance by Revit even for a type binding.
        public static bool? OnType(bool explicitType, bool? binding, bool instanceFound, bool typeFound)
        {
            if (explicitType) return true;
            // A project binding can cover other categories. Prefer the actual owner in this
            // schedule when the property catalog contains exactly one matching column.
            if (instanceFound != typeFound) return typeFound;
            return binding;
        }

        public static List<int[]> Split(IEnumerable<int[]> groups, object[] keys, bool descending,
            Func<object, string> label)
        {
            var next = new List<int[]>();
            foreach (var group in groups)
            {
                var parts = group.GroupBy(i => keys[i]);
                var sorted = descending ? parts.OrderByDescending(g => label(g.Key), NaturalOrder.Instance)
                    : parts.OrderBy(g => label(g.Key), NaturalOrder.Instance);
                next.AddRange(sorted.Select(g => g.ToArray()));
            }
            return next;
        }
    }

    internal sealed class Value
    {
        public readonly string Text;
        public readonly double? Number;
        public Value(string text, double? number = null)
        {
            Text = (text ?? "").Trim();
            Number = number;
        }
    }

    // Numeric runs are compared as strings of significant digits, without integer overflow.
    internal sealed class NaturalOrder : IComparer<string>
    {
        public static readonly NaturalOrder Instance = new NaturalOrder();

        private static bool Digit(char ch) { return ch >= '0' && ch <= '9'; }
        public int Compare(string a, string b)
        {
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                bool da = Digit(a[i]), db = Digit(b[j]);
                if (da != db) return da ? -1 : 1;
                int startA = i, startB = j;
                while (i < a.Length && Digit(a[i]) == da) ++i;
                while (j < b.Length && Digit(b[j]) == db) ++j;
                string x = a.Substring(startA, i - startA), y = b.Substring(startB, j - startB);
                if (da)
                {
                    x = x.TrimStart('0');
                    y = y.TrimStart('0');
                    if (x.Length != y.Length) return x.Length.CompareTo(y.Length);
                }
                int delta = da ? String.CompareOrdinal(x, y)
                    : StringComparer.CurrentCultureIgnoreCase.Compare(x, y);
                if (delta != 0) return delta;
            }
            int remaining = (a.Length - i).CompareTo(b.Length - j);
            return remaining != 0 ? remaining : String.CompareOrdinal(a, b);
        }
    }

    internal static class ListFormat
    {
        public static readonly string[] Separators = { ", ", "; ", " / ", "\r\n" };
        public static readonly string[] Ranges = { "", "..", "-" };
        private static readonly Regex Mark = new Regex(@"^(.*?)([0-9]+)$", RegexOptions.Singleline);
        // Never interpret the fractional part of a measurement as a mark.
        private static readonly Regex Measurement = new Regex(@"^()([0-9]+)(\s*[\p{L}²³°%]*)$");

        private static bool Next(Value a, Value b)
        {
            if (a.Number.HasValue != b.Number.HasValue) return false;
            var pattern = a.Number.HasValue ? Measurement : Mark;
            var x = pattern.Match(a.Text);
            var y = pattern.Match(b.Text);
            if (!x.Success || !y.Success || x.Groups[1].Value != y.Groups[1].Value ||
                x.Groups[3].Value != y.Groups[3].Value) return false;
            string first = x.Groups[2].Value, last = y.Groups[2].Value;
            if (first.Length != last.Length && (first[0] == '0' || last[0] == '0')) return false;
            long left, right;
            return Int64.TryParse(first, out left) && Int64.TryParse(last, out right) && right - left == 1;
        }

        public static string Join(IEnumerable<Value> items, int separator, int range)
        {
            var values = items.Where(x => x != null && x.Text.Length > 0)
                .GroupBy(x => x.Text, StringComparer.Ordinal).Select(g => g.First())
                .OrderBy(x => x.Number).ThenBy(x => x.Text, NaturalOrder.Instance).ToArray();
            var parts = new List<string>();
            for (int i = 0; i < values.Length; )
            {
                int end = i;
                if (range != 0)
                    while (end + 1 < values.Length && Next(values[end], values[end + 1])) ++end;
                if (end - i >= 2)
                    parts.Add(values[i].Text + Ranges[range] + values[end].Text);
                else
                    for (int k = i; k <= end; ++k) parts.Add(values[k].Text);
                i = end + 1;
            }
            return String.Join(Separators[separator], parts);
        }
    }

    internal sealed class Choice
    {
        public string Key, Label;
        public string Name;
        public bool Matches(string query)
        {
            return (Name ?? Label).IndexOf(query.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;
        }
        public int FieldOrder = -1;
        public bool OnlyInSchedule;
        public static Choice[] Filter(Choice[] choices, bool scheduleOnly)
        {
            return scheduleOnly ? choices.Where(x => x.FieldOrder >= 0).OrderBy(x => x.FieldOrder).ToArray()
                : choices.Where(x => !x.OnlyInSchedule).ToArray();
        }
        public static string Describe(string name, bool onType, bool builtIn, bool project, bool shared)
        {
            string origin = builtIn ? "системный" :
                project ? (shared ? "общий проектный" : "пользовательский проектный") :
                shared ? "общий семейства" : "семейства";
            return name + (onType ? " · тип · " : " · экземпляр · ") + origin;
        }
        public override string ToString() { return Label; }
    }

    internal interface ITable
    {
        string Title { get; }
        string Grouping { get; }
        Choice[] Sources { get; }
        Choice[] Targets { get; }
        int[][] Groups { get; }
        Value[] ReadSource(Choice source);
        string[] ReadTarget(Choice target);
    }

    internal sealed class PreviewRow
    {
        public string Before { get; private set; }
        public string After { get; private set; }
        public bool Changed { get { return Changes.Length != 0; } }
        public int[] Changes;
        public bool Empty, Overwrites;

        public PreviewRow(int[] group, Value[] source, string[] current, int separator, int range)
        {
            string first = current[group[0]] ?? "";
            Before = group.Any(i => (current[i] ?? "") != first)
                ? "‹Разные значения›" : first.Length == 0 ? "‹Пусто›" : first;
            After = ListFormat.Join(group.Select(i => source[i]), separator, range);
            Empty = After.Length == 0;
            Changes = Empty ? new int[0] : group.Where(i => Normalize(current[i]) != Normalize(After)).ToArray();
            Overwrites = Changes.Any(i => !String.IsNullOrEmpty(current[i]));
            if (Empty) After = "‹Без изменений · источник пуст›";
        }

        public static string Normalize(string s) { return (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n'); }
    }
}
#endif
