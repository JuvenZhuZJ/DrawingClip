using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using DrawingClip.Geometry;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace DrawingClip
{
    /// <summary>一個剖面框：範圍，以及由它裁剪的物件。</summary>
    internal sealed class ClipFrame
    {
        public readonly ClipBand Band;
        public readonly HashSet<ObjectId> Ids;
        /// <summary>部分物件在建立此框時的位置，用來察覺物件被整批移動。</summary>
        public readonly Dictionary<ObjectId, Pt> Anchors;

        /// <summary>暫時完整顯示：框改以虛線標示，物件不裁剪。</summary>
        public readonly bool Paused;

        /// <summary>
        /// 建立此框時已被較早的框裁剪的物件：在可見部分上再裁剪，因此只套用此框，不與較早的框取聯集。
        /// 刪除此框後，較早的框自然恢復作用。
        /// </summary>
        public readonly HashSet<ObjectId> Exclusive;

        public ClipFrame With(ClipBand band) => new ClipFrame(band, Ids, Paused, Exclusive);
        public ClipFrame With(bool paused) => new ClipFrame(Band, Ids, paused, Exclusive);
        public ClipFrame WithAdded(IEnumerable<ObjectId> ids) => new ClipFrame(Band, Ids.Concat(ids), Paused, Exclusive);

        public ClipFrame(ClipBand band, IEnumerable<ObjectId> ids, bool paused = false, IEnumerable<ObjectId> exclusive = null)
        {
            Exclusive = new HashSet<ObjectId>(exclusive ?? new ObjectId[0]);
            Band = band;
            Paused = paused;
            Ids = new HashSet<ObjectId>(ids);
            Anchors = FrameFollow.Anchors(Ids);
        }
    }

    /// <summary>一張 DWG 目前的裁剪狀態。只存在記憶體，不寫入圖檔；每次變更都建立新的一份。</summary>
    internal sealed class ClipSession : IDisposable
    {
        private const int MaxPlacements = 200000; // 避免極大量巢狀圖塊拖慢；超過的部分只少了切口端點

        public readonly IReadOnlyList<ClipFrame> Frames;
        /// <summary>每個被裁剪物件的可見範圍。同一物件屬於多個剖面框時取聯集。</summary>
        public readonly Dictionary<ObjectId, ClipRegion> Regions;
        /// <summary>每個物件最近一次的繪製結果，供「加入物件」說明為何沒有被裁剪。</summary>
        public readonly Dictionary<ObjectId, string> DrawLog = new Dictionary<ObjectId, string>();

        private readonly List<RangeFrame> _outlines = new List<RangeFrame>();
        // 複雜圖塊的外框計算較慢，每個視埠重生都會用到；以放置位置判斷是否仍有效
        private readonly Dictionary<ObjectId, KeyValuePair<Matrix3d, Extents3d>> _blockExtents;
        // 圖塊定義 → 它在選取圖塊中被放置的位置 (含巢狀) 及最上層圖塊，用來辨識圖塊內的鎖點屬於哪個放置
        private Dictionary<ObjectId, List<KeyValuePair<Matrix3d, ObjectId>>> _placements;
        private int _placementCount;

        /// <param name="suspended">編輯期間暫時完整顯示的物件。</param>
        /// <param name="editing">編輯中的剖面框，不顯示其靜態外框。</param>
        public ClipSession(IEnumerable<ClipFrame> frames, ICollection<ObjectId> suspended, ClipFrame editing, ClipSession previous)
        {
            Frames = frames.ToArray();
            _blockExtents = previous?._blockExtents ?? new Dictionary<ObjectId, KeyValuePair<Matrix3d, Extents3d>>();

            foreach (ClipFrame f in Frames)
                if (f != editing) _outlines.Add(new RangeFrame(f.Band, f.Paused));
            Regions = RegionsOf(Frames, suspended);
        }

        /// <summary>這些剖面框共同產生的可見範圍。</summary>
        public static Dictionary<ObjectId, ClipRegion> RegionsOf(IEnumerable<ClipFrame> frames, IEnumerable<ObjectId> suspended = null)
        {
            // 暫時顯示的框：它的物件一律完整顯示，即使也屬於其他框
            var full = new HashSet<ObjectId>(suspended ?? new ObjectId[0]);
            foreach (ClipFrame f in frames)
                if (f.Paused) full.UnionWith(f.Ids);

            var bands = new Dictionary<ObjectId, List<ClipBand>>();
            foreach (ClipFrame f in frames)
                foreach (ObjectId id in f.Ids)
                {
                    if (full.Contains(id)) continue;
                    if (f.Exclusive.Contains(id)) bands.Remove(id);
                    if (!bands.TryGetValue(id, out List<ClipBand> list)) bands[id] = list = new List<ClipBand>();
                    list.Add(f.Band);
                }
            return bands.ToDictionary(p => p.Key, p => new ClipRegion(p.Value.ToArray()));
        }

        /// <summary>游標停在框線上時變紅，表示可以點選；null 為全部恢復原色。</summary>
        public void Highlight(ClipFrame frame)
        {
            foreach (RangeFrame outline in _outlines) outline.SetHot(frame != null && outline.Band == frame.Band);
        }

        public void Dispose()
        {
            foreach (RangeFrame outline in _outlines) outline.Dispose();
            _outlines.Clear();
        }

        /// <summary>判斷圖元在某個框的內、外或跨越邊界。</summary>
        public Overlap Classify(Entity entity, ClipBand band)
        {
            // 無限長的線沒有可靠的外框
            if (entity is Xline || entity is Ray) return Overlap.Crossing;
            try
            {
                if (!(entity is BlockReference br)) return Classify(entity.GeometricExtents, band);
                Extents3d box = BlockExtents(br);
                // 圖塊內可能有不計入外框的圖形，因此「在範圍內」仍套用裁剪邊界
                if (Classify(box, band) != Overlap.Outside) return Overlap.Crossing;
                // 屬性要逐一開啟，較慢；只有圖塊本身在範圍外時才需要
                if (br.AttributeCollection.Count == 0) return Overlap.Outside;
                AddAttributes(br, ref box);
                return Classify(box, band) == Overlap.Outside ? Overlap.Outside : Overlap.Crossing;
            }
            catch (System.Exception) { return Overlap.Crossing; } // 無法取得外框時交給裁剪邊界處理
        }

        private static Overlap Classify(Extents3d box, ClipBand band) =>
            band.Classify(EntityGeometry.ToPt(box.MinPoint), EntityGeometry.ToPt(box.MaxPoint));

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
            return box;
        }

        /// <summary>屬性文字可能超出圖塊外框，必須一併計入，否則會誤把可見的屬性隱藏。</summary>
        internal static void AddAttributes(BlockReference br, ref Extents3d box)
        {
            if (br.AttributeCollection.Count == 0) return;
            using (var tr = new OpenCloseTransaction())
            {
                foreach (ObjectId id in br.AttributeCollection)
                    if (tr.GetObject(id, OpenMode.ForRead) is AttributeReference a && a.Visible && !a.Invisible
                        && !string.IsNullOrWhiteSpace(a.TextString))
                        box.AddExtents(a.GeometricExtents);
                tr.Commit();
            }
        }

        /// <summary>若 entity 是某個已裁剪圖塊的內容，傳回該圖塊的可見範圍。</summary>
        public ClipRegion FindBlockRegion(Entity entity, Matrix3d insertion)
        {
            if (_placements == null) BuildPlacements();
            if (!_placements.TryGetValue(entity.OwnerId, out var list)) return null;
            var tolerance = new Tolerance(1e-6, 1e-4);
            foreach (var p in list)
                if (p.Key.IsEqualTo(insertion, tolerance)) return Regions[p.Value];
            return null;
        }

        /// <summary>第一次需要圖塊內鎖點時才建立，並略過範圍外的圖塊，不拖慢裁剪指令。</summary>
        private void BuildPlacements()
        {
            _placements = new Dictionary<ObjectId, List<KeyValuePair<Matrix3d, ObjectId>>>();
            using (var tr = new OpenCloseTransaction())
            {
                var nested = new Dictionary<ObjectId, List<KeyValuePair<ObjectId, Matrix3d>>>();
                foreach (var pair in Regions)
                    if (!pair.Key.IsErased && tr.GetObject(pair.Key, OpenMode.ForRead) is BlockReference br
                        && pair.Value.Bands.Any(b => Classify(br, b) != Overlap.Outside))
                        AddPlacement(tr, nested, br.ObjectId, br.BlockTableRecord, br.BlockTransform, 0);
                tr.Commit();
            }
        }

        private void AddPlacement(Transaction tr, Dictionary<ObjectId, List<KeyValuePair<ObjectId, Matrix3d>>> nested,
            ObjectId top, ObjectId block, Matrix3d transform, int depth)
        {
            if (block.IsNull || depth > 16 || _placementCount++ > MaxPlacements) return;
            if (!_placements.TryGetValue(block, out var list)) _placements[block] = list = new List<KeyValuePair<Matrix3d, ObjectId>>();
            list.Add(new KeyValuePair<Matrix3d, ObjectId>(transform, top));

            if (!nested.TryGetValue(block, out var children))
            {
                nested[block] = children = new List<KeyValuePair<ObjectId, Matrix3d>>();
                foreach (ObjectId id in (BlockTableRecord)tr.GetObject(block, OpenMode.ForRead))
                    if (id.ObjectClass.DxfName == "INSERT" && tr.GetObject(id, OpenMode.ForRead) is BlockReference br)
                        children.Add(new KeyValuePair<ObjectId, Matrix3d>(br.BlockTableRecord, br.BlockTransform));
            }
            foreach (var child in children) AddPlacement(tr, nested, top, child.Key, transform * child.Value, depth + 1);
        }
    }

    /// <summary>
    /// 各圖檔的裁剪狀態。只要有任何狀態存在，才註冊覆寫與事件；最後一個移除時全部解除。
    /// </summary>
    internal static class ClipRegistry
    {
        private static readonly Dictionary<Document, ClipSession> Sessions = new Dictionary<Document, ClipSession>();
        // ObjectId 在同一次 AutoCAD 執行期間跨圖檔唯一
        private static Dictionary<ObjectId, KeyValuePair<ClipSession, ClipRegion>> _active = new Dictionary<ObjectId, KeyValuePair<ClipSession, ClipRegion>>();
        private static List<KeyValuePair<RXClass, Overrule>> _overrules;

        public static ClipSession Get(Document doc) => Sessions.TryGetValue(doc, out ClipSession s) ? s : null;

        public static IReadOnlyList<ClipFrame> Frames(Document doc) => Get(doc)?.Frames ?? new ClipFrame[0];

        public static bool TryGet(Entity entity, out ClipSession session, out ClipRegion region)
        {
            bool found = _active.TryGetValue(entity.ObjectId, out var pair);
            session = pair.Key;
            region = pair.Value;
            return found;
        }

        public static ClipRegion FindBlockRegion(Entity entity, Matrix3d insertion)
        {
            foreach (ClipSession s in Sessions.Values)
            {
                ClipRegion region = s.FindBlockRegion(entity, insertion);
                if (region != null) return region;
            }
            return null;
        }

        /// <summary>設定指定圖檔的所有剖面框；空清單代表清除。呼叫端負責重生畫面。</summary>
        public static void Set(Document doc, IReadOnlyCollection<ClipFrame> frames, ICollection<ObjectId> suspended = null, ClipFrame editing = null)
        {
            ClipSession old = Get(doc);
            if (old != null)
            {
                Sessions.Remove(doc);
                old.Dispose();
                try
                {
                    doc.Editor.PointFilter -= HiddenSnapFilter.OnPointFilter;
                    doc.Editor.PointMonitor -= FrameClick.OnPointMonitor;
                }
                catch (System.Exception) { } // 圖檔關閉中，編輯器可能已不存在
            }
            if (frames.Count > 0)
            {
                Sessions[doc] = new ClipSession(frames, suspended, editing, old);
                doc.Editor.PointFilter += HiddenSnapFilter.OnPointFilter;
                doc.Editor.PointMonitor += FrameClick.OnPointMonitor;
            }
            Rebuild();
        }

        public static void Clear(Document doc) => Set(doc, new ClipFrame[0]);

        public static void ClearAll()
        {
            foreach (Document doc in Sessions.Keys.ToArray()) Clear(doc);
        }

        private static void Rebuild()
        {
            var active = new Dictionary<ObjectId, KeyValuePair<ClipSession, ClipRegion>>();
            foreach (ClipSession s in Sessions.Values)
                foreach (var pair in s.Regions) active[pair.Key] = new KeyValuePair<ClipSession, ClipRegion>(s, pair.Value);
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
            foreach (RXClass cls in new HashSet<RXClass>(_active.Keys.Select(id => id.ObjectClass))) Add(cls, draw);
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
            FrameClick.Start();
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
            FrameClick.Stop();
            foreach (var pair in _overrules) Overrule.RemoveOverrule(pair.Key, pair.Value);
            foreach (Overrule o in _overrules.Select(p => p.Value).Distinct().ToArray()) o.Dispose();
            _overrules = null;
        }

        private static void OnDocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e)
        {
            if (Sessions.ContainsKey(e.Document)) Clear(e.Document);
            Redraw.Forget(e.Document);
        }
    }
}
