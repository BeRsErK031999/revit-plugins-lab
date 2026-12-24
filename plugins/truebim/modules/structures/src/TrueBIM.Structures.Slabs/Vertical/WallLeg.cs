using System;
using System.Collections.Generic;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.Vertical
{
    // Only the straight horizontal part extending from a neighbouring wall
    // into the selected wall. Never include these bars in the change set.
    public sealed class WallLeg
    {
        public readonly string Name;
        public readonly double X0, X1, Y, Z, Diameter;
        public WallLeg(string name, double x0, double x1, double y, double z, double diameter)
        {
            if (!(x1 > x0 && x0 >= 0 && x1 <= 1000000 && y > 0 && y <= 1000000 &&
                z > 0 && z <= 1000000 && diameter > 0 && diameter <= 1000000))
                throw new ArgumentException("Проверьте входящую полку смежной стены.");
            Name = name;
            X0 = x0;
            X1 = x1;
            Y = y;
            Z = z;
            Diameter = diameter;
        }
    }

    public static partial class VerticalLayout
    {
        public static void CheckIncoming(IEnumerable<BarPath> paths, IReadOnlyList<WallLeg> incoming)
        {
            if (incoming.Count == 0) return;
            Check(incoming.Count <= Limit, "Слишком много полок из смежных стен.");
            double largest = 0;
            foreach (var leg in incoming) largest = Math.Max(largest, leg.Diameter);
            foreach (var path in paths)
            {
                var a = path.Points[0];
                double x0 = a.X, x1 = a.X, y0 = a.Y, y1 = a.Y, z0 = a.Z, z1 = a.Z;
                // Top bends lie wholly above the host. For pins and corner bars
                // use their conservative envelope including the rounded bend.
                int points = path.Group == "Main" ? 2 : path.Points.Count;
                for (int i = 1; i < points; ++i)
                {
                    var b = path.Points[i];
                    x0 = Math.Min(x0, b.X); x1 = Math.Max(x1, b.X);
                    y0 = Math.Min(y0, b.Y); y1 = Math.Max(y1, b.Y);
                    z0 = Math.Min(z0, b.Z); z1 = Math.Max(z1, b.Z);
                }
                double limit = (path.Type.Diameter + largest) / 2;
                foreach (var leg in incoming)
                {
                    if (leg.Z < z0 - limit || leg.Z > z1 + limit || leg.Y < y0 - limit || leg.Y > y1 + limit ||
                        leg.X1 < x0 - limit || leg.X0 > x1 + limit) continue;
                    double dx = Math.Max(0, Math.Max(x0 - leg.X1, leg.X0 - x1));
                    double dy = Math.Max(0, Math.Max(y0 - leg.Y, leg.Y - y1));
                    double dz = Math.Max(0, Math.Max(z0 - leg.Z, leg.Z - z1));
                    double gap = Math.Max(0, (path.Type.Diameter + leg.Diameter) / 2 - Eps);
                    if (dx * dx + dy * dy + dz * dz < gap * gap)
                        throw new ArgumentException(string.Format("Возможное пересечение с полкой смежной стены ({0}) на высоте {1:0.#} мм. Проверьте шаг, слои и узел.", leg.Name, leg.Z));
                }
            }
        }
    }
}
