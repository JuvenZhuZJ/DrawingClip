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
        /// <summary>裁剪期間顯示在畫面上的範圍框，由 <see cref="ClipRegistry"/> 建立與清除。</summary>
        public RangeFrame Frame;
        /// <summary>選取的圖塊內，各圖塊定義被放置的位置 (含巢狀)，用來辨識圖塊內的鎖點屬於哪個放置。</summary>
        private Dictionary<ObjectId, List<Matrix3d>> _placements;
        // 複雜圖塊的外框計算較慢，每個視埠重生都會用到；以放置位置判斷是否仍有效
        private readonly Dictionary<ObjectId, KeyValuePair<Matrix3d, Extents3d>> _blockExtents =
            new Dictionary<ObjectId, KeyValuePair<Matrix3d, Extents3d>>();

        private const int MaxPlacements = 200000; // 避免極大量巢狀圖塊拖慢指令；超過的部分只少了切口端點
        private int _placementCount;

        public ClipSession(ClipBand band, IEnumerable<ObjectId> ids)
        {
            Band = band;
            Ids = new HashSet<ObjectId>(ids);
        }

        /// <summary>判斷圖元在範圍內、外或跨越邊界。</summary>
        public Overlap Classify(Entity entity)
        {
            try
            {
                Extents3d box = entity is BlockReference br ? BlockExtents(br) : entity.GeometricExtents;
                return Band.Classify(EntityGeometry.ToPt(box.MinPoint), EntityGeometry.ToPt(box.MaxPoint));
            }
            catch (System.Exception) { return Overlap.Crossing; } // 無法取得外框時交給裁剪邊界處理
        }

        private Extents3d BlockExtents(BlockReference br)
        {
            Matrix3d position = br.BlockTransform;
            Extents3d box;
            if (_blockExtents.TryGetValue(br.ObjectId, out var cached) && cached.Key == position) box = cached.Value;
            else
            {
                box = br.GeometricExtents;
                _blockExtents[br.ObjectId] = new KeyValuePair<Matrix3d, Extents3d>(position, box);
            }

            // 屬性文字可能超出圖塊外框，必須一併計入，否則會誤把可見的屬性隱藏
            if (br.AttributeCollection.Count > 0)
                using (var tr = new OpenCloseTransaction())
                {
                    foreach (ObjectId id in br.AttributeCollection)
                        if (tr.GetObject(id, OpenMode.ForRead) is AttributeReference a && a.Visible && !a.Invisible
                            && !string.IsNullOrWhiteSpace(a.TextString))
                            box.AddExtents(a.GeometricExtents);
                    tr.Commit();
                }
            return box;
        }

        /// <summary>第一次需要圖塊內鎖點時才建立，並略過範圍外的圖塊，不拖慢裁剪指令。</summary>
        private void BuildPlacements()
        {
            _placements = new Dictionary<ObjectId, List<Matrix3d>>();
            using (var tr = new OpenCloseTransaction())
            {
                var nested = new Dictionary<ObjectId, List<KeyValuePair<ObjectId, Matrix3d>>>();
                foreach (ObjectId id in Ids)
                    if (!id.IsErased && tr.GetObject(id, OpenMode.ForRead) is BlockReference br && Classify(br) != Overlap.Outside)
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
            if (_placements == null) BuildPlacements();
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
        private static Dictionary<ObjectId, ClipSession> _active = new Dictionary<ObjectId, ClipSession>();
        private static List<KeyValuePair<RXClass, Overrule>> _overrules;

        public static ClipSession Get(Document doc) => Sessions.TryGetValue(doc, out ClipSession s) ? s : null;

        public static bool TryGetSession(Entity entity, out ClipSession session) => _active.TryGetValue(entity.ObjectId, out session);

        public static bool TryGetBand(Entity entity, out ClipBand band)
        {
            bool found = _active.TryGetValue(entity.ObjectId, out ClipSession session);
            band = session?.Band;
            return found;
        }

        /// <summary>設定 (或以 null 清除) 指定圖檔的狀態。呼叫端負責重生畫面。</summary>
        public static void Set(Document doc, ClipSession session)
        {
            if (Sessions.TryGetValue(doc, out ClipSession old))
            {
                Sessions.Remove(doc);
                old.Frame?.Dispose();
                old.Frame = null;
                try { doc.Editor.PointFilter -= HiddenSnapFilter.OnPointFilter; }
                catch (System.Exception) { } // 圖檔關閉中，編輯器可能已不存在
            }
            if (session != null)
            {
                Sessions[doc] = session;
                session.Frame = new RangeFrame(session.Band, withHandles: false);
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
            var active = new Dictionary<ObjectId, ClipSession>();
            foreach (ClipSession s in Sessions.Values)
                foreach (ObjectId id in s.Ids) active[id] = s;
            _active = active;

            Unregister();
            if (Sessions.Count > 0) Register();
        }

        private static void Register()
        {
            _overrules = new List<KeyValuePair<RXClass, Overrule>>();
            var draw = new ClipDrawOverrule();
            var snap = new ClipSnapOverrule();
            var intersect = new ClipIntersectOverrule();
            // 顯示覆寫只註冊到選取物件實際的類別 (圖塊、文字、各種標註等)
            var classes = new HashSet<RXClass>();
            foreach (ObjectId id in _active.Keys) classes.Add(id.ObjectClass);
            foreach (RXClass cls in classes) Add(cls, draw);
            foreach (var type in new[] { typeof(Line), typeof(Arc), typeof(Circle), typeof(Polyline) })
            {
                Add(RXObject.GetClass(type), snap);
                // 交點可能由「未選取」的另一個圖元計算，因此不能只套用到選取物件。
                // 不註冊到 Entity：會拖慢全圖重生；其他類型的帶外交點由 HiddenSnapFilter 過濾
                Add(RXObject.GetClass(type), intersect);
            }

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
