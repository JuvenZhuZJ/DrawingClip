using System;
using System.Collections.Generic;

namespace DrawingClip.Geometry
{
    /// <summary>WCS 點。裁剪判斷只用 XY，Z 沿線段內插保留。</summary>
    internal readonly struct Pt
    {
        public readonly double X, Y, Z;
        public Pt(double x, double y, double z = 0) { X = x; Y = y; Z = z; }

        public double DistanceXY(Pt o)
        {
            double dx = X - o.X, dy = Y - o.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }

    /// <summary>直線段或圓弧段，參數 t 由 0 (起點) 到 1 (終點)。Sweep 逆時針為正。</summary>
    internal sealed class Segment
    {
        public const double TwoPi = 2 * Math.PI;

        public Pt A { get; private set; }
        public Pt B { get; private set; }
        public bool IsArc { get; private set; }
        public Pt Center { get; private set; }
        public double Radius { get; private set; }
        public double StartAngle { get; private set; }
        public double Sweep { get; private set; }

        public double Length => IsArc ? Radius * Math.Abs(Sweep) : A.DistanceXY(B);

        public static Segment Line(Pt a, Pt b) => new Segment { A = a, B = b };

        public static Segment Arc(Pt center, double radius, double startAngle, double sweep)
        {
            var s = new Segment { IsArc = true, Center = center, Radius = radius, StartAngle = startAngle, Sweep = sweep };
            s.A = s.OnCircle(startAngle);
            s.B = s.OnCircle(startAngle + sweep);
            return s;
        }

        /// <summary>聚合線弧段；bulge = tan(夾角/4)，WCS 中逆時針為正。</summary>
        public static Segment Bulge(Pt a, Pt b, double bulge)
        {
            double chord = a.DistanceXY(b);
            if (Math.Abs(bulge) < 1e-10 || chord < 1e-12) return Line(a, b);
            // 圓心在弦中點沿左法線偏移 chord*(1-b^2)/(4b)
            double k = (1 - bulge * bulge) / (4 * bulge);
            var c = new Pt((a.X + b.X) / 2 - (b.Y - a.Y) * k, (a.Y + b.Y) / 2 + (b.X - a.X) * k, a.Z);
            return new Segment
            {
                IsArc = true, A = a, B = b, Center = c,
                Radius = chord * (1 + bulge * bulge) / (4 * Math.Abs(bulge)),
                StartAngle = Math.Atan2(a.Y - c.Y, a.X - c.X),
                Sweep = 4 * Math.Atan(bulge),
            };
        }

        public double AngleAt(double t) => StartAngle + Sweep * t;

        public Pt PointAt(double t)
        {
            if (t == 0) return A;
            if (t == 1) return B;
            return IsArc
                ? OnCircle(AngleAt(t))
                : new Pt(A.X + (B.X - A.X) * t, A.Y + (B.Y - A.Y) * t, A.Z + (B.Z - A.Z) * t);
        }

        public Pt OnCircle(double angle) =>
            new Pt(Center.X + Radius * Math.Cos(angle), Center.Y + Radius * Math.Sin(angle), Center.Z);

        /// <summary>圓上某角度對應的參數，範圍 [0, 2π/|Sweep|)；大於 1 表示不在弧段上。</summary>
        public double ParamOfAngle(double angle)
        {
            double d = (angle - StartAngle) * Math.Sign(Sweep) % TwoPi;
            if (d < 0) d += TwoPi;
            return d / Math.Abs(Sweep);
        }
    }

    /// <summary>一段可見範圍：Segment 的 [T0, T1]。整圓跨越 0 度時 T1 可大於 1。</summary>
    internal readonly struct Piece
    {
        public readonly Segment Seg;
        public readonly int Index;
        public readonly double T0, T1;
        public Piece(Segment seg, int index, double t0, double t1) { Seg = seg; Index = index; T0 = t0; T1 = t1; }
        public Pt Start => Seg.PointAt(T0);
        public Pt End => Seg.PointAt(T1);

        /// <summary>若圓上角度落在此可見範圍，傳回 true。</summary>
        public bool ContainsAngle(double angle)
        {
            double t = Seg.ParamOfAngle(angle), period = Segment.TwoPi / Math.Abs(Seg.Sweep), eps = 1e-9;
            return In(t, eps) || In(t + period, eps) || In(t - period, eps);
        }

        private bool In(double t, double eps) => t >= T0 - eps && t <= T1 + eps;

        /// <summary>此可見範圍上距離 p 最近的點 (XY)。</summary>
        public Pt Closest(Pt p)
        {
            if (Seg.IsArc)
            {
                double a = Math.Atan2(p.Y - Seg.Center.Y, p.X - Seg.Center.X);
                if (ContainsAngle(a)) return Seg.OnCircle(a);
                return p.DistanceXY(Start) <= p.DistanceXY(End) ? Start : End;
            }
            double t = LineParam(p);
            return Seg.PointAt(Math.Max(T0, Math.Min(T1, t)));
        }

        public double LineParam(Pt p)
        {
            double dx = Seg.B.X - Seg.A.X, dy = Seg.B.Y - Seg.A.Y, l2 = dx * dx + dy * dy;
            return l2 == 0 ? 0 : ((p.X - Seg.A.X) * dx + (p.Y - Seg.A.Y) * dy) / l2;
        }
    }

    internal sealed class ClipPath
    {
        public readonly List<Segment> Segments = new List<Segment>();
        /// <summary>首尾相接 (封閉聚合線或整圓)。</summary>
        public bool Closed;
    }

    internal sealed class ClipResult
    {
        /// <summary>每個 Run 是一串首尾相連的可見段。</summary>
        public readonly List<List<Piece>> Runs = new List<List<Piece>>();
        public bool FullyVisible;

        /// <summary>距離 p 最近的可見段；沒有可見段時傳回 false。</summary>
        public bool TryNearest(Pt p, out Piece nearest)
        {
            nearest = default;
            double best = double.MaxValue;
            foreach (var run in Runs)
                foreach (var piece in run)
                {
                    double d = p.DistanceXY(piece.Closest(p));
                    if (d < best) { best = d; nearest = piece; }
                }
            return best < double.MaxValue;
        }
    }
}
