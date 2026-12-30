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

        /// <summary>朝 (dx, dy) 的箭頭，同動態圖塊的翻轉掣點。</summary>
        public static IEnumerable<Pt[]> Arrow(Pt p, double dx, double dy, double g)
        {
            yield return Bar(p, dx, dy, -1.5 * g, 0.1 * g, 0.4 * g);
            yield return new[] { At(p, dx, dy, 0.1 * g, -1.2 * g), At(p, dx, dy, 1.5 * g, 0), At(p, dx, dy, 0.1 * g, 1.2 * g) };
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

        public static IEnumerable<Pt[]> Cross(Pt p, double g)
        {
            double d = Math.Sqrt(0.5);
            yield return Bar(p, d, d, -1.6 * g, 1.6 * g, 0.24 * g);
            yield return Bar(p, d, -d, -1.6 * g, 1.6 * g, 0.24 * g);
        }
    }
}
