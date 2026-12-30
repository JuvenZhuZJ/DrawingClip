using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace DrawingClip
{
    /// <summary>
    /// 剖面框的物件在選取時視為一組：選到一個就選取全部，包括隱藏的部分，移動時不會漏掉。
    /// 只存在記憶體，不建立 AutoCAD 群組，不寫入圖檔；刪除剖面框後仍保留，直到解散或關閉圖檔。
    /// </summary>
    internal static class FrameGroup
    {
        private static readonly Dictionary<Document, IReadOnlyList<HashSet<ObjectId>>> Groups = new Dictionary<Document, IReadOnlyList<HashSet<ObjectId>>>();
        private static bool _adding;

        public static IReadOnlyList<HashSet<ObjectId>> Get(Document doc) =>
            Groups.TryGetValue(doc, out var groups) ? groups : new HashSet<ObjectId>[0];

        /// <summary>設定圖檔的所有群組。清單和其中的集合都不會再修改，因此可直接留作復原紀錄。</summary>
        public static void Set(Document doc, IReadOnlyList<HashSet<ObjectId>> groups)
        {
            bool had = Groups.Remove(doc);
            if (groups.Count > 0) Groups[doc] = groups;
            if (had == groups.Count > 0) return;
            if (had)
            {
                try { doc.Editor.SelectionAdded -= OnSelectionAdded; }
                catch (System.Exception) { } // 圖檔關閉中，編輯器可能已不存在
                if (Groups.Count == 0) CadApp.DocumentManager.DocumentToBeDestroyed -= OnDocumentToBeDestroyed;
            }
            else
            {
                doc.Editor.SelectionAdded += OnSelectionAdded;
                if (Groups.Count == 1) CadApp.DocumentManager.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
            }
        }

        /// <summary>組成一組；已同屬一組時不重複建立。傳回 true 表示建立了新的一組。</summary>
        public static bool Create(Document doc, IReadOnlyCollection<ObjectId> ids)
        {
            var groups = Get(doc);
            if (ids.Count < 2 || groups.Any(g => g.IsSupersetOf(ids))) return false;
            Set(doc, groups.Concat(new[] { new HashSet<ObjectId>(ids) }).ToArray());
            return true;
        }

        /// <summary>將新物件加入 existing 所屬的一組；該組已解散時不做任何事。</summary>
        public static void Extend(Document doc, IReadOnlyCollection<ObjectId> existing, IEnumerable<ObjectId> added)
        {
            var groups = Get(doc);
            HashSet<ObjectId> own = groups.FirstOrDefault(g => g.IsSupersetOf(existing));
            if (own != null) Set(doc, groups.Select(g => g == own ? new HashSet<ObjectId>(g.Concat(added)) : g).ToArray());
        }

        /// <summary>解散包含任一物件的所有組，傳回解散的數量。</summary>
        public static int Dissolve(Document doc, ICollection<ObjectId> ids)
        {
            var groups = Get(doc);
            var rest = groups.Where(g => !g.Overlaps(ids)).ToArray();
            if (rest.Length < groups.Count) Set(doc, rest);
            return groups.Count - rest.Length;
        }

        public static void ClearAll()
        {
            foreach (Document doc in Groups.Keys.ToArray()) Set(doc, new HashSet<ObjectId>[0]);
        }

        /// <summary>和 AutoCAD 的群組相同，以 PICKSTYLE (Ctrl+Shift+A) 開關。</summary>
        public static bool Enabled => (Convert.ToInt32(CadApp.GetSystemVariable("PICKSTYLE")) & 1) != 0;

        private static void OnSelectionAdded(object sender, SelectionAddedEventArgs e)
        {
            if (_adding) return;
            _adding = true;
            try
            {
                Document doc = ((Editor)sender).Document;
                // 本外掛自己的選取 (例如再新增一個剖面框) 只取使用者選到的物件
                if (e.AddedObjects == null || e.AddedObjects.Count == 0 || !Enabled
                    || (doc.CommandInProgress ?? "").StartsWith("DRAWINGCLIP", StringComparison.OrdinalIgnoreCase)) return;
                ObjectId[] picked = e.AddedObjects.GetObjectIds();
                var known = new HashSet<ObjectId>(picked);
                if (e.Selection != null) known.UnionWith(e.Selection.GetObjectIds());
                foreach (HashSet<ObjectId> group in Get(doc))
                    if (group.Overlaps(picked))
                        foreach (ObjectId id in group)
                            if (!id.IsErased && known.Add(id)) e.Add(new SelectedObject(id, SelectionMethod.NonGraphical, IntPtr.Zero));
            }
            catch (System.Exception) { } // 不影響一般選取
            finally { _adding = false; }
        }

        private static void OnDocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e) => Set(e.Document, new HashSet<ObjectId>[0]);
    }
}
