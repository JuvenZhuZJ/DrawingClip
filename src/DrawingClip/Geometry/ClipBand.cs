using System;
using System.Collections.Generic;

namespace DrawingClip.Geometry
{
    internal enum Overlap { Outside, Crossing, Inside }

    /// <summary>以剖切線為中心的矩形窄帶 (世界座標 XY 平面)。</summary>
    internal sealed class ClipBand
    {
        private readonly double _ax, _ay, _ux, _uy, _length, _half;

        public double Length => _length;
        public double Width => _half * 2;
        /// <summary>邊界容差，隨座標大小調整，避免大座標的捨入誤差。</summary>
        public double Tol { get; }

        public ClipBand(Pt a, Pt b, double width)
        {
            _length = a.DistanceXY(b);
            if (!(_length > 0)) throw new ArgumentException("The length must be greater than zero.");
            if (!(width > 0)) throw new ArgumentException("The width must be greater than zero.");
            _ax = a.X; _ay = a.Y;
            _ux = (b.X - a.X) / _length; _uy = (b.Y - a.Y) / _length;
            _half = width / 2;
            double max = Math.Max(Math.Max(Math.Abs(a.X), Math.Abs(a.Y)), Math.Max(Math.Abs(b.X), Math.Abs(b.Y)));
            Tol = 1e-7 + 1e-11 * max;
        }

        /// <summary>涵蓋所有點的矩形，長邊沿 (dx, dy) 方向，四周加上邊距以免貼邊的圖形被切掉。沒有點時傳回 null。</summary>
        public static ClipBand Around(IReadOnlyList<Pt> points, double dx, double dy)
        {
            if (points.Count == 0) return null;
            var axis = new ClipBand(points[0], new Pt(points[0].X + dx, points[0].Y + dy), 1);
            double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
            foreach (Pt p in points)
            {
                double u = axis.U(p), v = axis.V(p);
                u0 = Math.Min(u0, u); u1 = Math.Max(u1, u);
                v0 = Math.Min(v0, v); v1 = Math.Max(v1, v);
            }
            double size = Math.Max(u1 - u0, v1 - v0), margin = size > 0 ? size * 0.02 : 1;
            double middle = (v0 + v1) / 2;
            return new ClipBand(axis.At(u0 - margin, middle), axis.At(u1 + margin, middle), v1 - v0 + 2 * margin);
        }

        /// <summary>由 from 移向 to 時，切線應沿框的長度方向 (true) 或寬度方向。</summary>
        public bool IsAlongLength(Pt from, Pt to) => Math.Abs(U(to) - U(from)) >= Math.Abs(V(to) - V(from));

        /// <summary>通過 p、橫跨整個框的切線；p 不在框內時傳回 null。</summary>
        public Pt[] CutLine(Pt p, bool alongLength)
        {
            double u = U(p), v = V(p);
            if (alongLength) return Math.Abs(v) < _half - Tol ? new[] { At(0, v), At(_length, v) } : null;
            return u > Tol && u < _length - Tol ? new[] { At(u, -_half), At(u, _half) } : null;
        }

        /// <summary>以通過 p 的切線切開，保留 side 所在的一側；other 為 true 時傳回被切掉的另一側。</summary>
        public ClipBand Cut(Pt p, bool alongLength, Pt side, bool other = false)
        {
            if (CutLine(p, alongLength) == null) return null;
            double u0 = 0, u1 = _length, v0 = -_half, v1 = _half;
            if (alongLength) { if (V(side) >= V(p) != other) v0 = V(p); else v1 = V(p); }
            else { if (U(side) >= U(p) != other) u0 = U(p); else u1 = U(p); }
            return new ClipBand(At(u0, (v0 + v1) / 2), At(u1, (v0 + v1) / 2), v1 - v0);
        }

        private double U(Pt p) => (p.X - _ax) * _ux + (p.Y - _ay) * _uy;
        private double V(Pt p) => (p.Y - _ay) * _ux - (p.X - _ax) * _uy;

        public bool Contains(Pt p)
        {
            double u = U(p), v = V(p);
            return u >= -Tol && u <= _length + Tol && Math.Abs(v) <= _half + Tol;
        }

        /// <summary>矩形四角 (依序)，供 AutoCAD 的裁剪邊界使用。</summary>
        public Pt[] Corners()
        {
            return new[] { At(0, -_half), At(_length, -_half), At(_length, _half), At(0, _half) };
        }

        private Pt At(double u, double v) => new Pt(_ax + u * _ux - v * _uy, _ay + u * _uy + v * _ux);

        /// <summary>
        /// 可拖動的部位：0-3 為角 (同 <see cref="Corners"/> 順序)，4-7 為邊 (自角 0 起依序)，8 為框內 (移動整個框)，-1 為沒點中。
        /// </summary>
        public int HitTest(Pt p, double tolerance)
        {
            Pt[] c = Corners();
            // 框很小時縮小容差，讓框內仍可點選移動
            double tol = Math.Min(tolerance, Math.Min(_length, Width) / 4);
            int best = -1;
            double distance = tolerance;
            for (int i = 0; i < 4; i++)
                if (p.DistanceXY(c[i]) <= (Contains(p) ? tol : distance)) { best = i; distance = p.DistanceXY(c[i]); }
            if (best >= 0) return best;
            for (int i = 0; i < 4; i++)
            {
                double d = p.DistanceXY(new Piece(Segment.Line(c[i], c[(i + 1) % 4]), 0, 0, 1).Closest(p));
                if (d <= (Contains(p) ? tol : tolerance) && (best < 0 || d < distance)) { best = 4 + i; distance = d; }
            }
            return best >= 0 ? best : Contains(p) ? 8 : -1;
        }

        /// <summary>控制點位置：角、邊的中點、框的中心。</summary>
        public Pt HandlePoint(int handle)
        {
            switch (handle)
            {
                case 4: return At(_length / 2, -_half);
                case 5: return At(_length, 0);
                case 6: return At(_length / 2, _half);
                case 7: return At(0, 0);
                case 8: return At(_length / 2, 0);
                default: return Corners()[handle];
            }
        }

        /// <summary>
        /// 目前游標會抓到的部位，一定有結果：靠近邊或角時抓該處，框內其他地方移動整個框，框外則抓最近的控制點。
        /// </summary>
        /// <param name="magnet">吸附後的位置；不在吸附距離內時等於 p。</param>
        public int Grab(Pt p, double radius, out Pt magnet)
        {
            int handle = HitTest(p, radius);
            magnet = p;
            if (handle >= 0 && handle < 4) magnet = HandlePoint(handle);
            else if (handle >= 4 && handle < 8)
            {
                Pt[] c = Corners();
                int i = handle - 4;
                magnet = p.DistanceXY(HandlePoint(handle)) <= radius
                    ? HandlePoint(handle)
                    : new Piece(Segment.Line(c[i], c[(i + 1) % 4]), 0, 0, 1).Closest(p);
            }
            else if (handle == 8 && p.DistanceXY(HandlePoint(8)) <= Math.Min(radius, Math.Min(_length, Width) / 4)) magnet = HandlePoint(8);
            if (handle >= 0) return handle;

            double best = double.MaxValue;
            for (int i = 0; i < 8; i++)
            {
                double d = p.DistanceXY(HandlePoint(i));
                if (d < best) { best = d; handle = i; }
            }
            return handle;
        }

        public ClipBand Shift(double dx, double dy)
        {
            Pt a = At(0, 0), b = At(_length, 0);
            return new ClipBand(new Pt(a.X + dx, a.Y + dy), new Pt(b.X + dx, b.Y + dy), Width);
        }

        /// <summary>沿一條邊翻到另一側；大小不變。edge 0-3 依序為下、右、上、左 (框的局部方向)。</summary>
        public ClipBand Flip(int edge)
        {
            double du = edge == 1 ? _length : edge == 3 ? -_length : 0, dv = edge == 0 ? -Width : edge == 2 ? Width : 0;
            return new ClipBand(At(du, dv), At(_length + du, dv), Width);
        }

        /// <summary>最靠近 p 的邊。</summary>
        public int NearestEdge(Pt p)
        {
            Pt[] c = Corners();
            int best = 0;
            double distance = double.MaxValue;
            for (int i = 0; i < 4; i++)
            {
                double d = p.DistanceXY(new Piece(Segment.Line(c[i], c[(i + 1) % 4]), 0, 0, 1).Closest(p));
                if (d < distance) { distance = d; best = i; }
            }
            return best;
        }

        /// <summary>拖動後的新範圍；長或寬變成零時傳回 null。角和邊會對齊到 to，框內則依位移移動。</summary>
        public ClipBand Drag(int handle, Pt from, Pt to)
        {
            double u0 = 0, u1 = _length, v0 = -_half, v1 = _half, u = U(to), v = V(to);
            if (handle == 8)
            {
                double du = u - U(from), dv = v - V(from);
                u0 += du; u1 += du; v0 += dv; v1 += dv;
            }
            if (handle == 0 || handle == 3 || handle == 7) u0 = u;
            if (handle == 1 || handle == 2 || handle == 5) u1 = u;
            if (handle == 0 || handle == 1 || handle == 4) v0 = v;
            if (handle == 2 || handle == 3 || handle == 6) v1 = v;
            if (Math.Abs(u1 - u0) <= 1e-6 || Math.Abs(v1 - v0) <= 1e-6) return null;
            double middle = (v0 + v1) / 2; // 拖過對邊時自動翻面
            return new ClipBand(At(Math.Min(u0, u1), middle), At(Math.Max(u0, u1), middle), Math.Abs(v1 - v0));
        }

        /// <summary>判斷世界座標外框與窄帶的關係；無法確定時傳回 Crossing。</summary>
        public Overlap Classify(Pt min, Pt max)
        {
            var box = new[] { min, new Pt(max.X, min.Y), max, new Pt(min.X, max.Y) };
            if (Array.TrueForAll(box, Contains)) return Overlap.Inside;

            // 分離軸：任一軸向上完全不重疊就在外面
            bool Apart(Func<Pt, double> axis, double lo, double hi) =>
                Array.TrueForAll(box, p => axis(p) < lo) || Array.TrueForAll(box, p => axis(p) > hi);
            Pt[] c = Corners();
            bool outside = Apart(U, 0, _length) || Apart(V, -_half, _half)
                || Array.TrueForAll(c, p => p.X < min.X) || Array.TrueForAll(c, p => p.X > max.X)
                || Array.TrueForAll(c, p => p.Y < min.Y) || Array.TrueForAll(c, p => p.Y > max.Y);
            return outside ? Overlap.Outside : Overlap.Crossing;
        }

        /// <summary>線段在此範圍內的參數區間。</summary>
        public List<KeyValuePair<double, double>> Spans(Segment seg) => seg.IsArc ? ClipArc(seg) : ClipLine(seg);

        /// <summary>將邊框切成虛線；虛線長度依框的大小而定，四個角都落在線段上。</summary>
        public List<Pt[]> Dashes()
        {
            var dashes = new List<Pt[]>();
            Pt[] c = Corners();
            double step = Math.Max(_length, Width) / 24;
            for (int i = 0; i < 4; i++)
            {
                Pt a = c[i], b = c[(i + 1) % 4];
                int n = Math.Max(1, (int)Math.Round(a.DistanceXY(b) / step)); // n 個間隔、n + 1 段，首尾各半段
                Pt P(double t) => new Pt(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
                for (int k = 0; k <= n; k++)
                    dashes.Add(new[] { P(Math.Max(0, (k - 0.3) / n)), P(Math.Min(1, (k + 0.3) / n)) });
            }
            return dashes;
        }

        /// <summary>到範圍邊框的最短距離。</summary>
        public double DistanceToEdge(Pt p)
        {
            Pt[] c = Corners();
            double best = double.MaxValue;
            for (int i = 0; i < 4; i++)
                best = Math.Min(best, p.DistanceXY(new Piece(Segment.Line(c[i], c[(i + 1) % 4]), 0, 0, 1).Closest(p)));
            return best;
        }

        private List<KeyValuePair<double, double>> ClipLine(Segment s)
        {
            double t0 = 0, t1 = 1;
            double u0 = U(s.A), v0 = V(s.A), du = U(s.B) - u0, dv = V(s.B) - v0;
            var spans = new List<KeyValuePair<double, double>>(1);
            if (Slab(u0, du, 0, _length, ref t0, ref t1) && Slab(v0, dv, -_half, _half, ref t0, ref t1)
                && (t1 - t0) * s.Length > Tol)
                spans.Add(new KeyValuePair<double, double>(t0, t1));
            return spans;
        }

        /// <summary>Liang-Barsky：以 lo..hi 限制 p + t*d 的參數範圍。端點在容差內時保留 t = 0 / 1。</summary>
        private bool Slab(double p, double d, double lo, double hi, ref double t0, ref double t1)
        {
            bool aIn = p >= lo - Tol && p <= hi + Tol, bIn = p + d >= lo - Tol && p + d <= hi + Tol;
            if (aIn && bIn) return true;
            if (d == 0) return false;
            double a = (lo - p) / d, b = (hi - p) / d;
            if (a > b) { double x = a; a = b; b = x; }
            if (!aIn) t0 = Math.Max(t0, a);
            if (!bIn) t1 = Math.Min(t1, b);
            return t0 < t1;
        }

        private List<KeyValuePair<double, double>> ClipArc(Segment s)
        {
            // 以弧與四條邊界線的交點分段，再用各段中點判斷內外
            var cuts = new List<double> { 0, 1 };
            double axis = Math.Atan2(_uy, _ux), cu = U(s.Center), cv = V(s.Center);
            AddCuts(cuts, s, axis, 0 - cu);
            AddCuts(cuts, s, axis, _length - cu);
            AddCuts(cuts, s, axis + Math.PI / 2, -_half - cv);
            AddCuts(cuts, s, axis + Math.PI / 2, _half - cv);
            cuts.Sort();

            var spans = new List<KeyValuePair<double, double>>();
            double start = -1, prev = 0;
            for (int i = 1; i < cuts.Count; i++)
            {
                double t = cuts[i];
                if ((t - prev) * s.Length <= Tol) // 太短的段併入相鄰段
                {
                    if (t == 1 && start >= 0) prev = 1;
                    continue;
                }
                bool inside = Contains(s.PointAt((prev + t) / 2));
                if (inside && start < 0) start = prev;
                if (!inside && start >= 0) { spans.Add(new KeyValuePair<double, double>(start, prev)); start = -1; }
                prev = t;
            }
            if (start >= 0) spans.Add(new KeyValuePair<double, double>(start, prev));
            return spans;
        }

        private static void AddCuts(List<double> cuts, Segment s, double normalAngle, double distance)
        {
            double c = distance / s.Radius;
            if (Math.Abs(c) > 1) return;
            double a = Math.Acos(c);
            foreach (double angle in new[] { normalAngle + a, normalAngle - a })
            {
                double t = s.ParamOfAngle(angle);
                if (t > 0 && t < 1) cuts.Add(t);
            }
        }
    }
}
