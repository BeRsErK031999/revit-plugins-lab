using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class WallJointTests
    {
        const long A = 101, B = 102, C = 103;
        static readonly BarTypeSpec main = new BarTypeSpec("main", "Main", 12, 48);
        static readonly BarTypeSpec link = new BarTypeSpec("link", "Link", 8, 32);

        static IReadOnlyList<BarPath> Wall(WallSide side)
        {
            double face = side == WallSide.Right ? 4000 : -240;
            var contact = new WallContact(side, "C", "Т-стык", new RectMm(face, -880, face + 240, 1120), identity: "C");
            var section = new VerticalSection(4000, 240, 3000, new RectMm[0], null, null,
                contacts: new WallContacts(new[] { contact }));
            return VerticalLayout.Build(section, new VerticalSettings {
                Cover = 30, Main = main, MainStep = 200, Cross = new BarTypeSpec("cross", "Cross", 10, 40), CrossStep = 200,
                Tee = new TeeClosure { Neighbour = "C", Type = link, Penetration = 120, Leg = 300, Pitch = 180 }
            });
        }

        // A uses world axes. B starts at X = 4240. C runs along +Y with local Y pointing towards -X.
        static PointMm InB(PointMm p) => new PointMm(p.X - 4240, p.Y, p.Z);
        static PointMm InC(PointMm p) => new PointMm(p.Y + 880, 4240 - p.X, p.Z);

        static void Require(bool ok, string error)
        {
            if (!ok) throw new Exception("T joint: " + error);
        }

        static bool InSearch(WallJointGuard guard, PointMm p)
        {
            return p.X >= guard.Min.X && p.X <= guard.Max.X && p.Y >= guard.Min.Y && p.Y <= guard.Max.Y &&
                p.Z >= guard.Min.Z && p.Z <= guard.Max.Z;
        }

        static void Blocked(WallJointGuard guard, long barId, PointMm start, PointMm end)
        {
            try { guard.Check(A, barId, link.Diameter, start, end); }
            catch (ArgumentException ex)
            {
                Require(ex.Message.Contains(A.ToString()) && ex.Message.Contains(barId.ToString()), "missing owner or bar ID");
                return;
            }
            throw new Exception("Unblocked T joint collision at Z = " + start.Z);
        }

        public static void Run()
        {
            var a = Wall(WallSide.Right);
            var b = Wall(WallSide.Left);
            var c = VerticalLayout.Build(new VerticalSection(2000, 240, 3000, new RectMm[0]), new VerticalSettings {
                Cage = true, Cover = 30, Main = main, RowsX = 4, RowsY = 2, Cross = link, TieBend = 32, CrossStep = 180
            });
            var repeat = new WallJointGuard(A, false, a);
            var opposing = new WallJointGuard(B, false, b);
            var pylon = new WallJointGuard(C, true, c);
            var existing = a.Where(p => p.Group == "TeeU").ToArray();
            var proposed = b.Where(p => p.Group == "TeeU").ToArray();
            var ties = c.Where(p => p.Group == "Tie").ToArray();
            Require(existing.Length == 18 && proposed.Length == 18 && ties.Length == 18, "expected 18 levels");
            Require(repeat.Active && opposing.Active && pylon.Active, "inactive check");
            for (int i = 0; i < existing.Length; i++)
            {
                var u = existing[i].Points;
                var opposite = proposed[i].Points;
                var tie = ties[i].Points;
                double z = 34 + i * (2966d - 34) / 17;
                Require(u[1].X == 4120 && u[1].Z == z && InB(u[1]).Equals(opposite[1]) &&
                    InB(u[2]).Equals(opposite[2]), "opposed bridges do not coincide");
                var hit = InC(new PointMm(4034, 56, z));
                Require(InC(u[0]).X == hit.X && InC(u[1]).X == hit.X && InC(u[0]).Y > hit.Y && InC(u[1]).Y < hit.Y &&
                    tie[2].Z == z && tie[2].Y == hit.Y && tie[3].Y == hit.Y && tie[2].X > hit.X && tie[3].X < hit.X,
                    "tie does not cross the projecting leg");

                long id = 5000 + i;
                for (int j = 1; j < u.Count; j++) repeat.Check(A, id, link.Diameter, u[j - 1], u[j]);
                // Physical tangency points after the two bends of radius (32 + 8) / 2.
                var bridge = InB(new PointMm(4120, 76, z));
                Require(InSearch(opposing, bridge) && InSearch(pylon, hit), "spatial query excludes the joint");
                Blocked(opposing, id, bridge, InB(new PointMm(4120, 164, z)));
                Blocked(pylon, id, InC(u[0]), InC(new PointMm(4100, 56, z)));
                // The bridge itself is inside the empty space of the closed tie.
                pylon.Check(A, id, link.Diameter, InC(u[1]), InC(u[2]));
            }

            // Same plan, different levels. The two 8 mm bars must overlap in space to conflict.
            opposing.Check(A, 6000, 8, new PointMm(-120, 56, 44), new PointMm(-120, 184, 44));
            opposing.Check(A, 6002, 8, new PointMm(-120, 56, 42), new PointMm(-120, 184, 42));
            Blocked(opposing, 6001, new PointMm(-120, 56, 41), new PointMm(-120, 184, 41));
            Require(!new WallJointGuard(B, false, b.Where(p => p.Group != "TeeU")).Active, "ordinary wall scan");

            // A stirrup can have a larger bend diameter than a standard bar.
            // Its first/last vertex is also a possible rounded corner.
            var largeBend = new WallJointGuard(C, true, ties, 152);
            double corner = 34 + 80 * (1 - 1 / Math.Sqrt(2));
            Blocked(largeBend, 6003, new PointMm(corner, corner, 20), new PointMm(corner, corner, 50));
        }
    }
}
