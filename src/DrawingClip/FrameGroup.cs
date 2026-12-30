using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;

namespace DrawingClip
{
    /// <summary>
    /// 將剖面框的物件組成一般的 AutoCAD 群組，移動時不會漏掉隱藏的部分。
    /// 群組會存入圖檔，刪除剖面框後仍保留，由使用者自行解散 (UNGROUP)；和剖面框在同一個復原步驟。
    /// </summary>
    internal static class FrameGroup
    {
        /// <summary>組成群組；物件已同屬一個群組時不重複建立。傳回 true 表示建立了新群組。</summary>
        public static bool Create(Document doc, IReadOnlyCollection<ObjectId> ids)
        {
            if (ids.Count < 2) return false;
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                if (GroupsWithAll(tr, ids).Any()) return false;
                var groups = (DBDictionary)tr.GetObject(doc.Database.GroupDictionaryId, OpenMode.ForWrite);
                var group = new Group("DrawingClip", true);
                groups.SetAt("*", group); // 匿名群組
                tr.AddNewlyCreatedDBObject(group, true);
                using (var members = new ObjectIdCollection(ids.ToArray())) group.Append(members);
                tr.Commit();
                return true;
            }
        }

        /// <summary>將新物件加入剖面框原有物件所屬的群組。</summary>
        public static void Extend(Document doc, IReadOnlyCollection<ObjectId> existing, IEnumerable<ObjectId> added)
        {
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                Group group = GroupsWithAll(tr, existing.Where(id => !id.IsErased).ToArray()).FirstOrDefault();
                if (group == null) return; // 已由使用者解散
                var members = new HashSet<ObjectId>(group.GetAllEntityIds());
                ObjectId[] missing = added.Where(id => !members.Contains(id)).ToArray();
                if (missing.Length == 0) return;
                group.UpgradeOpen();
                using (var append = new ObjectIdCollection(missing)) group.Append(append);
                tr.Commit();
            }
        }

        private static IEnumerable<Group> GroupsWithAll(Transaction tr, IReadOnlyCollection<ObjectId> ids)
        {
            if (ids.Count == 0) yield break;
            var reactors = tr.GetObject(ids.First(), OpenMode.ForRead).GetPersistentReactorIds();
            if (reactors == null) yield break;
            foreach (ObjectId id in reactors)
                if (!id.IsNull && !id.IsErased && tr.GetObject(id, OpenMode.ForRead) is Group group
                    && new HashSet<ObjectId>(group.GetAllEntityIds()).IsSupersetOf(ids))
                    yield return group;
        }
    }
}
