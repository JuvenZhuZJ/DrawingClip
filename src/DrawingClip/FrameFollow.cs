using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using DrawingClip.Geometry;

namespace DrawingClip
{
    /// <summary>
    /// 剖面框的物件被整批移動後 (包括復原、重做)，框跟著移到相同位置。
    /// 只抽查部分物件的位置，每個指令結束後的檢查才不會拖慢 AutoCAD。
    /// </summary>
    internal static class FrameFollow
    {
        private const int Samples = 51;

        /// <summary>記下抽查物件目前的位置。</summary>
        public static Dictionary<ObjectId, Pt> Anchors(ICollection<ObjectId> ids)
        {
            var anchors = new Dictionary<ObjectId, Pt>();
            int step = Math.Max(1, ids.Count / Samples);
            using (var tr = new OpenCloseTransaction())
            {
                foreach (ObjectId id in ids.Where((id, i) => i % step == 0))
                    if (TryLocate(tr, id, out Pt p)) anchors[id] = p;
                tr.Commit();
            }
            return anchors;
        }

        public static void OnCommandEnded(object sender, CommandEventArgs e)
        {
            try
            {
                if (e.GlobalCommandName.StartsWith("DRAWINGCLIP", StringComparison.OrdinalIgnoreCase)) return;
                var doc = (Document)sender;
                if (Update(doc)) doc.Editor.Regen();
            }
            catch (System.Exception) { } // 跟隨失敗時框留在原處，不影響使用者的指令
        }

        /// <summary>檢查並移動剖面框；有變更時傳回 true。呼叫端負責重生畫面。</summary>
        public static bool Update(Document doc)
        {
            ClipSession session = ClipRegistry.Get(doc);
            if (session == null) return false;
            bool changed = false;
            var frames = new List<ClipFrame>();
            using (var tr = new OpenCloseTransaction())
            {
                foreach (ClipFrame frame in session.Frames)
                {
                    var pairs = new List<KeyValuePair<Pt, Pt>>();
                    foreach (var anchor in frame.Anchors)
                        if (TryLocate(tr, anchor.Key, out Pt now)) pairs.Add(new KeyValuePair<Pt, Pt>(anchor.Value, now));
                    Pt? shift = CommonShift.Find(pairs);
                    changed |= shift != null;
                    frames.Add(shift == null ? frame : new ClipFrame(frame.Band.Shift(shift.Value.X, shift.Value.Y), frame.Ids));
                }
                tr.Commit();
            }
            if (changed) ClipRegistry.Set(doc, frames, paused: session.Paused);
            return changed;
        }

        private static bool TryLocate(Transaction tr, ObjectId id, out Pt p)
        {
            p = default(Pt);
            if (id.IsErased) return false;
            try
            {
                switch (tr.GetObject(id, OpenMode.ForRead))
                {
                    case BlockReference br: p = EntityGeometry.ToPt(br.Position); return true; // 比計算圖塊外框快得多
                    case Xline x: p = EntityGeometry.ToPt(x.BasePoint); return true;
                    case Ray r: p = EntityGeometry.ToPt(r.BasePoint); return true;
                    case Entity entity: p = EntityGeometry.ToPt(entity.GeometricExtents.MinPoint); return true;
                    default: return false;
                }
            }
            catch (System.Exception) { return false; }
        }
    }
}
