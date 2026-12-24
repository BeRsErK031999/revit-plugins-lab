using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs
{
    /// <summary>
    /// Чистое отсечение одной оси. Торцу нужен продольный отступ до грани,
    /// а боковой поверхности стержня — поперечный отступ с учётом радиуса.
    /// </summary>
    public static class GridLayout
    {
        public struct SectionSpan
        {
            public readonly double Start, End;
            internal SectionSpan(double start,double end) { Start=start; End=end; }
        }

        // Concrete, not bar cover. Return separated spans through all notches
        // and openings so the preview cannot draw a solid bridging the void.
        public static IReadOnlyList<SectionSpan> Section(SlabSnapshot slab,bool alongX,double station)
        {
            var strip=new PolygonStrip(slab,alongX);
            strip.Slice(station,0,0);
            var holes=alongX ? slab.Openings : slab.Openings.OrderBy(r=>r.Y0).ToArray();
            var result=new List<SectionSpan>();
            int i=0;
            foreach(var part in strip.Pieces)
            {
                double cursor=part.Start;
                while(i<holes.Count)
                {
                    var hole=holes[i];
                    double start=alongX?hole.X0:hole.Y0;
                    if(start>=part.End)break;
                    i++;
                    if(station<=(alongX?hole.Y0:hole.X0) || station>=(alongX?hole.Y1:hole.X1))continue;
                    if(start>cursor)result.Add(new SectionSpan(cursor,start));
                    cursor=Math.Max(cursor,alongX?hole.X1:hole.Y1);
                }
                if(part.End>cursor)result.Add(new SectionSpan(cursor,part.End));
            }
            return result.AsReadOnly();
        }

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
