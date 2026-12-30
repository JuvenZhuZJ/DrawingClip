using System;
using System.Collections.Generic;

namespace DrawingClip.Geometry
{
    /// <summary>一個物件的可見範圍：一或多個剖面框的聯集。</summary>
    internal sealed class ClipRegion
    {
        public readonly IReadOnlyList<ClipBand> Bands;

        public ClipRegion(params ClipBand[] bands)
        {
            if (bands.Length == 0) throw new ArgumentException("At least one band is required.");
            Bands = bands;
        }

        public bool Contains(Pt p)
        {
            foreach (ClipBand b in Bands) if (b.Contains(p)) return true;
            return false;
        }

        /// <summary>p 位於 path 上、但在所有框外，也就是屬於被隱藏的部分。</summary>
        public bool Hides(ClipPath path, Pt p)
        {
            if (Contains(p)) return false;
            for (int i = 0; i < path.Segments.Count; i++)
                if (p.DistanceXY(new Piece(path.Segments[i], i, 0, 1).Closest(p)) <= Bands[0].Tol * 100) return true;
            return false;
        }

        public ClipResult Clip(ClipPath path)
        {
            var result = new ClipResult { FullyVisible = true };
            List<Piece> run = null;
            int first = -1, last = -1;

            for (int i = 0; i < path.Segments.Count; i++)
            {
                var seg = path.Segments[i];
                if (seg.Length <= 1e-12) continue; // 重複頂點不影響連續性
                if (first < 0) first = i;
                last = i;

                var spans = Spans(seg);
                if (spans.Count != 1 || spans[0].Key != 0 || spans[0].Value != 1) result.FullyVisible = false;

                bool continues = false;
                foreach (var s in spans)
                {
                    if (run == null || s.Key != 0) result.Runs.Add(run = new List<Piece>());
                    run.Add(new Piece(seg, i, s.Key, s.Value));
                    continues = s.Value == 1;
                }
                if (!continues) run = null;
            }

            if (path.Closed && !result.FullyVisible && result.Runs.Count > 1) JoinAcrossStart(result, first, last);
            return result;
        }

        /// <summary>合併各框的可見參數範圍，重疊或相接的合成一段。</summary>
        private List<KeyValuePair<double, double>> Spans(Segment seg)
        {
            if (Bands.Count == 1) return Bands[0].Spans(seg);
            var all = new List<KeyValuePair<double, double>>();
            foreach (ClipBand b in Bands) all.AddRange(b.Spans(seg));
            all.Sort((a, b) => a.Key.CompareTo(b.Key));

            var merged = new List<KeyValuePair<double, double>>();
            double gap = Bands[0].Tol / seg.Length;
            foreach (var s in all)
            {
                int n = merged.Count - 1;
                if (n >= 0 && s.Key <= merged[n].Value + gap)
                    merged[n] = new KeyValuePair<double, double>(merged[n].Key, Math.Max(merged[n].Value, s.Value));
                else merged.Add(s);
            }
            return merged;
        }

        /// <summary>封閉圖形的起點不是真正的斷點，將尾段與首段接回。</summary>
        private static void JoinAcrossStart(ClipResult result, int first, int last)
        {
            var head = result.Runs[0];
            var tail = result.Runs[result.Runs.Count - 1];
            Piece h = head[0], t = tail[tail.Count - 1];
            if (h.Index != first || h.T0 != 0 || t.Index != last || t.T1 != 1) return;

            if (first == last) // 整圓：合成單一弧段，避免在 0 度多出假端點
                tail[tail.Count - 1] = new Piece(t.Seg, t.Index, t.T0, 1 + h.T1);
            else
                tail.AddRange(head);
            result.Runs.RemoveAt(0);
        }
    }
}
