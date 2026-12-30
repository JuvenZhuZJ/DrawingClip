using System;
using System.Collections.Generic;

namespace DrawingClip.Geometry
{
    internal enum SnapKind { End, Mid, Center, Quad, Perpendicular, Tangent, Near }

    /// <summary>只從可見段產生鎖點；所有結果都保證位於窄帶內。</summary>
    internal static class VisibleSnap
    {
        /// <param name="quadBase">四分點的起始角 (目前 UCS 的 X 軸方向)。</param>
        public static List<Pt> Find(ClipRegion region, ClipResult clip, SnapKind kind, Pt pick, Pt last, double quadBase)
        {
            var found = new List<Pt>();
            if (!clip.TryNearest(pick, out Piece p)) return found;
            Segment s = p.Seg;

            switch (kind)
            {
                case SnapKind.End: // 含原端點與窄帶邊界上的切點
                    found.Add(p.Start);
                    found.Add(p.End);
                    break;
                case SnapKind.Near:
                    found.Add(p.Closest(pick));
                    break;
                case SnapKind.Mid: // 原線段的真正中點，不用切段的中點以免誤導
                    if (!IsFullCircle(s)) AddIfVisible(found, p, 0.5);
                    break;
                case SnapKind.Center:
                    if (s.IsArc) found.Add(s.Center);
                    break;
                case SnapKind.Quad:
                    if (s.IsArc)
                        for (int i = 0; i < 4; i++) AddAngle(found, p, quadBase + i * Math.PI / 2);
                    break;
                case SnapKind.Perpendicular:
                    if (s.IsArc)
                    {
                        if (last.DistanceXY(s.Center) < 1e-12) break;
                        double a = Math.Atan2(last.Y - s.Center.Y, last.X - s.Center.X);
                        AddAngle(found, p, a);
                        AddAngle(found, p, a + Math.PI);
                    }
                    else AddIfVisible(found, p, p.LineParam(last));
                    break;
                case SnapKind.Tangent:
                    if (s.IsArc)
                    {
                        double d = last.DistanceXY(s.Center);
                        if (d < s.Radius) break;
                        double a = Math.Atan2(last.Y - s.Center.Y, last.X - s.Center.X), h = Math.Acos(s.Radius / d);
                        AddAngle(found, p, a + h);
                        AddAngle(found, p, a - h);
                    }
                    break;
            }
            found.RemoveAll(q => !region.Contains(q)); // 例如圓心落在窄帶外
            return found;
        }

        private static bool IsFullCircle(Segment s) => s.IsArc && Math.Abs(s.Sweep) >= Segment.TwoPi - 1e-12;

        private static void AddIfVisible(List<Pt> found, Piece p, double t)
        {
            if (t >= p.T0 - 1e-9 && t <= p.T1 + 1e-9) found.Add(p.Seg.PointAt(t));
        }

        private static void AddAngle(List<Pt> found, Piece p, double angle)
        {
            if (p.ContainsAngle(angle)) found.Add(p.Seg.OnCircle(angle));
        }
    }
}
