using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace DrawingClip
{
    /// <summary>
    /// 讓 AutoCAD 的復原、重做也適用於剖面框。
    /// 剖面框只在記憶體中，AutoCAD 無從復原；因此在圖檔資料庫放一個「已刪除」的記錄存放目前的狀態編號。
    /// 編號會隨 U、UNDO、REDO 改變，指令結束後依編號取回當時的剖面框。已刪除的物件不會存入 DWG。
    /// </summary>
    internal static class FrameHistory
    {
        private sealed class State
        {
            public readonly IReadOnlyCollection<ClipFrame> Frames;
            public readonly IReadOnlyList<HashSet<ObjectId>> Groups;
            public State(IReadOnlyCollection<ClipFrame> frames, IReadOnlyList<HashSet<ObjectId>> groups) { Frames = frames; Groups = groups; }
        }

        private sealed class History
        {
            public ObjectId Marker;
            public int Current;
            public readonly List<State> States = new List<State> { new State(new ClipFrame[0], new HashSet<ObjectId>[0]) }; // 0 = 沒有剖面框
        }

        private static readonly Dictionary<Document, History> Histories = new Dictionary<Document, History>();
        private static string _lastError = "-";

        /// <summary>在改變剖面框的指令中呼叫，將目前狀態記為一個可復原的步驟。</summary>
        public static void Record(Document doc)
        {
            if (!Histories.TryGetValue(doc, out History h))
            {
                Histories[doc] = h = new History();
                doc.CommandEnded += OnCommandEnded;
                doc.CommandCancelled += OnCommandEnded;
                if (Histories.Count == 1) CadApp.DocumentManager.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
            }
            h.States.Add(new State(ClipRegistry.Frames(doc).ToArray(), FrameGroup.Get(doc)));
            h.Current = h.States.Count - 1;

            doc.PushDbmod(); // 圖面沒有真正變更，不應因此提示存檔
            try
            {
                if (h.Marker.IsNull) h.Marker = CreateMarker(doc.Database);
                using (var tr = new OpenCloseTransaction())
                {
                    using (var data = Number(h.Current)) ((Xrecord)tr.GetObject(h.Marker, OpenMode.ForWrite, true)).Data = data;
                    tr.Commit();
                }
            }
            catch (System.Exception ex) { _lastError = ex.Message; } // 只影響復原，剖面框照常運作
            finally { doc.PopDbmod(); }
        }

        /// <summary>先以編號 0 建立並關閉，之後寫入的編號才會個別記入復原紀錄。</summary>
        private static ObjectId CreateMarker(Database db)
        {
            using (var tr = new OpenCloseTransaction())
            using (var data = Number(0))
            {
                var record = new Xrecord { Data = data };
                ObjectId id = db.AddDBObject(record);
                tr.AddNewlyCreatedDBObject(record, true);
                record.Erase();
                tr.Commit();
                return id;
            }
        }

        private static ResultBuffer Number(int n) => new ResultBuffer(new TypedValue((int)DxfCode.Int32, n));

        private static int Read(ObjectId marker)
        {
            using (var tr = new OpenCloseTransaction())
            {
                int n = 0;
                if (tr.GetObject(marker, OpenMode.ForRead, true) is Xrecord record)
                    using (ResultBuffer data = record.Data)
                        if (data != null) n = Convert.ToInt32(data.AsArray()[0].Value);
                tr.Commit();
                return n;
            }
        }

        private static void OnCommandEnded(object sender, CommandEventArgs e)
        {
            try
            {
                if (e.GlobalCommandName.StartsWith("DRAWINGCLIP", StringComparison.OrdinalIgnoreCase)) return;
                var doc = (Document)sender;
                bool changed = Restore(doc);
                changed |= FrameFollow.Update(doc); // 取回的框可能是物件移動前的位置
                if (changed) doc.Editor.Regen();
            }
            catch (System.Exception ex) { _lastError = ex.Message; } // 不影響使用者的指令
        }

        private static bool Restore(Document doc)
        {
            History h = Histories[doc];
            if (h.Marker.IsNull) return false;
            int n;
            try { n = Read(h.Marker); }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
            {
                _lastError = ex.Message;
                return false;
            }
            if (n == h.Current || n < 0 || n >= h.States.Count) return false;
            h.Current = n;
            ClipRegistry.Set(doc, h.States[n].Frames);
            FrameGroup.Set(doc, h.States[n].Groups);
            return true;
        }

        public static string Report(Document doc) => Histories.TryGetValue(doc, out History h)
            ? $"undo: state={h.Current}/{h.States.Count - 1} marker={(h.Marker.IsNull ? "none" : TryRead(h.Marker))} error={_lastError}"
            : "undo: no steps";

        private static string TryRead(ObjectId marker)
        {
            try { return Read(marker).ToString(); }
            catch (System.Exception ex) { return ex.Message; }
        }

        public static void ClearAll()
        {
            foreach (Document doc in Histories.Keys.ToArray()) Forget(doc);
        }

        private static void Forget(Document doc)
        {
            if (!Histories.Remove(doc)) return;
            doc.CommandEnded -= OnCommandEnded;
            doc.CommandCancelled -= OnCommandEnded;
            if (Histories.Count == 0) CadApp.DocumentManager.DocumentToBeDestroyed -= OnDocumentToBeDestroyed;
        }

        private static void OnDocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e) => Forget(e.Document);
    }
}
