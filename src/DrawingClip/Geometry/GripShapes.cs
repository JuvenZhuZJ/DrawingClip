using System;
using System.Collections.Generic;

namespace DrawingClip.Geometry
{
    /// <summary>仿 AutoCAD 掣點的圖形，全部拆成凸多邊形。g 為掣點邊長的一半，(dx, dy) 為單位方向。</summary>
    internal static class GripShapes
    {
        private static Pt At(Pt o, double dx, double dy, double along, double across) =>
            new Pt(o.X + dx * along - dy * across, o.Y + dy * along + dx * across);

        private static Pt[] Bar(Pt o, double dx, double dy, double from, double to, double half) => new[]
        {
            At(o, dx, dy, from, -half), At(o, dx, dy, to, -half), At(o, dx, dy, to, half), At(o, dx, dy, from, half),
        };

        /// <summary>角點、中心的方形掣點。</summary>
        public static Pt[] Square(Pt p, double dx, double dy, double g) => Bar(p, dx, dy, -g, g, g);

        /// <summary>邊中點的長方形掣點，長邊沿著框線，同聚合線的中點掣點。</summary>
        public static Pt[] Edge(Pt p, double dx, double dy, double g) => Bar(p, dx, dy, -1.7 * g, 1.7 * g, 0.6 * g);

        /// <summary>翻轉圖示：並排、方向相反的兩個箭頭。(dx, dy) 為翻轉方向。</summary>
        public static IEnumerable<Pt[]> Flip(Pt p, double dx, double dy, double g)
        {
            foreach (int s in new[] { 1, -1 })
            {
                Pt o = At(p, s * dx, s * dy, 0, 0.68 * g); // 反向時偏到另一邊
                yield return Bar(o, s * dx, s * dy, -0.75 * g, 1.1 * g, 0.42 * g);
                yield return new[] { At(o, s * dx, s * dy, 1.1 * g, -g), At(o, s * dx, s * dy, 2.2 * g, 0), At(o, s * dx, s * dy, 1.1 * g, g) };
            }
        }

        public static IEnumerable<Pt[]> FourWay(Pt p, double g)
        {
            foreach (int s in new[] { 1, -1 })
            {
                yield return Bar(p, s, 0, 0, 1.1 * g, 0.17 * g);
                yield return Bar(p, 0, s, 0, 1.1 * g, 0.17 * g);
                yield return new[] { At(p, s, 0, g, -0.65 * g), At(p, s, 0, 1.8 * g, 0), At(p, s, 0, g, 0.65 * g) };
                yield return new[] { At(p, 0, s, g, -0.65 * g), At(p, 0, s, 1.8 * g, 0), At(p, 0, s, g, 0.65 * g) };
            }
        }

        /// <summary>張開的眼睛 (外框加瞳孔)，或閉上的眼睛 (下眼瞼加睫毛)。</summary>
        public static IEnumerable<Pt[]> Eye(Pt p, double g, bool open)
        {
            const int n = 8;
            double w = 2 * g, h = 1.15 * g, half = 0.17 * g;
            Pt Lid(double t, double sign, double lift) => new Pt(p.X + w * t, p.Y + sign * h * (1 - t * t) + lift);
            foreach (double sign in open ? new[] { 1.0, -1.0 } : new[] { -1.0 })
                for (int i = 0; i < n; i++)
                    yield return Stroke(Lid(2.0 * i / n - 1, sign, open ? 0 : 0.5 * g), Lid(2.0 * (i + 1) / n - 1, sign, open ? 0 : 0.5 * g), half);
            if (open)
            {
                var pupil = new Pt[12];
                for (int i = 0; i < pupil.Length; i++)
                    pupil[i] = new Pt(p.X + 0.55 * g * Math.Cos(i * Math.PI / 6), p.Y + 0.55 * g * Math.Sin(i * Math.PI / 6));
                yield return pupil;
            }
            else
                foreach (double t in new[] { -0.7, -0.25, 0.25, 0.7 })
                {
                    Pt a = Lid(t, -1, 0.5 * g);
                    double dx = 0.8 * t, dy = -1, d = Math.Sqrt(dx * dx + dy * dy);
                    yield return Stroke(a, new Pt(a.X + dx / d * 0.75 * g, a.Y + dy / d * 0.75 * g), half);
                }
        }

        private static Pt[] Stroke(Pt a, Pt b, double half)
        {
            double d = a.DistanceXY(b);
            return Bar(a, (b.X - a.X) / d, (b.Y - a.Y) / d, -half / 2, d + half / 2, half);
        }

        public static IEnumerable<Pt[]> Cross(Pt p, double g)
        {
            double d = Math.Sqrt(0.5);
            yield return Bar(p, d, d, -1.6 * g, 1.6 * g, 0.24 * g);
            yield return Bar(p, d, -d, -1.6 * g, 1.6 * g, 0.24 * g);
        }
    }
}
