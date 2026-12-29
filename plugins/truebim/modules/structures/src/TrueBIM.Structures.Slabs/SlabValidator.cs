using System;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs
{
    // Ошибка задания с привязкой к полю. На границе SlabEngine превращается
    // в диагностику без частичной раскладки, пригодной к записи.
    internal sealed class LayoutError : Exception
    {
        public readonly string Field;
        public BarPath First, Second;
        public PointMm? Location;
        public int Opening=-1, Other=-1,OutlineEdge=-1;
        public LayoutError(string field, string reason) : base(reason) { Field = field; }
    }

    internal static class SlabValidator
    {
        // Численные ограничения модуля; это не нормативные допуски КР.
        internal const double Epsilon = 1e-6;
        internal const int MaxBars = 25000;
        internal const double MaxDimension = 10000000.0;
        internal const double MinSegment = 1.0; // Консервативная защита до вызова API.

        internal static void Require(bool ok, string field, string reason)
        {
            if (!ok) throw new LayoutError(field, reason);
        }

        internal static bool ValidSize(double x)
        {
            return x > Epsilon && x <= MaxDimension;
        }

        internal static void CheckDistance(double x, string field, string label, bool allowZero)
        {
            if ((allowZero ? x >= 0 : x > Epsilon) && x <= MaxDimension) return;
            throw new LayoutError(field, label +
                (allowZero ? " должен быть неотрицательным" : " должен быть положительным") +
                " и не превышать 10 000 000 мм.");
        }

        internal static void CheckType(BarTypeSpec type, string field, string label)
        {
            if (type == null || string.IsNullOrWhiteSpace(type.Key) || !ValidSize(type.Diameter))
                throw new LayoutError(field, label + ". Выберите тип арматуры с корректным диаметром.");
        }

        internal static void CheckSlab(SlabSnapshot slab)
        {
            Require(slab != null, "Slab", "Выберите плиту.");
            Require(!string.IsNullOrWhiteSpace(slab.Key), "Slab", "Не определено основание арматуры.");
            PointMm x = slab.AxisX, y = slab.AxisY;
            Require(Math.Abs(x.Z) < Epsilon && Math.Abs(y.Z) < Epsilon &&
                Math.Abs(x.X * x.X + x.Y * x.Y - 1) < Epsilon &&
                Math.Abs(y.X * y.X + y.Y * y.Y - 1) < Epsilon &&
                Math.Abs(x.X * y.X + x.Y * y.Y) < Epsilon &&
                x.X * y.Y - x.Y * y.X > 0 &&
                Math.Abs(slab.Origin.X) <= 1e12 && Math.Abs(slab.Origin.Y) <= 1e12 &&
                Math.Abs(slab.Origin.Z) <= 1e12, "Slab",
                "Некорректное начало координат, уклон или оси. Заново выберите горизонтальную плиту.");
            Require(ValidSize(slab.Length) && ValidSize(slab.Width) && ValidSize(slab.Thickness),
                "Slab", "Проверьте длину, ширину и толщину плиты. Допустимы только положительные размеры.");
            if (!slab.IsRectangular)
                Require(SlabOutline.IsSimple(slab.Outline,slab.Length,slab.Width),
                    "Slab", "Проверьте наружный контур, его габариты, пересечения и касания.");
            Require(slab.Openings.Count <= SlabSnapshot.MaxOpenings, "Opening", "Превышен предел числа проёмов.");
            for(int i=0;i<slab.Openings.Count;i++)
            {
                var r=slab.Openings[i];
                Require(r.X0 > Epsilon && r.Y0 > Epsilon && r.X1 < slab.Length-Epsilon &&
                    r.Y1 < slab.Width-Epsilon && r.X1-r.X0 > Epsilon && r.Y1-r.Y0 > Epsilon,
                    "Opening", "Нужен прямоугольный проём строго внутри плиты. Проверьте координаты и касания края.");
                if (!slab.IsRectangular)
                    Require(SlabOutline.Encloses(slab.Outline,r),
                        "Opening", "Проём касается наружного контура или попадает в вырез плиты.");
                for(int j=0;j<i;j++)
                {
                    var q=slab.Openings[j];
                    Require(q.X1+Epsilon<r.X0 || q.Y1+Epsilon<r.Y0 || r.Y1+Epsilon<q.Y0,
                        "Opening", "Проёмы пересекаются или касаются друг друга.");
                }
            }
        }

        internal static int CheckGrid(GridSpec grid, string field, string label,
            double width, double sideCover)
        {
            if (grid == null || !grid.Enabled) return 0;
            CheckType(grid.Type, field + ".Type", label);
            double min = sideCover + grid.Type.Diameter * 0.5;
            CheckDistance(grid.Step, field + ".Step", label + ". Шаг", false);
            if (grid.Step + Epsilon < grid.Type.Diameter)
                throw new LayoutError(field + ".Step",
                    label + ". Шаг меньше диаметра. Соседние стержни пересекаются.");
            CheckDistance(grid.First, field + ".First", label + ". Отступ первой оси", true);
            if (grid.First + Epsilon < min)
                throw new LayoutError(field + ".First",
                    label + ". До первой оси " + grid.First.ToString("0.###") + " мм. Нужен боковой слой + радиус, минимум " +
                    min.ToString("0.###") + " мм. Ноль на плане — начало координат.");
            int count = GridLayout.Count(grid.First, width - min, grid.Step);
            if (count <= 0)
                throw new LayoutError(field + ".First",
                    label + ". Первая ось выходит за дальний защитный слой. Уменьшите отступ или диаметр.");
            return count;
        }

        internal static void CheckVolume(int count)
        {
            if (count > MaxBars)
                throw new LayoutError("Count", "В плане более " + MaxBars +
                    " стержней. Проверьте шаг, единицы и размеры плиты.");
        }
    }
}
