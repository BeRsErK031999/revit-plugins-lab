using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TrueBIM.Structures.Revit.Sheets
{
    // Geometry is projected onto view right/up axes. No Revit or WPF dependency.
    internal static class SheetRules
    {
        internal sealed class Box
        {
            internal readonly double Left, Bottom, Right, Top;
            internal double Width { get { return Right - Left; } }
            internal double Height { get { return Top - Bottom; } }

            internal Box(double left, double bottom, double right, double top)
            {
                if (!(right > left && top > bottom && !double.IsInfinity(right-left) && !double.IsInfinity(top-bottom)))
                    throw new ArgumentException("Недопустимый габарит вида или листа.");
                Left = left; Bottom = bottom; Right = right; Top = top;
            }

            internal bool Permits(Box item, IEnumerable<Box> occupied, double gap)
            {
                const double eps = 1e-8;
                return item.Left >= Left-eps && item.Right <= Right+eps &&
                    item.Bottom >= Bottom-eps && item.Top <= Top+eps &&
                    !occupied.Any(x => Overlap(item.Left,item.Bottom,item.Right,item.Top,
                        x.Left-gap,x.Bottom-gap,x.Right+gap,x.Top+gap,eps));
            }

            // A left-packed rectangle starts at a margin or at a preceding right edge.
            // Within one column descend past obstructions instead of scanning a raster.
            internal Box Place(double width, double height, IList<Box> occupied, double gap)
            {
                var columns = occupied.Select(o => o.Right + gap).Concat(new[] { Left })
                    .Where(x => x >= Left && x + width <= Right + 1e-8).Distinct().OrderBy(x => x);
                var obstacles = occupied.OrderByDescending(o => o.Top).ToList();
                Box best = null;
                foreach (double x in columns)
                {
                    double y = Top;
                    foreach (var o in obstacles)
                        if (Overlap(x,y-height,x+width,y,o.Left-gap,o.Bottom-gap,o.Right+gap,o.Top+gap,1e-8))
                            y = o.Bottom-gap;
                    if (y-height < Bottom-1e-8 || (best != null && y <= best.Top)) continue;
                    var box = new Box(x,y-height,x+width,y);
                    if (Permits(box,occupied,gap)) best = box;
                    if (best != null && best.Top == Top) break;
                }
                return best;
            }
        }

        internal static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

        internal static string[] Sequence(int count, string start, string prefix, string suffix,
                                          IEnumerable<string> reserved)
        {
            int value;
            start = (start ?? "").Trim();
            if (start.Length == 0 || start.Length > 9 ||
                !int.TryParse(start, NumberStyles.None, CultureInfo.InvariantCulture, out value))
                throw new ArgumentException("Введите начало нумерации от 0 до 999999999. Можно с ведущими нулями.");
            var format = "D" + start.Length;
            var used = new HashSet<string>(reserved, Names);
            var results = new string[count];
            for (int i = 0; i < count; ++i)
            {
                var number = (prefix + checked(value + i).ToString(format, CultureInfo.InvariantCulture) + suffix).Trim();
                if (number.Length > 100 || number.Any(char.IsControl))
                    throw new ArgumentException("Проверьте длину номера и управляющие символы.");
                if (!used.Add(number))
                    throw new ArgumentException("Номер «" + number + "» занят. Измените начало, префикс или выбор.");
                results[i] = number;
            }
            return results;
        }

        // Natural order, stable for equal values. Avoid integer overflows on long drawing codes.
        internal static string SortKey(string text)
        {
            return Regex.Replace(text ?? "", "[0-9]+", m => {
                string digits = m.Value.TrimStart('0');
                return digits.Length.ToString("D8", CultureInfo.InvariantCulture) + digits;
            });
        }

        internal static string OutputName(string number, string title)
        {
            const string invalid = "\\/:*?\"<>|";
            var sb = new StringBuilder();
            foreach (char c in (number + " " + title).Normalize(NormalizationForm.FormC))
            {
                if (sb.Length >= 93) break;
                sb.Append(char.IsControl(c) || invalid.IndexOf(c) >= 0 ? '_' : c);
            }
            if (sb.Length > 0 && char.IsHighSurrogate(sb[sb.Length - 1])) sb.Length--;
            var name = sb.ToString().Trim().TrimEnd('.', ' ');
            if (name.Length == 0) return "Лист";
            return IsDevice(name) ? "_" + name : name;
        }

        private static bool IsDevice(string name)
        {
            var device = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            return Regex.IsMatch(device, @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])$");
        }

        internal static string FileStem(string number, string title, string extension)
        {
            string value = OutputName(number,title);
            while (value.Length > extension.Length && value.EndsWith(extension,StringComparison.OrdinalIgnoreCase))
                value = value.Substring(0,value.Length-extension.Length).TrimEnd(' ','.');
            return OutputName(value,"");
        }

        internal static string[] UniqueOutputNames(IEnumerable<string> candidates)
        {
            var names = new HashSet<string>(Names);
            var nextSuffix = new Dictionary<string,int>(Names);
            return candidates.Select(stem => {
                string next = stem;
                int suffix;
                if (!nextSuffix.TryGetValue(stem,out suffix)) suffix = 2;
                while (!names.Add(next)) next = stem + " (" + (suffix++).ToString(CultureInfo.InvariantCulture) + ")";
                nextSuffix[stem] = suffix;
                return next;
            }).ToArray();
        }

        // Validate the final stems too. A suffix added after truncation may exceed the original 93 characters.
        internal static void ValidateOutputNames(IEnumerable<string> stems)
        {
            var used = new HashSet<string>(Names);
            foreach (var stem in stems)
            {
                if (string.IsNullOrWhiteSpace(stem) || stem != stem.Trim().TrimEnd('.') || IsDevice(stem) ||
                    stem.Any(c => char.IsControl(c) || "\\/:*?\"<>|".IndexOf(c) >= 0) ||
                    !used.Add(stem))
                    throw new ArgumentException("Проверьте имена файлов выпуска. Нужны разные имена без путей и недопустимых символов.");
            }
        }

        internal static List<T> InRows<T>(IEnumerable<T> rows, Func<T,double> x, Func<T,double> y, double tolerance)
        {
            var ordered = rows.OrderByDescending(y).ToArray();
            var result = new List<T>(ordered.Length);
            for (int i = 0; i < ordered.Length; )
            {
                int first = i++;
                while (i < ordered.Length && y(ordered[first]) - y(ordered[i]) <= tolerance) ++i;
                var group = new ArraySegment<T>(ordered, first, i - first);
                result.AddRange(group.OrderBy(x));
            }
            return result;
        }

        internal static List<T> DistinctStations<T>(IEnumerable<T> points, Func<T,double> location, double tolerance)
        {
            var result = new List<T>();
            foreach (var item in points.OrderBy(location))
            {
                if (result.Count == 0 || location(item) - location(result[result.Count-1]) > tolerance)
                    result.Add(item);
            }
            return result;
        }

        internal static bool Overlap(double ax0, double ay0, double ax1, double ay1,
                                     double bx0, double by0, double bx1, double by1, double tolerance)
        {
            return Math.Min(ax1,bx1) - Math.Max(ax0,bx0) > tolerance &&
                   Math.Min(ay1,by1) - Math.Max(ay0,by0) > tolerance;
        }
    }
}
