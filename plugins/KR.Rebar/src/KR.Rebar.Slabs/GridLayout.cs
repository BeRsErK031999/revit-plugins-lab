using System;
using KR.Rebar.Core;

namespace KR.Rebar.Slabs
{
    /// <summary>
    /// Чистое отсечение одной оси. Торцу нужен продольный отступ до грани,
    /// а боковой поверхности стержня — поперечный отступ с учётом радиуса.
    /// </summary>
    public static class GridLayout
    {
        public struct Cut
        {
            public readonly bool Split;
            public readonly double FirstEnd;
            public readonly double SecondStart;

            internal Cut(bool split, double firstEnd, double secondStart)
            {
                Split = split;
                FirstEnd = firstEnd;
                SecondStart = secondStart;
            }
        }

        // Для касания прямой, параллельной границе, заданный зазор уже обеспечен.
        // Вырожденные хвосты проверяет сборщик плана, их нельзя отбрасывать молча.
        public static Cut Clip(bool alongX, double transverse, RectMm opening,
                               double endCover, double parallelClearance)
        {
            if (opening == null) return new Cut();
            double near = alongX ? opening.Y0 : opening.X0;
            double far = alongX ? opening.Y1 : opening.X1;
            if (transverse <= near - parallelClearance + SlabValidator.Epsilon ||
                transverse >= far + parallelClearance - SlabValidator.Epsilon)
                return new Cut();
            double start = alongX ? opening.X0 : opening.Y0;
            double end = alongX ? opening.X1 : opening.Y1;
            return new Cut(true, start - endCover, end + endCover);
        }

        // При вычислении координат от первого стержня нет накопления ошибок
        // от многократного сложения шага. Остаток остаётся у дальнего края.
        internal static int Count(double first, double last, double step)
        {
            double count = Math.Floor((last - first + SlabValidator.Epsilon) / step) + 1;
            if (count > SlabValidator.MaxBars) return SlabValidator.MaxBars + 1;
            return count > 0 ? (int)count : 0;
        }
    }
}
