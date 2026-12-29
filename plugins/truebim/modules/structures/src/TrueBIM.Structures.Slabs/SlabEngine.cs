using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs
{
    /// <summary>Создаёт новый план заданной редакции, переиспользуя неизменённые оси сеток.</summary>
    public static class SlabEngine
    {
        // Срок жизни записи ограничен снимком. Совпадения ключей разных моделей
        // недостаточно для доступа к кэшу. Ни API, ни ссылки на окна здесь не хранятся.
        private static readonly ConditionalWeakTable<SlabSnapshot, GridCache> Cache =
            new ConditionalWeakTable<SlabSnapshot, GridCache>();

        private sealed class GridCache
        {
            public volatile CacheEntry Latest;
        }

        private sealed class CacheEntry
        {
            internal readonly List<Direction> Directions;
            internal readonly IReadOnlyList<BarPath> Bars;
            internal readonly double EndCover, OpeningCover, SideCover;

            internal CacheEntry(List<Direction> directions, LayoutPlan plan, SlabSettings settings)
            {
                Directions = directions;
                Bars = plan.Bars;
                EndCover = settings.EndCover;
                OpeningCover = settings.OpeningCover;
                SideCover = settings.SideCover;
            }
        }

        public static LayoutPlan Build(SlabSnapshot slab, SlabSettings settings, CancellationToken token, long revision = 0)
        {
            token.ThrowIfCancellationRequested();
            var builder=new Builder(slab,settings,token);
            try
            {
                return builder.Calculate(revision);
            }
            catch (LayoutError ex)
            {
                // Частичный план после ошибки не должен выглядеть пригодным к размещению.
                return new LayoutPlan(slab == null ? "" : slab.Key,revision,
                    "[" + ex.Field + "] " + ex.Message,builder.Diagnostic(ex));
            }
        }

        private sealed class Direction
        {
            internal GridSpec Grid;
            internal bool AlongX;
            internal double Z;
            internal string Group, Label;
            internal int Count;
            internal int Start, SegmentCount, Skipped;
            internal string[] AxisKeys;
        }

        private sealed class Builder
        {
            private readonly SlabSnapshot slab;
            private readonly SlabSettings settings;
            private readonly CancellationToken token;
            private readonly List<Direction> directions = new List<Direction>(4);
            private readonly List<string> warnings = new List<string>();
            private readonly List<BarPath> bars = new List<BarPath>();
            internal SlabDiagnostic Diagnostic(LayoutError e)
            {
                return new SlabDiagnostic(bars,e.First,e.Second,e.Location,e.Opening,e.Other,e.OutlineEdge);
            }

            internal Builder(SlabSnapshot slab, SlabSettings settings, CancellationToken token)
            {
                this.slab = slab;
                this.settings = settings;
                this.token = token;
            }

            internal LayoutPlan Calculate(long revision)
            {
                SlabValidator.CheckSlab(slab);
                SlabValidator.Require(settings != null, "Settings", "Заполните параметры армирования.");
                SlabValidator.CheckDistance(settings.BottomCover, "BottomCover", "Нижний защитный слой", true);
                SlabValidator.CheckDistance(settings.TopCover, "TopCover", "Верхний защитный слой", true);
                SlabValidator.CheckDistance(settings.SideCover, "SideCover", "Боковой защитный слой", true);
                SlabValidator.CheckDistance(settings.EndCover, "EndCover", "Отступ торца сетки", true);
                SlabValidator.Require(settings.EndCover + SlabValidator.Epsilon >= settings.SideCover,
                    "EndCover", string.Format("До торца {0:0.######} мм. По текущему боковому слою нужно минимум {1:0.######} мм.",
                    settings.EndCover,settings.SideCover));
                SlabValidator.CheckDistance(settings.LayerGap, "LayerGap", "Зазор между направлениями", true);

                if (slab.Opening != null)
                {
                    SlabValidator.CheckDistance(settings.OpeningCover, "OpeningCover",
                        "Защитный слой у проёма", true);
                    SlabValidator.Require(settings.Frame != null, "Frame",
                        "Выберите обрамление или явно задайте режим «Без обрамления».");
                    if(settings.Overrides!=null)
                        SlabValidator.Require(settings.Overrides.All(p=>p.Key>=0 && p.Key<slab.Openings.Count && p.Value!=null),
                            "Frame","Перечитайте проёмы и проверьте индивидуальные настройки.");
                    int omitted=Enumerable.Range(0,slab.Openings.Count).Count(i=>settings.ForOpening(i).Mode==FrameMode.None);
                    if(omitted>0)warnings.Add("Без обрамления — "+omitted+". Проверьте проектное решение.");
                }
                else
                    SlabValidator.Require(settings.Frame == null || settings.Frame.Mode == FrameMode.None, "Frame",
                        "У выбранной плиты нет проёма. Отключите обрамление.");

                double bottomDepth = AddMesh(false, settings.BottomXOuter, settings.BottomCover);
                double topDepth = AddMesh(true, settings.TopXOuter, settings.TopCover);
                if (bottomDepth + topDepth > slab.Thickness + SlabValidator.Epsilon)
                    throw new LayoutError("Thickness", "Сетки с заданными диаметрами, слоями и зазорами по высоте занимают " +
                        (bottomDepth + topDepth).ToString("0.###") + " мм. Толщина плиты " +
                        slab.Thickness.ToString("0.###") + " мм.");

                int estimated = 0;
                foreach (Direction d in directions) estimated += d.Count;
                SlabValidator.CheckVolume(estimated);
                bars.Capacity = estimated;
                GridCache cache = Cache.GetValue(slab, ignored => new GridCache());
                CacheEntry previous = cache.Latest;
                foreach (Direction d in directions)
                {
                    d.Start = bars.Count;
                    if (!TryReuse(d, previous)) Generate(d);
                    d.SegmentCount = bars.Count - d.Start;
                    SlabValidator.Require(d.SegmentCount>0,d.Group+".First",
                        d.Label+". В контуре с заданными отступами нет стержней. Проверьте первую ось, шаг и защитный слой.");
                    if(d.Skipped>0)warnings.Add(d.Label+". Участков без места для стержня после отступов — "+
                        d.Skipped+". Проверьте узкие места плиты.");
                }
                var frames = OpeningFraming.Prepare(slab, settings, token);
                int framing = frames.Sum(f=>f.Count);
                SlabValidator.CheckVolume(bars.Count + framing);
                SlabValidator.Require(estimated + framing > 0, "Grids", "Включите направление сетки или обрамление.");
                int gridCount=bars.Count;
                PierDesign.Check(slab,settings,token);
                foreach(var frame in frames)
                {
                    frame.VerifyNeighbours(token);
                    frame.Append(bars,token);
                }
                if(settings.OpeningRules!=null && settings.OpeningRules.CombineStraight)
                    PierDesign.Combine(settings,bars,gridCount,warnings,token);
                if (Enumerable.Range(0,slab.Openings.Count).Any(i=>settings.ForOpening(i).Mode==FrameMode.Compensation))
                {
                    SlabValidator.Require(gridCount>0,"Frame","Для компенсации включите хотя бы одну фоновую сетку.");
                    warnings.Add("Компенсация по площади прерванных осей. Сверьте класс стали, выпуски и анкеровку.");
                }
                token.ThrowIfCancellationRequested();
                // Plain rectangular grids are checked analytically by AddMesh.
                if(framing>0 || !slab.IsRectangular)BarClearance.RequireSlabClear(bars,settings,token);
                var plan = new LayoutPlan(slab.Key, revision, bars, warnings,
                    settings.GroupBars ? BuildArrays(gridCount) : null);
                // Публикуем только готовый набор. Параллельные расчёты читают один
                // неизменяемый снимок результата, порядок завершения не влияет на геометрию.
                cache.Latest = new CacheEntry(directions, plan, settings);
                return plan;
            }

            // Group only exact consecutive translations of an uninterrupted straight row.
            // The preview retains all physical bars, including every member of a set.
            private List<BarPath> BuildArrays(int gridCount)
            {
                var elements=new List<BarPath>();
                foreach(var d in directions)
                {
                    int end=d.Start+d.SegmentCount;
                    for(int i=d.Start;i<end;)
                    {
                        token.ThrowIfCancellationRequested();
                        var first=bars[i];
                        int count=1;
                        while(count<1000 && i+count<end)
                        {
                            var next=bars[i+count];
                            double shift=d.Grid.Step*count;
                            if(!Translated(first.Points[0],next.Points[0],d.AlongX,shift) ||
                               !Translated(first.Points[1],next.Points[1],d.AlongX,shift))break;
                            count++;
                        }
                        elements.Add(count==1?first:new BarPath(first,count,d.Grid.Step));
                        i+=count;
                    }
                }
                for(int i=gridCount;i<bars.Count;i++)elements.Add(bars[i]);
                return elements;
            }

            static bool Translated(PointMm a,PointMm b,bool alongX,double shift)
            {
                return Math.Abs(a.X+(alongX?0:shift)-b.X)<SlabValidator.Epsilon &&
                    Math.Abs(a.Y+(alongX?shift:0)-b.Y)<SlabValidator.Epsilon && a.Z==b.Z;
            }

            private double AddMesh(bool top, bool xOuter, double cover)
            {
                double depth = cover;
                bool first = true;
                for (int i = 0; i < 2; i++)
                {
                    bool x = (i == 0) == xOuter;
                    GridSpec grid = top ? (x ? settings.TopX : settings.TopY)
                                        : (x ? settings.BottomX : settings.BottomY);
                    string group = top ? (x ? "TopX" : "TopY") : (x ? "BottomX" : "BottomY");
                    string label = top ? (x ? "Верх X" : "Верх Y") : (x ? "Низ X" : "Низ Y");
                    int count = SlabValidator.CheckGrid(grid, group, label,
                        x ? slab.Width : slab.Length, settings.SideCover);
                    if (count == 0) continue;
                    if (!first) depth += settings.LayerGap;
                    double z = depth + grid.Type.Diameter * 0.5;
                    depth += grid.Type.Diameter;
                    first = false;
                    directions.Add(new Direction { Grid = grid, AlongX = x, Count = count,
                        Z = top ? slab.Thickness - z : z, Group = group, Label = label });
                }
                return depth;
            }

            // Проверки слоя, порядка и допустимого диапазона выполнены в AddMesh.
            // Дальше геометрию направления определяют итоговые высота, число осей
            // и параметры генерации. Обрамление и его конфликты проверяем заново.
            private bool TryReuse(Direction d, CacheEntry previous)
            {
                if (previous == null) return false;
                foreach (Direction old in previous.Directions)
                {
                    if (old.Group != d.Group || old.Count != d.Count) continue;
                    d.AxisKeys = old.AxisKeys;
                    if (old.Z != d.Z || old.Grid.Type != d.Grid.Type ||
                        old.Grid.Step != d.Grid.Step || old.Grid.First != d.Grid.First ||
                        previous.EndCover != settings.EndCover ||
                        (!slab.IsRectangular && previous.SideCover != settings.SideCover) ||
                        previous.OpeningCover != settings.OpeningCover) return false;

                    SlabValidator.CheckVolume(bars.Count + old.SegmentCount);
                    d.Skipped=old.Skipped;
                    for (int i = 0; i < old.SegmentCount; i++)
                    {
                        if ((i & 63) == 0) token.ThrowIfCancellationRequested();
                        bars.Add(previous.Bars[old.Start + i]);
                    }
                    return true;
                }
                return false;
            }

            private void Generate(Direction d)
            {
                GridSpec spec = d.Grid;
                double start = settings.EndCover;
                double end = (d.AlongX ? slab.Length : slab.Width) - start;
                var holes = d.AlongX ? slab.Openings : slab.Openings.OrderBy(r=>r.Y0).ToArray();
                double gap = settings.OpeningCover + spec.Type.Diameter * 0.5;
                var strip = slab.IsRectangular ? null : new PolygonStrip(slab,d.AlongX);
                bool createKeys = d.AxisKeys == null;
                if (createKeys) d.AxisKeys = new string[d.Count];
                for (int i = 0; i < d.Count; i++)
                {
                    if ((i & 63) == 0) token.ThrowIfCancellationRequested();
                    double p = spec.First + i * spec.Step;
                    if (createKeys) d.AxisKeys[i] = d.Group + ":" + i.ToString(CultureInfo.InvariantCulture);
                    string key = d.AxisKeys[i];
                    if(strip!=null)
                    {
                        strip.Slice(p,settings.SideCover+spec.Type.Diameter*.5,settings.EndCover);
                        AddPolygonRow(d,key,p,holes,gap,strip.Pieces);
                        continue;
                    }
                    double cursor=start;
                    int piece=0;
                    for(int h=0;h<holes.Count;h++)
                    {
                        var opening=holes[h];
                        GridLayout.Cut cut = GridLayout.Clip(d.AlongX, p, opening, settings.OpeningCover, gap);
                        if (!cut.Split) continue;
                        AddSegment(d, key + (piece==0 ? ":A" : ":"+piece.ToString(CultureInfo.InvariantCulture)),
                            p, cursor,cut.FirstEnd);
                        cursor=cut.SecondStart;
                        piece++;
                    }
                    AddSegment(d, piece==0?key:key+":B", p, cursor, end);
                }
                if(strip!=null)d.Skipped=strip.Skipped;
            }

            // Both the exterior intervals and holes are in increasing order.
            // Each interrupted opening needs real concrete on both sides.
            // Otherwise a compensation based on the interrupted axis is unsafe.
            private void AddPolygonRow(Direction d,string key,double p,IReadOnlyList<RectMm> holes,
                                       double gap,List<PolygonStrip.Span> spans)
            {
                int index=0, piece=0;
                double cursor=spans.Count>0 ? spans[0].Start : 0;
                for(int h=0;h<holes.Count;h++)
                {
                    var cut=GridLayout.Clip(d.AlongX,p,holes[h],settings.OpeningCover,gap);
                    if(!cut.Split)continue;
                    while(index<spans.Count && spans[index].End<=cut.FirstEnd)
                    {
                        AddSegment(d,PartKey(key,piece++),p,cursor,spans[index].End);
                        index++;
                        if(index<spans.Count)cursor=spans[index].Start;
                    }
                    if(index==spans.Count || cut.FirstEnd<=cursor || cut.SecondStart>=spans[index].End)
                        throw new LayoutError("OpeningCover",d.Label+", ось "+(d.AlongX?"Y":"X")+" = "+
                            p.ToString("0.###")+" мм. Не хватает места между проёмом и краем плиты или соседним проёмом.");
                    AddSegment(d,PartKey(key,piece++),p,cursor,cut.FirstEnd);
                    cursor=cut.SecondStart;
                }
                while(index<spans.Count)
                {
                    AddSegment(d,PartKey(key,piece++),p,cursor,spans[index].End);
                    index++;
                    if(index<spans.Count)cursor=spans[index].Start;
                }
            }

            private static string PartKey(string axis,int piece)
            {
                return piece==0 ? axis : axis+":P"+piece.ToString(CultureInfo.InvariantCulture);
            }

            private void AddSegment(Direction d, string key, double p, double start, double end)
            {
                if (end - start < SlabValidator.MinSegment - SlabValidator.Epsilon)
                    throw new LayoutError(d.Group, d.Label + ", ось " + (d.AlongX ? "Y" : "X") +
                        " = " + p.ToString("0.###") + " мм. После отсечения длина меньше " +
                        SlabValidator.MinSegment + " мм. Проверьте боковые отступы и проём.");
                SlabValidator.CheckVolume(bars.Count + 1);
                PointMm a = d.AlongX ? new PointMm(start, p, d.Z) : new PointMm(p, start, d.Z);
                PointMm b = d.AlongX ? new PointMm(end, p, d.Z) : new PointMm(p, end, d.Z);
                bars.Add(new BarPath(key, d.Group, d.Grid.Type, end - start, new[] { a, b }));
            }
        }
    }
}
