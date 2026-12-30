using System;
using System.Collections.Generic;

namespace DrawingClip.Geometry
{
    internal static class CommonShift
    {
        /// <summary>過半數的點有相同的位移時傳回該位移，否則傳回 null。點對為 (原位置, 新位置)。</summary>
        public static Pt? Find(IReadOnlyList<KeyValuePair<Pt, Pt>> pairs)
        {
            foreach (var candidate in pairs)
            {
                Pt shift = Shift(candidate);
                double tol = 1e-6 + 1e-9 * (Math.Abs(candidate.Key.X) + Math.Abs(candidate.Key.Y) + Math.Abs(shift.X) + Math.Abs(shift.Y));
                int same = 0;
                foreach (var pair in pairs)
                    if (Shift(pair).DistanceXY(shift) <= tol) same++;
                if (same * 2 > pairs.Count) return shift.DistanceXY(new Pt(0, 0)) > tol ? shift : (Pt?)null;
            }
            return null;
        }

        private static Pt Shift(KeyValuePair<Pt, Pt> pair) => new Pt(pair.Value.X - pair.Key.X, pair.Value.Y - pair.Key.Y);
    }
}
