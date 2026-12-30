using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using DrawingClip.Geometry;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace DrawingClip
{
    /// <summary>一張 DWG 的裁剪狀態。只存在記憶體，不寫入圖檔。</summary>
    internal sealed class ClipSession
    {
        public readonly ClipBand Band;
        public readonly HashSet<ObjectId> Ids;
        public ClipSession(ClipBand band, IEnumerable<ObjectId> ids) { Band = band; Ids = new HashSet<ObjectId>(ids); }
    }

    /// <summary>
    /// 各圖檔的裁剪狀態。只要有任何狀態存在，才註冊覆寫與事件；最後一個移除時全部解除。
    /// </summary>
    internal static class ClipRegistry
    {
        private static readonly Dictionary<Document, ClipSession> Sessions = new Dictionary<Document, ClipSession>();
        // ObjectId 在同一次 AutoCAD 執行期間跨圖檔唯一
        private static Dictionary<ObjectId, ClipBand> _active = new Dictionary<ObjectId, ClipBand>();
        private static List<KeyValuePair<RXClass, Overrule>> _overrules;

        public static ClipSession Get(Document doc) => Sessions.TryGetValue(doc, out ClipSession s) ? s : null;

        public static bool TryGetBand(Entity entity, out ClipBand band) => _active.TryGetValue(entity.ObjectId, out band);

        /// <summary>設定 (或以 null 清除) 指定圖檔的狀態。呼叫端負責重生畫面。</summary>
        public static void Set(Document doc, ClipSession session)
        {
            if (session == null) Sessions.Remove(doc);
            else Sessions[doc] = session;
            Rebuild();
        }

        public static void Clear()
        {
            Sessions.Clear();
            Rebuild();
        }

        private static void Rebuild()
        {
            var active = new Dictionary<ObjectId, ClipBand>();
            foreach (ClipSession s in Sessions.Values)
                foreach (ObjectId id in s.Ids) active[id] = s.Band;
            _active = active;

            if (Sessions.Count > 0) Register();
            else Unregister();
        }

        private static void Register()
        {
            if (_overrules != null) return;
            _overrules = new List<KeyValuePair<RXClass, Overrule>>();
            var draw = new ClipDrawOverrule();
            var snap = new ClipSnapOverrule();
            foreach (var type in new[] { typeof(Line), typeof(Arc), typeof(Circle), typeof(Polyline) })
            {
                Add(type, draw);
                Add(type, snap);
            }
            // 交點可能由「未選取」的另一個圖元計算，因此套用到所有圖元再過濾
            Add(typeof(Entity), new ClipIntersectOverrule());

            // Overruling 是全程式共用開關；其他外掛可能也在用，解除時不關閉
            if (!Overrule.Overruling) Overrule.Overruling = true;
            CadApp.DocumentManager.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
        }

        private static void Add(System.Type type, Overrule overrule)
        {
            RXClass cls = RXObject.GetClass(type);
            Overrule.AddOverrule(cls, overrule, true);
            _overrules.Add(new KeyValuePair<RXClass, Overrule>(cls, overrule));
        }

        private static void Unregister()
        {
            if (_overrules == null) return;
            CadApp.DocumentManager.DocumentToBeDestroyed -= OnDocumentToBeDestroyed;
            var disposed = new HashSet<Overrule>();
            foreach (var pair in _overrules) Overrule.RemoveOverrule(pair.Key, pair.Value);
            foreach (var pair in _overrules)
                if (disposed.Add(pair.Value)) pair.Value.Dispose();
            _overrules = null;
        }

        private static void OnDocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e)
        {
            if (Sessions.ContainsKey(e.Document)) Set(e.Document, null);
        }
    }
}
