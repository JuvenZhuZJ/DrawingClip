using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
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
        /// <summary>選取的圖塊內，各圖塊定義被放置的位置 (含巢狀)，用來辨識圖塊內的鎖點屬於哪個放置。</summary>
        private readonly Dictionary<ObjectId, List<Matrix3d>> _placements = new Dictionary<ObjectId, List<Matrix3d>>();

        private const int MaxPlacements = 200000; // 避免極大量巢狀圖塊拖慢指令；超過的部分只少了切口端點
        private int _placementCount;

        public ClipSession(Database db, ClipBand band, IEnumerable<ObjectId> ids)
        {
            Band = band;
            Ids = new HashSet<ObjectId>(ids);
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var nested = new Dictionary<ObjectId, List<KeyValuePair<ObjectId, Matrix3d>>>();
                foreach (ObjectId id in Ids)
                    if (tr.GetObject(id, OpenMode.ForRead) is BlockReference br)
                        AddPlacement(tr, nested, br.BlockTableRecord, br.BlockTransform, 0);
                tr.Commit();
            }
        }

        private void AddPlacement(Transaction tr, Dictionary<ObjectId, List<KeyValuePair<ObjectId, Matrix3d>>> nested,
            ObjectId block, Matrix3d transform, int depth)
        {
            if (block.IsNull || depth > 16 || _placementCount++ > MaxPlacements) return;
            if (!_placements.TryGetValue(block, out List<Matrix3d> list)) _placements[block] = list = new List<Matrix3d>();
            list.Add(transform);

            if (!nested.TryGetValue(block, out var children))
            {
                nested[block] = children = new List<KeyValuePair<ObjectId, Matrix3d>>();
                foreach (ObjectId id in (BlockTableRecord)tr.GetObject(block, OpenMode.ForRead))
                    if (id.ObjectClass.DxfName == "INSERT" && tr.GetObject(id, OpenMode.ForRead) is BlockReference br)
                        children.Add(new KeyValuePair<ObjectId, Matrix3d>(br.BlockTableRecord, br.BlockTransform));
            }
            foreach (var child in children) AddPlacement(tr, nested, child.Key, transform * child.Value, depth + 1);
        }

        public bool IsPlacedAt(ObjectId block, Matrix3d transform)
        {
            if (!_placements.TryGetValue(block, out List<Matrix3d> list)) return false;
            var tolerance = new Tolerance(1e-6, 1e-4);
            foreach (Matrix3d m in list)
                if (m.IsEqualTo(transform, tolerance)) return true;
            return false;
        }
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
            if (Sessions.Remove(doc))
            {
                try { doc.Editor.PointFilter -= HiddenSnapFilter.OnPointFilter; }
                catch (System.Exception) { } // 圖檔關閉中，編輯器可能已不存在
            }
            if (session != null)
            {
                Sessions[doc] = session;
                doc.Editor.PointFilter += HiddenSnapFilter.OnPointFilter;
            }
            Rebuild();
        }

        /// <summary>若 entity 是某個已裁剪圖塊的內容，傳回該圖檔的窄帶。</summary>
        public static bool TryGetBlockBand(Entity entity, Matrix3d insertion, out ClipBand band)
        {
            foreach (ClipSession s in Sessions.Values)
                if (s.IsPlacedAt(entity.OwnerId, insertion)) { band = s.Band; return true; }
            band = null;
            return false;
        }

        public static void Clear()
        {
            foreach (Document doc in new List<Document>(Sessions.Keys)) Set(doc, null);
        }

        private static void Rebuild()
        {
            var active = new Dictionary<ObjectId, ClipBand>();
            foreach (ClipSession s in Sessions.Values)
                foreach (ObjectId id in s.Ids) active[id] = s.Band;
            _active = active;

            Unregister();
            if (Sessions.Count > 0) Register();
        }

        private static void Register()
        {
            _overrules = new List<KeyValuePair<RXClass, Overrule>>();
            var draw = new ClipDrawOverrule();
            var snap = new ClipSnapOverrule();
            // 顯示覆寫只註冊到選取物件實際的類別 (圖塊、文字、各種標註等)
            var classes = new HashSet<RXClass>();
            foreach (ObjectId id in _active.Keys) classes.Add(id.ObjectClass);
            foreach (RXClass cls in classes) Add(cls, draw);
            foreach (var type in new[] { typeof(Line), typeof(Arc), typeof(Circle), typeof(Polyline) })
                Add(RXObject.GetClass(type), snap);
            // 交點可能由「未選取」的另一個圖元計算，因此套用到所有圖元再過濾
            Add(RXObject.GetClass(typeof(Entity)), new ClipIntersectOverrule());

            // Overruling 是全程式共用開關；其他外掛可能也在用，解除時不關閉
            if (!Overrule.Overruling) Overrule.Overruling = true;
            CadApp.DocumentManager.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
        }

        private static void Add(RXClass cls, Overrule overrule)
        {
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
