using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using KR.Rebar.Core;

namespace KR.Rebar.Slabs
{
    /// <summary>Создаёт единственный план на заданной редакции снимка. Не хранит состояние.</summary>
    public static class SlabEngine
    {
        public static LayoutPlan Build(SlabSnapshot slab, SlabSettings settings, CancellationToken token, long revision = 0)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return new Builder(slab, settings, token).Calculate(revision);
            }
            catch (LayoutError ex)
            {
                // Частичный план после ошибки не должен выглядеть пригодным к размещению.
                return new LayoutPlan(new BarPath[0],
                    new[] { "[" + ex.Field + "] " + ex.Message }, new string[0], slab == null ? "" : slab.Key, revision);
            }
        }

        private sealed class Direction
        {
            internal GridSpec Grid;
            internal bool AlongX;
            internal double Z;
            internal string Group, Label;
            internal int Count;
        }

        private sealed class Builder
        {
            private readonly SlabSnapshot slab;
            private readonly SlabSettings settings;
            private readonly CancellationToken token;
            private readonly List<Direction> directions = new List<Direction>(4);
            private readonly List<string> warnings = new List<string>();
            private readonly List<BarPath> bars = new List<BarPath>();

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
                    "EndCover", "Отступ торца сетки меньше бокового защитного слоя плиты.");
                SlabValidator.CheckDistance(settings.LayerGap, "LayerGap", "Зазор между направлениями", true);

                if (slab.Opening != null)
                {
                    SlabValidator.CheckDistance(settings.OpeningCover, "OpeningCover",
                        "Защитный слой у проёма", true);
                    SlabValidator.Require(settings.Frame != null, "Frame",
                        "Выберите обрамление или явно задайте режим «Без обрамления».");
                    if (settings.Frame.Mode == FrameMode.None)
                        warnings.Add("Обрамление проёма отключено. Проверьте проектное решение перед размещением.");
                }
                else
                    SlabValidator.Require(settings.Frame == null || settings.Frame.Mode == FrameMode.None, "Frame",
                        "У выбранной плиты нет проёма. Отключите обрамление.");

                double bottomDepth = AddMesh(false, settings.BottomXOuter, settings.BottomCover);
                double topDepth = AddMesh(true, settings.TopXOuter, settings.TopCover);
                SlabValidator.Require(bottomDepth + topDepth <= slab.Thickness + SlabValidator.Epsilon,
                    "Thickness", "Сетки с заданными диаметрами, слоями и зазорами по высоте занимают " +
                    (bottomDepth + topDepth).ToString("0.###") + " мм. Толщина плиты " +
                    slab.Thickness.ToString("0.###") + " мм.");

                OpeningFraming frame = OpeningFraming.Prepare(slab, settings);
                int estimated = frame == null ? 0 : frame.Count;
                foreach (Direction d in directions) estimated += d.Count;
                SlabValidator.CheckVolume(estimated);
                SlabValidator.Require(estimated > 0, "Grids", "Включите направление сетки или обрамление.");
                bars.Capacity = estimated;
                foreach (Direction d in directions) Generate(d);
                SlabValidator.CheckVolume(bars.Count + (frame == null ? 0 : frame.Count));
                if (frame != null) frame.Append(bars, token);
                token.ThrowIfCancellationRequested();
                return new LayoutPlan(bars, new string[0], warnings, slab.Key, revision);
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
                    string direction = x ? "X" : "Y";
                    string group = (top ? "Top" : "Bottom") + direction;
                    string label = (top ? "Верх " : "Низ ") + direction;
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

            private void Generate(Direction d)
            {
                GridSpec spec = d.Grid;
                double start = settings.EndCover;
                double end = (d.AlongX ? slab.Length : slab.Width) - start;
                for (int i = 0; i < d.Count; i++)
                {
                    if ((i & 63) == 0) token.ThrowIfCancellationRequested();
                    double p = spec.First + i * spec.Step;
                    GridLayout.Cut cut = GridLayout.Clip(d.AlongX, p, slab.Opening,
                        settings.OpeningCover, settings.OpeningCover + spec.Type.Diameter * 0.5);
                    string key = d.Group + ":" + i.ToString(CultureInfo.InvariantCulture);
                    if (cut.Split)
                    {
                        AddSegment(d, key + ":A", p, start, cut.FirstEnd);
                        AddSegment(d, key + ":B", p, cut.SecondStart, end);
                    }
                    else AddSegment(d, key, p, start, end);
                }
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
                bars.Add(new BarPath(key, d.Group, d.Grid.Type, new[] { a, b }, end - start));
            }
        }
    }
}
