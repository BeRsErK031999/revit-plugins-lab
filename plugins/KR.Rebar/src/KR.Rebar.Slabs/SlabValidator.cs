using System;
using KR.Rebar.Core;

namespace KR.Rebar.Slabs
{
    // Ошибка задания с привязкой к полю. На границе SlabEngine превращается
    // в диагностику без частичной раскладки, пригодной к записи.
    internal sealed class LayoutError : Exception
    {
        public readonly string Field;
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
            RectMm opening = slab.Opening;
            if (opening == null) return;
            Require(opening.X0 > Epsilon && opening.Y0 > Epsilon &&
                opening.X1 < slab.Length - Epsilon && opening.Y1 < slab.Width - Epsilon &&
                opening.X1 - opening.X0 > Epsilon && opening.Y1 - opening.Y0 > Epsilon,
                "Opening", "Нужен прямоугольный проём строго внутри плиты. Проверьте координаты и касания края.");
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
                    label + ". Отступ первой оси должен учитывать боковой защитный слой и радиус (" +
                    min.ToString("0.###") + " мм).");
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
