using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using DrawingClip.Geometry;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: ExtensionApplication(typeof(DrawingClip.Plugin))]
[assembly: CommandClass(typeof(DrawingClip.Commands))]
[assembly: CommandClass(typeof(DrawingClip.SelfTest))]

namespace DrawingClip
{
    public sealed class Plugin : IExtensionApplication
    {
        public void Initialize()
        {
            // 按鈕失敗 (例如無介面的 Core Console) 不可影響指令載入
            try { RibbonUi.Start(); }
            catch (System.Exception) { }
        }

        public void Terminate()
        {
            ClipRegistry.ClearAll();
            try { RibbonUi.Stop(); }
            catch (System.Exception) { }
        }
    }

    public static class Commands
    {
        // NoUndoMarker：裁剪狀態不是圖面變更，U 不應停在這裡
        private const CommandFlags Flags = CommandFlags.Modal | CommandFlags.NoUndoMarker;

        /// <summary>新增一個剖面框。</summary>
        [CommandMethod("DRAWINGCLIP", Flags)]
        public static void Clip()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || !CheckSpace(doc)) return;
            Editor ed = doc.Editor;
            IReadOnlyList<ClipFrame> frames = ClipRegistry.Frames(doc);
            ClipFrame last = frames.LastOrDefault();

            PromptSelectionResult selection = ed.GetSelection(new PromptSelectionOptions
            {
                MessageForAdding = last == null ? "\n選取要裁剪顯示的平面圖物件" : "\n選取要裁剪顯示的平面圖物件 (直接按 Enter 沿用上一個剖面框的物件)",
            });
            ObjectId[] ids = new ObjectId[0];
            if (selection.Status == PromptStatus.OK) ids = selection.Value.GetObjectIds();
            else if (selection.Status == PromptStatus.Error && last != null) ids = last.Ids.Where(id => !id.IsErased).ToArray(); // Enter
            if (ids.Length == 0)
            {
                ed.WriteMessage("\n已取消，顯示狀態未變更。");
                return;
            }

            // 選到的物件若已被其他剖面框裁剪，先完整顯示，才看得到要框哪裡
            ClipSession session = ClipRegistry.Get(doc);
            bool suspended = session != null && ids.Any(session.Regions.ContainsKey);
            if (suspended)
            {
                ClipRegistry.Set(doc, frames, new HashSet<ObjectId>(ids));
                Regen(doc);
            }
            ClipFrame added = null;
            double seconds = 0;
            try
            {
                ClipBand band = PromptCut(doc, ids);
                if (band != null) added = new ClipFrame(band, ids);
            }
            finally
            {
                if (added != null || suspended)
                {
                    ClipRegistry.Set(doc, added == null ? frames : frames.Concat(new[] { added }).ToArray());
                    seconds = Regen(doc);
                }
            }
            ed.WriteMessage(added == null
                ? "\n已取消，顯示狀態未變更。"
                : $"\n已新增剖面框，裁剪 {ids.Length} 個物件，範圍 {added.Band.Length:0.###} × {added.Band.Width:0.###} (更新畫面 {seconds:0.0} 秒)。點框的邊線可調整或刪除。");
        }

        /// <summary>調整或刪除一個剖面框。由按鈕執行，或直接點圖面上的框線 (<see cref="FrameClick"/>)。</summary>
        [CommandMethod("DRAWINGCLIPEDIT", Flags)]
        public static void Edit()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            ClipFrame clicked = FrameClick.TakeClicked();
            if (doc == null || !CheckSpace(doc)) return;
            Editor ed = doc.Editor;
            IReadOnlyList<ClipFrame> frames = ClipRegistry.Frames(doc);
            ClipFrame frame = frames.Contains(clicked) ? clicked : PickFrame(ed, frames, "調整");
            if (frame == null) return;

            // 真正開始拖動時才顯示完整圖形；只是點一下看看或刪除時，不必多重生一次
            bool suspended = false, delete = false, move = false;
            ClipBand band = null;
            double seconds = 0;
            ClipRegistry.Set(doc, frames, null, frame);
            try
            {
                band = Adjust(ed, frame.Band, () =>
                {
                    if (suspended) return;
                    suspended = true;
                    ClipRegistry.Set(doc, frames, frame.Ids, frame);
                    Regen(doc);
                }, out int action);
                delete = action == RangeJig.DeleteHandle;
                move = action == RangeJig.MoveHandle;
            }
            finally
            {
                bool changed = delete || (band != null && band != frame.Band);
                if (delete) ClipRegistry.Set(doc, frames.Where(f => f != frame).ToArray());
                else ClipRegistry.Set(doc, frames.Select(f => f == frame && changed ? new ClipFrame(band, frame.Ids) : f).ToArray());
                if (changed || suspended) seconds = Regen(doc);
            }
            if (move)
            {
                // 範圍有變更時框已換成新的物件，依位置找回
                int index = frames.ToList().IndexOf(frame);
                FrameClick.Run(doc, ClipRegistry.Frames(doc)[index], "DRAWINGCLIPMOVE");
                return;
            }
            ed.WriteMessage(delete ? $"\n已刪除剖面框，還原其物件的顯示 (更新畫面 {seconds:0.0} 秒)。"
                : band == null ? "\n已取消，剖面框未變更。"
                : $"\n剖面框範圍 {band.Length:0.###} × {band.Width:0.###} (更新畫面 {seconds:0.0} 秒)。");
        }

        /// <summary>將剖面框沿點選的邊翻到另一側，物件不變。</summary>
        [CommandMethod("DRAWINGCLIPFLIP", Flags)]
        public static void Flip()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || !CheckSpace(doc)) return;
            Editor ed = doc.Editor;
            IReadOnlyList<ClipFrame> frames = ClipRegistry.Frames(doc);
            ClipFrame frame = PickFrame(ed, frames, "反轉");
            if (frame == null) return;
            PromptPointResult r = ed.GetPoint("\n往哪一側翻？點選該側的框邊: ");
            if (r.Status != PromptStatus.OK) return;

            int edge = frame.Band.NearestEdge(EntityGeometry.ToPt(r.Value.TransformBy(ed.CurrentUserCoordinateSystem)));
            ClipRegistry.Set(doc, frames.Select(f => f == frame ? new ClipFrame(f.Band.Flip(edge), f.Ids) : f).ToArray());
            double seconds = Regen(doc);
            ed.WriteMessage($"\n剖面框已翻到另一側 (更新畫面 {seconds:0.0} 秒)。再點一次相對的邊可翻回。");
        }

        /// <summary>將漏選的物件加入剖面框；已在裁剪中的物件則說明狀態，方便找出沒被裁掉的原因。</summary>
        [CommandMethod("DRAWINGCLIPADD", Flags)]
        public static void Add()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            IReadOnlyList<ClipFrame> frames = ClipRegistry.Frames(doc);
            ClipFrame frame = PickFrame(ed, frames, "加入物件");
            if (frame == null) return;

            PromptSelectionResult selection = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n選取沒有被裁掉的物件" });
            if (selection.Status != PromptStatus.OK) return;

            ObjectId[] ids = selection.Value.GetObjectIds();
            ObjectId[] added = ids.Where(id => !frame.Ids.Contains(id)).ToArray();
            ClipSession session = ClipRegistry.Get(doc);
            foreach (ObjectId id in ids.Where(frame.Ids.Contains).Take(5)) ed.WriteMessage("\n[已在裁剪中] " + Describe(id, session, frame.Band));
            if (added.Length == 0) return;

            ClipRegistry.Set(doc, frames.Select(f => f == frame ? new ClipFrame(f.Band, f.Ids.Concat(added)) : f).ToArray());
            double seconds = Regen(doc);
            ed.WriteMessage($"\n已加入 {added.Length} 個先前沒有選到的物件 (更新畫面 {seconds:0.0} 秒)。");
        }

        /// <summary>還原選定的一個剖面框。</summary>
        [CommandMethod("DRAWINGCLIPREMOVE", Flags)]
        public static void Remove()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            IReadOnlyList<ClipFrame> frames = ClipRegistry.Frames(doc);
            ClipFrame frame = PickFrame(doc.Editor, frames, "還原");
            if (frame == null) return;
            ClipRegistry.Set(doc, frames.Where(f => f != frame).ToArray());
            double seconds = Regen(doc);
            doc.Editor.WriteMessage($"\n已還原此剖面框，尚有 {frames.Count - 1} 個 (更新畫面 {seconds:0.0} 秒)。");
        }

        /// <summary>切換：暫時完整顯示所有物件，或恢復裁剪。期間移動物件，框會跟著移動。</summary>
        [CommandMethod("DRAWINGCLIPTOGGLE", Flags)]
        public static void Toggle()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            ClipSession session = ClipRegistry.Get(doc);
            if (session == null)
            {
                doc.Editor.WriteMessage("\n此圖檔目前沒有剖面框，請先新增。");
                return;
            }
            bool pause = !session.Paused;
            FrameFollow.Update(doc);
            ClipRegistry.Set(doc, ClipRegistry.Frames(doc), paused: pause);
            double seconds = Regen(doc);
            doc.Editor.WriteMessage(pause
                ? $"\n已暫時顯示完整圖形，剖面框仍保留 (更新畫面 {seconds:0.0} 秒)。再按一次「暫時顯示」恢復裁剪。"
                : $"\n已恢復裁剪 (更新畫面 {seconds:0.0} 秒)。");
        }

        /// <summary>選取剖面框的所有物件 (包括隱藏的部分) 並啟動 AutoCAD 的 MOVE；框會跟著移動。</summary>
        [CommandMethod("DRAWINGCLIPMOVE", Flags | CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public static void Move()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            ClipFrame clicked = FrameClick.TakeClicked();
            if (doc == null) return;
            IReadOnlyList<ClipFrame> frames = ClipRegistry.Frames(doc);
            ClipFrame frame = frames.Contains(clicked) ? clicked : PickFrame(doc.Editor, frames, "移動");
            if (frame == null) return;
            doc.Editor.SetImpliedSelection(frame.Ids.Where(id => !id.IsErased).ToArray());
            doc.SendStringToExecute("_.MOVE ", true, false, false);
        }

        /// <summary>還原全部剖面框。</summary>
        [CommandMethod("DRAWINGCLIPOFF", Flags)]
        public static void Off()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            if (ClipRegistry.Get(doc) == null)
            {
                doc.Editor.WriteMessage("\n此圖檔目前沒有剖面框。");
                return;
            }
            ClipRegistry.Clear(doc);
            double seconds = Regen(doc);
            doc.Editor.WriteMessage($"\n已全部還原 (更新畫面 {seconds:0.0} 秒)。");
        }

        private static bool CheckSpace(Document doc)
        {
            string problem = null;
            if (doc.Database.CurrentSpaceId != SymbolUtilityServices.GetBlockModelSpaceId(doc.Database))
                problem = "剖面框只能在模型空間使用。";
            else if (!doc.Editor.CurrentUserCoordinateSystem.CoordinateSystem3d.Zaxis.IsParallelTo(Vector3d.ZAxis))
                problem = "目前 UCS 必須平行世界 XY 平面 (可繞 Z 軸旋轉)。";
            if (problem != null) doc.Editor.WriteMessage("\n" + problem);
            return problem == null;
        }

        /// <summary>只有一個時直接使用；有多個時讓使用者點選，取框線最近的。</summary>
        private static ClipFrame PickFrame(Editor ed, IReadOnlyList<ClipFrame> frames, string purpose)
        {
            if (frames.Count == 0) ed.WriteMessage("\n此圖檔目前沒有剖面框，請先新增。");
            if (ClipRegistry.Get(ed.Document)?.Paused == true) // 暫時顯示中看不到框，先恢復裁剪
            {
                ClipRegistry.Set(ed.Document, frames);
                Regen(ed.Document);
            }
            if (frames.Count <= 1) return frames.FirstOrDefault();
            PromptPointResult r = ed.GetPoint($"\n點選要{purpose}的剖面框: ");
            if (r.Status != PromptStatus.OK) return null;
            Pt p = EntityGeometry.ToPt(r.Value.TransformBy(ed.CurrentUserCoordinateSystem));
            return frames.OrderBy(f => f.Band.DistanceToEdge(p)).First();
        }

        private static string Describe(ObjectId id, ClipSession session, ClipBand band)
        {
            try
            {
                using (var tr = new OpenCloseTransaction())
                {
                    var entity = (Entity)tr.GetObject(id, OpenMode.ForRead);
                    string text = $"{id.ObjectClass.DxfName} ({id.ObjectClass.Name})，圖層 {entity.Layer}";
                    if (entity is BlockReference br)
                    {
                        var block = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                        var content = block.Cast<ObjectId>().GroupBy(x => x.ObjectClass.DxfName).Select(g => $"{g.Key}×{g.Count()}");
                        text += $"，圖塊「{br.Name}」{(block.IsFromExternalReference ? " 外部參考" : "")}{(br.IsDynamicBlock ? " 動態" : "")}"
                            + $"，比例 {br.ScaleFactors}，內容 {string.Join(" ", content.Take(12))}"
                            + (br.ExtensionDictionary.IsNull ? "" : "，有延伸字典");
                    }
                    Extents3d box = entity.GeometricExtents;
                    text += $"，外框 ({box.MinPoint.X:0.#},{box.MinPoint.Y:0.#})-({box.MaxPoint.X:0.#},{box.MaxPoint.Y:0.#})，判斷 {session.Classify(entity, band)}";
                    return text + "，繪製：" + (session.DrawLog.TryGetValue(id, out string log) ? log : "依線段計算");
                }
            }
            catch (System.Exception ex) { return id.ObjectClass.DxfName + "，讀取失敗：" + ex.Message; }
        }

        /// <summary>以選取物件的外框為起點，定一條水平或垂直切線，再點選要保留的一側。取消時傳回 null。</summary>
        private static ClipBand PromptCut(Document doc, IEnumerable<ObjectId> ids)
        {
            Editor ed = doc.Editor;
            Matrix3d ucs = ed.CurrentUserCoordinateSystem;
            Vector3d axis = ucs.CoordinateSystem3d.Xaxis; // 切線沿目前 UCS 的水平、垂直方向
            ClipBand box = ClipBand.Around(ExtentsOf(ids), axis.X, axis.Y);
            if (box == null)
            {
                ed.WriteMessage("\n無法取得選取物件的範圍。");
                return null;
            }
            using (new RangeFrame(box))
                while (true)
                {
                    PromptPointResult first = ed.GetPoint("\n點選切線要通過的位置 (橙色框為選取物件的範圍): ");
                    if (first.Status != PromptStatus.OK) return null;
                    Pt p = EntityGeometry.ToPt(first.Value.TransformBy(ucs));
                    var line = new CutJig(ed, box, p);
                    if (line.Run() != PromptStatus.OK) return null;
                    if (box.CutLine(p, line.AlongLength) == null)
                    {
                        ed.WriteMessage("\n這條切線沒有通過橙色框內部，請重新指定。");
                        continue;
                    }
                    var side = new CutJig(ed, box, p, line.AlongLength);
                    return side.Run() == PromptStatus.OK ? box.Cut(p, line.AlongLength, side.Cursor) : null;
                }
        }

        private static List<Pt> ExtentsOf(IEnumerable<ObjectId> ids)
        {
            var points = new List<Pt>();
            using (var tr = new OpenCloseTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Entity entity) || entity is Xline || entity is Ray) continue;
                    try
                    {
                        Extents3d e = entity.GeometricExtents;
                        if (entity is BlockReference br) ClipSession.AddAttributes(br, ref e);
                        foreach (double x in new[] { e.MinPoint.X, e.MaxPoint.X })
                            foreach (double y in new[] { e.MinPoint.Y, e.MaxPoint.Y }) points.Add(new Pt(x, y));
                    }
                    catch (System.Exception) { } // 空圖塊等沒有外框的物件
                }
                tr.Commit();
            }
            return points;
        }

        /// <summary>顯示可拖動的框，直到按 Enter 確認。按 Esc 或刪除時傳回 null。</summary>
        /// <param name="beforeDrag">每次開始拖動前呼叫。</param>
        /// <param name="action">點了叉叉或移動圖示時，為該控制點的編號。</param>
        private static ClipBand Adjust(Editor ed, ClipBand band, System.Action beforeDrag, out int action)
        {
            action = -1;
            while (true)
            {
                var pick = new RangeJig(ed, band);
                PromptStatus status = pick.Run();
                if (pick.Finished) return band;
                if (status != PromptStatus.OK || pick.Handle < 0) return null;

                // 先當作「按住拖動」；若放開時滑鼠幾乎沒動，就是點選，改為移動後再點一下放下
                if (pick.Handle == RangeJig.DeleteHandle || pick.Handle == RangeJig.MoveHandle)
                {
                    action = pick.Handle;
                    return action == RangeJig.DeleteHandle ? null : band;
                }
                if (pick.Handle >= RangeJig.FlipHandle)
                {
                    band = band.Flip(pick.Handle - RangeJig.FlipHandle);
                    continue;
                }
                GetCursorPos(out ScreenPoint down);
                beforeDrag();
                var drag = new RangeJig(ed, band, pick.Handle, pick.Cursor, releaseDrops: true);
                status = drag.Run();
                GetCursorPos(out ScreenPoint up);
                if (status == PromptStatus.OK && System.Math.Abs(up.X - down.X) <= 5 && System.Math.Abs(up.Y - down.Y) <= 5)
                {
                    drag = new RangeJig(ed, band, pick.Handle, pick.Cursor, releaseDrops: false);
                    status = drag.Run();
                }
                if (status == PromptStatus.OK) band = drag.Result; // 拖動中按 Esc 只放棄這次拖動
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct ScreenPoint { public int X, Y; }

        [DllImport("user32.dll")]
        internal static extern bool GetCursorPos(out ScreenPoint point);

        /// <summary>重生畫面。不把圖元開啟為寫入，因此不影響 DBMOD 與復原紀錄。</summary>
        /// <returns>花費秒數。</returns>
        internal static double Regen(Document doc)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            RegenViewports(doc);
            return watch.Elapsed.TotalSeconds;
        }

        private static void RegenViewports(Document doc)
        {
            try
            {
                if (ActiveViewportCount(doc.Database) > 1)
                {
                    doc.Editor.Command("_.REGENALL");
                    return;
                }
            }
            catch (System.Exception) { } // 改用單一視埠重生
            doc.Editor.Regen();
        }

        private static int ActiveViewportCount(Database db)
        {
            int count = 0;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in (ViewportTable)tr.GetObject(db.ViewportTableId, OpenMode.ForRead))
                    if (((ViewportTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name.ToUpperInvariant() == "*ACTIVE") count++;
                tr.Commit();
            }
            return count;
        }
    }
}
