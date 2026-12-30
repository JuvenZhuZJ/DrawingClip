using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using DrawingClip.Geometry;

namespace DrawingClip
{
    /// <summary>
    /// 只重畫顯示狀態有變的物件，不重生整張圖。
    /// 物件只標記「圖形需要更新」，內容不變。實際有沒有重畫會逐一核對，只要漏掉一個就改用整張圖重生。
    /// </summary>
    internal static class Redraw
    {
        // 各圖檔的物件上次是以什麼範圍畫出的；不在其中表示完整顯示
        private static readonly Dictionary<Document, Dictionary<ObjectId, ClipRegion>> Drawn = new Dictionary<Document, Dictionary<ObjectId, ClipRegion>>();
        private static readonly Dictionary<Document, Cost> Costs = new Dictionary<Document, Cost>();
        private static HashSet<ObjectId> _pending;
        private static int _failures;
        private static bool _probed, _modifies;
        private static string _last = "-";

        /// <summary>實測的時間，用來選較快的方式；物件佔圖面大部分時，整張重生可能反而較快。</summary>
        private sealed class Cost
        {
            public double PerObject, Partial, Full = -1;

            public bool PreferFull(int count) => Full >= 0 ? PerObject * count > Full : Partial > 2000; // 太慢時改用整張重生一次，以便比較
        }

        public static string Report() => $"{_last} failures={_failures} modifies={(_probed ? _modifies.ToString() : "?")}";

        /// <summary>更新畫面。</summary>
        /// <param name="inCommand">在本外掛的指令中。其他指令結束後呼叫時，必須確定不會留下復原紀錄才只重畫部分物件。</param>
        /// <param name="full">整張圖重生的方法。</param>
        public static void Update(Document doc, bool inCommand, System.Action full)
        {
            Dictionary<ObjectId, ClipRegion> now = ClipRegistry.Get(doc)?.Regions ?? new Dictionary<ObjectId, ClipRegion>();
            if (!Drawn.TryGetValue(doc, out var before)) before = new Dictionary<ObjectId, ClipRegion>();
            ObjectId[] changed = now.Where(p => !before.TryGetValue(p.Key, out ClipRegion old) || !Same(old, p.Value)).Select(p => p.Key)
                .Concat(before.Keys.Where(id => !now.ContainsKey(id))).Where(id => !id.IsErased).ToArray();

            var watch = System.Diagnostics.Stopwatch.StartNew();
            if (!Costs.TryGetValue(doc, out Cost cost)) Costs[doc] = cost = new Cost();
            bool partial = _failures < 2 && !cost.PreferFull(changed.Length) && (inCommand || (_probed && !_modifies)), done = partial && TryPartial(doc, changed);
            _last = $"redraw: changed={changed.Length} partial={(partial ? done ? "yes" : "failed" : "off")} {watch.ElapsedMilliseconds}ms";
            if (done && changed.Length > 0)
            {
                cost.Partial = watch.ElapsedMilliseconds;
                cost.PerObject = cost.Partial / changed.Length;
            }
            if (!done)
            {
                if (partial) _failures++;
                watch.Restart();
                full();
                cost.Full = watch.ElapsedMilliseconds;
                _last += $" full={watch.ElapsedMilliseconds}ms";
            }
            if (now.Count > 0) Drawn[doc] = now;
            else Drawn.Remove(doc);
        }

        public static void Forget(Document doc)
        {
            Drawn.Remove(doc);
            Costs.Remove(doc);
        }

        /// <summary>由顯示覆寫回報：此物件已重畫。</summary>
        public static void Seen(ObjectId id, WorldDraw wd)
        {
            if (_pending != null && wd.RegenType == RegenType.StandardDisplay) _pending.Remove(id);
        }

        private static bool Same(ClipRegion a, ClipRegion b) => a == b || a.Bands.SequenceEqual(b.Bands); // 範圍不可變，比對參考即可

        private static bool TryPartial(Document doc, ObjectId[] ids)
        {
            if (ids.Length == 0) return true;
            var probe = new Probe();
            RXClass[] classes = ids.Select(id => id.ObjectClass).Distinct().ToArray();
            int added = 0;
            bool check = !_probed;
            ObjectEventHandler onModified = (s, e) => _modifies = true;
            try
            {
                _pending = new HashSet<ObjectId>(ids);
                foreach (RXClass c in classes)
                {
                    Overrule.AddOverrule(c, probe, false);
                    added++;
                }
                if (!Overrule.Overruling) Overrule.Overruling = true;
                if (check) doc.Database.ObjectModified += onModified;
                using (doc.LockDocument())
                {
                    doc.PushDbmod(); // 圖面沒有真正變更，不應因此提示存檔
                    try
                    {
                        using (var tr = new OpenCloseTransaction())
                        {
                            foreach (ObjectId id in ids)
                                if (tr.GetObject(id, OpenMode.ForWrite, false, true) is Entity entity) entity.RecordGraphicsModified(true);
                            tr.Commit();
                        }
                        doc.TransactionManager.QueueForGraphicsFlush();
                        doc.TransactionManager.FlushGraphics();
                        doc.Editor.UpdateScreen();
                    }
                    finally { doc.PopDbmod(); }
                }
                _probed = true;
                return _pending.Count == 0 || !AnyVisible(_pending);
            }
            catch (System.Exception) { return false; }
            finally
            {
                if (check) doc.Database.ObjectModified -= onModified;
                _pending = null;
                for (int i = 0; i < added; i++) Overrule.RemoveOverrule(classes[i], probe);
                probe.Dispose();
            }
        }

        /// <summary>關閉或凍結圖層上的物件本來就不會重畫，不算漏掉。</summary>
        private static bool AnyVisible(IEnumerable<ObjectId> ids)
        {
            using (var tr = new OpenCloseTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Entity entity) || !entity.Visible) continue;
                    var layer = (LayerTableRecord)tr.GetObject(entity.LayerId, OpenMode.ForRead);
                    if (!layer.IsOff && !layer.IsFrozen) return true;
                }
                return false;
            }
        }

        /// <summary>重畫期間暫時註冊，用來得知沒有裁剪的物件也已重畫。</summary>
        private sealed class Probe : DrawableOverrule
        {
            public Probe() { SetCustomFilter(); }

            public override bool IsApplicable(RXObject subject) => _pending != null && subject is Entity e && _pending.Contains(e.ObjectId);

            public override bool WorldDraw(Drawable drawable, WorldDraw wd)
            {
                try { Seen(((Entity)drawable).ObjectId, wd); }
                catch (System.Exception) { }
                return base.WorldDraw(drawable, wd);
            }
        }
    }
}
