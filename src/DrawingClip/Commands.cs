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
using static DrawingClip.Lang;

[assembly: ExtensionApplication(typeof(DrawingClip.Plugin))]
[assembly: CommandClass(typeof(DrawingClip.Commands))]
[assembly: CommandClass(typeof(DrawingClip.SelfTest))]

namespace DrawingClip
{
    public sealed class Plugin : IExtensionApplication
    {
        public void Initialize()
        {
            try { Use(SystemObjects.DynamicLinker.ProductLcid); } // 依 AutoCAD 本身的語言，不是 Windows
            catch (System.Exception) { }
            // 按鈕失敗 (例如無介面的 Core Console) 不可影響指令載入
            try { RibbonUi.Start(); }
            catch (System.Exception) { }
        }

        public void Terminate()
        {
            ClipRegistry.ClearAll();
            FrameGroup.ClearAll();
            FrameHistory.ClearAll();
            try { RibbonUi.Stop(); }
            catch (System.Exception) { }
        }
    }

    public static class Commands
    {
        // 改變剖面框的指令各佔一個復原步驟 (見 FrameHistory)；其餘指令不應讓 U 停在這裡
        private const CommandFlags Flags = CommandFlags.Modal;
        private const CommandFlags NoUndo = CommandFlags.Modal | CommandFlags.NoUndoMarker;

        private static int _alreadyCropped;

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
                MessageForAdding = last == null ? Tr("\n選取要裁剪顯示的平面圖物件", "\nSelect the plan objects to crop") : Tr("\n選取要裁剪顯示的平面圖物件 (直接按 Enter 沿用上一個剖面框的物件)", "\nSelect the plan objects to crop (press Enter to reuse the last frame's objects)"),
            });
            ObjectId[] ids = new ObjectId[0];
            if (selection.Status == PromptStatus.OK) ids = selection.Value.GetObjectIds();
            else if (selection.Status == PromptStatus.Error && last != null) ids = last.Ids.Where(id => !id.IsErased).ToArray(); // Enter
            if (ids.Length == 0)
            {
                ed.WriteMessage(Tr("\n已取消，顯示狀態未變更。", "\nCanceled. The display was not changed."));
                return;
            }

            // 直接點選時，外框只算看得見的部分，完全隱藏的物件不算選到。
            // 按 Enter 沿用上一個框的物件時，是要在同一平面圖切另一處，因此先完整顯示
            ClipSession session = ClipRegistry.Get(doc);
            Dictionary<ObjectId, ClipRegion> regions = session?.Regions ?? new Dictionary<ObjectId, ClipRegion>();
            _alreadyCropped = ids.Count(regions.ContainsKey);
            bool reuse = selection.Status != PromptStatus.OK, suspended = reuse && _alreadyCropped > 0;
            if (suspended)
            {
                ClipRegistry.Set(doc, frames, new HashSet<ObjectId>(ids));
                Regen(doc);
            }
            if (reuse) regions = new Dictionary<ObjectId, ClipRegion>();
            ClipFrame added = null;
            bool grouped = false;
            double seconds = 0;
            try
            {
                ClipBand band = PromptCut(doc, ref ids, regions);
                if (band != null) added = new ClipFrame(band, ids, false, ids.Where(regions.ContainsKey));
            }
            finally
            {
                if (added != null || suspended)
                {
                    ClipRegistry.Set(doc, added == null ? frames : frames.Select(f => f.Paused && f.Ids.Overlaps(ids) ? f.With(false) : f).Concat(new[] { added }).ToArray()); // 否則新框裁不到這些物件
                    if (added != null)
                    {
                        grouped = FrameGroup.Create(doc, ids);
                        FrameHistory.Record(doc);
                    }
                    seconds = Regen(doc);
                }
            }
            ed.WriteMessage(added == null
                ? Tr("\n已取消，顯示狀態未變更。", "\nCanceled. The display was not changed.")
                : Tr($"\n已新增剖面框，裁剪 {ids.Length} 個物件，範圍 {added.Band.Length:0.###} × {added.Band.Width:0.###} (更新畫面 {seconds:0.0} 秒)。點框的邊線可調整或刪除。", $"\nSection frame added: {ids.Length} objects cropped to {added.Band.Length:0.###} x {added.Band.Width:0.###} (display updated in {seconds:0.0} s). Click the frame line to adjust or delete it."));
            if (grouped)
                ed.WriteMessage(FrameGroup.Enabled
                    ? Tr("\n這些物件已組成一組，點一個即選取全部。按 Ctrl+Shift+A 可切換群組選取，用 DRAWINGCLIPUNGROUP 解散。", "\nThe objects are now grouped: click one to select them all. Ctrl+Shift+A turns group selection on or off; DRAWINGCLIPUNGROUP ungroups them.")
                    : Tr("\n這些物件已組成一組，但目前關閉了群組選取。按 Ctrl+Shift+A 開啟。", "\nThe objects are now grouped, but group selection is off. Press Ctrl+Shift+A to turn it on."));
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
            ClipFrame frame = frames.Contains(clicked) ? clicked : PickFrame(ed, frames, Tr("調整", "adjust"));
            if (frame == null) return;

        next:
            // 真正開始拖動時才顯示完整圖形；只是點一下看看或刪除時，不必多重生一次
            bool suspended = false, delete = false, move = false, toggle = false;
            ClipBand band = null;
            double seconds = 0;
            ClipRegistry.Set(doc, frames, null, frame);
            try
            {
                band = Adjust(ed, frame.Band, frame.Paused, () =>
                {
                    if (suspended || frame.Paused) return;
                    suspended = true;
                    ClipRegistry.Set(doc, frames, frame.Ids, frame);
                    Regen(doc);
                }, out int action);
                delete = action == RangeJig.DeleteHandle;
                move = action == RangeJig.MoveHandle;
                toggle = action == RangeJig.EyeHandle;
            }
            finally
            {
                bool changed = delete || toggle || (band != null && band != frame.Band);
                if (delete) ClipRegistry.Set(doc, frames.Where(f => f != frame).ToArray());
                else ClipRegistry.Set(doc, frames.Select(f => f == frame && changed ? frame.With(band).With(frame.Paused != toggle) : f).ToArray());
                if (changed) FrameHistory.Record(doc);
                if (changed || suspended) seconds = Regen(doc);
            }
            if (toggle)
            {
                ed.WriteMessage(frame.Paused
                    ? Tr($"\n已恢復此剖面框的裁剪 (更新畫面 {seconds:0.0} 秒)。", $"\nThis section frame is cropping again (display updated in {seconds:0.0} s).")
                    : Tr($"\n已暫時完整顯示此剖面框的物件，再點一次眼睛恢復裁剪 (更新畫面 {seconds:0.0} 秒)。", $"\nThis frame's objects are shown in full for now. Click the eye again to crop them (display updated in {seconds:0.0} s)."));
                // 圖示留在畫面上，可以馬上再點一次
                int same = frames.ToList().IndexOf(frame);
                frames = ClipRegistry.Frames(doc);
                frame = frames[same];
                goto next;
            }
            if (move)
            {
                // 範圍有變更時框已換成新的物件，依位置找回
                int index = frames.ToList().IndexOf(frame);
                FrameClick.Run(doc, ClipRegistry.Frames(doc)[index], "DRAWINGCLIPMOVE");
                return;
            }
            ed.WriteMessage(delete ? Tr($"\n已刪除剖面框，還原其物件的顯示 (更新畫面 {seconds:0.0} 秒)。", $"\nSection frame deleted and its objects restored (display updated in {seconds:0.0} s).")
                : band == null ? Tr("\n已取消，剖面框未變更。", "\nCanceled. The section frame was not changed.")
                : Tr($"\n剖面框範圍 {band.Length:0.###} × {band.Width:0.###} (更新畫面 {seconds:0.0} 秒)。", $"\nSection frame range {band.Length:0.###} x {band.Width:0.###} (display updated in {seconds:0.0} s)."));
        }

        /// <summary>將剖面框沿點選的邊翻到另一側，物件不變。</summary>
        [CommandMethod("DRAWINGCLIPFLIP", Flags)]
        public static void Flip()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || !CheckSpace(doc)) return;
            Editor ed = doc.Editor;
            IReadOnlyList<ClipFrame> frames = ClipRegistry.Frames(doc);
            ClipFrame frame = PickFrame(ed, frames, Tr("反轉", "flip"));
            if (frame == null) return;
            PromptPointResult r = ed.GetPoint(Tr("\n往哪一側翻？點選該側的框邊: ", "\nFlip to which side? Click the frame edge on that side: "));
            if (r.Status != PromptStatus.OK) return;

            int edge = frame.Band.NearestEdge(EntityGeometry.ToPt(r.Value.TransformBy(ed.CurrentUserCoordinateSystem)));
            ClipRegistry.Set(doc, frames.Select(f => f == frame ? f.With(f.Band.Flip(edge)) : f).ToArray());
            FrameHistory.Record(doc);
            double seconds = Regen(doc);
            ed.WriteMessage(Tr($"\n剖面框已翻到另一側 (更新畫面 {seconds:0.0} 秒)。再點一次相對的邊可翻回。", $"\nSection frame flipped (display updated in {seconds:0.0} s). Flip across the opposite edge to go back."));
        }

        /// <summary>將漏選的物件加入剖面框；已在裁剪中的物件則說明狀態，方便找出沒被裁掉的原因。</summary>
        [CommandMethod("DRAWINGCLIPADD", Flags)]
        public static void Add()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            IReadOnlyList<ClipFrame> frames = ClipRegistry.Frames(doc);
            ClipFrame frame = PickFrame(ed, frames, Tr("加入物件", "add objects to"));
            if (frame == null) return;

            PromptSelectionResult selection = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = Tr("\n選取沒有被裁掉的物件", "\nSelect the objects that were not cropped") });
            if (selection.Status != PromptStatus.OK) return;

            ObjectId[] ids = selection.Value.GetObjectIds();
            ObjectId[] added = ids.Where(id => !frame.Ids.Contains(id)).ToArray();
            ClipSession session = ClipRegistry.Get(doc);
            foreach (ObjectId id in ids.Where(frame.Ids.Contains).Take(5)) ed.WriteMessage(Tr("\n[已在裁剪中] ", "\n[Already in frame] ") + Describe(id, session, frame.Band));
            if (added.Length == 0) return;

            ClipRegistry.Set(doc, frames.Select(f => f == frame ? f.WithAdded(added) : f).ToArray());
            FrameGroup.Extend(doc, frame.Ids, added);
            FrameHistory.Record(doc);
            double seconds = Regen(doc);
            ed.WriteMessage(Tr($"\n已加入 {added.Length} 個先前沒有選到的物件 (更新畫面 {seconds:0.0} 秒)。", $"\n{added.Length} objects added to the frame (display updated in {seconds:0.0} s)."));
        }

        /// <summary>解散剖面框物件的組 (見 <see cref="FrameGroup"/>)，不影響剖面框。</summary>
        [CommandMethod("DRAWINGCLIPUNGROUP", Flags)]
        public static void Ungroup()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            if (FrameGroup.Get(doc).Count == 0)
            {
                ed.WriteMessage(Tr("\n此圖檔目前沒有剖面框的群組。", "\nThis drawing has no section frame groups."));
                return;
            }
            PromptSelectionResult selection = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = Tr("\n選取要解散的組中任一物件", "\nSelect any object in the group to ungroup") });
            if (selection.Status != PromptStatus.OK) return;
            int count = FrameGroup.Dissolve(doc, selection.Value.GetObjectIds());
            if (count > 0) FrameHistory.Record(doc);
            ed.WriteMessage(Tr($"\n已解散 {count} 組。", $"\n{count} group(s) ungrouped."));
        }

        /// <summary>還原選定的一個剖面框。</summary>
        [CommandMethod("DRAWINGCLIPREMOVE", Flags)]
        public static void Remove()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            IReadOnlyList<ClipFrame> frames = ClipRegistry.Frames(doc);
            ClipFrame frame = PickFrame(doc.Editor, frames, Tr("還原", "remove"));
            if (frame == null) return;
            ClipRegistry.Set(doc, frames.Where(f => f != frame).ToArray());
            FrameHistory.Record(doc);
            double seconds = Regen(doc);
            doc.Editor.WriteMessage(Tr($"\n已還原此剖面框，尚有 {frames.Count - 1} 個 (更新畫面 {seconds:0.0} 秒)。", $"\nSection frame removed, {frames.Count - 1} remaining (display updated in {seconds:0.0} s)."));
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
                doc.Editor.WriteMessage(Tr("\n此圖檔目前沒有剖面框，請先新增。", "\nThis drawing has no section frame. Add one first."));
                return;
            }
            bool pause = session.Frames.Any(f => !f.Paused);
            FrameFollow.Update(doc);
            ClipRegistry.Set(doc, ClipRegistry.Frames(doc).Select(f => f.With(pause)).ToArray());
            FrameHistory.Record(doc);
            double seconds = Regen(doc);
            doc.Editor.WriteMessage(pause
                ? Tr($"\n已暫時顯示完整圖形，虛線為剖面框的位置 (更新畫面 {seconds:0.0} 秒)。再按一次「暫時顯示」恢復裁剪。", $"\nEverything is shown for now; dashed lines mark the section frames (display updated in {seconds:0.0} s). Click Show All again to resume cropping.")
                : Tr($"\n已恢復裁剪 (更新畫面 {seconds:0.0} 秒)。", $"\nCropping resumed (display updated in {seconds:0.0} s)."));
        }

        /// <summary>選取剖面框的所有物件 (包括隱藏的部分) 並啟動 AutoCAD 的 MOVE；框會跟著移動。</summary>
        [CommandMethod("DRAWINGCLIPMOVE", NoUndo | CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public static void Move()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            ClipFrame clicked = FrameClick.TakeClicked();
            if (doc == null) return;
            IReadOnlyList<ClipFrame> frames = ClipRegistry.Frames(doc);
            ClipFrame frame = frames.Contains(clicked) ? clicked : PickFrame(doc.Editor, frames, Tr("移動", "move"));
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
                doc.Editor.WriteMessage(Tr("\n此圖檔目前沒有剖面框。", "\nThis drawing has no section frame."));
                return;
            }
            ClipRegistry.Clear(doc);
            FrameHistory.Record(doc);
            double seconds = Regen(doc);
            doc.Editor.WriteMessage(Tr($"\n已全部還原 (更新畫面 {seconds:0.0} 秒)。", $"\nAll section frames removed (display updated in {seconds:0.0} s)."));
        }

        /// <summary>列出除錯資訊，供回報點選框線無效等問題。</summary>
        [CommandMethod("DRAWINGCLIPINFO", NoUndo)]
        public static void Info()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            ClipSession session = ClipRegistry.Get(doc);
            doc.Editor.WriteMessage($"\nDrawingClip {typeof(Commands).Assembly.GetName().Version}, AutoCAD {CadApp.Version}, frames={session?.Frames.Count ?? 0} paused={session?.Frames.Count(f => f.Paused)}"
                + $" viewports={ActiveViewportCount(doc.Database)}\n  {FrameClick.Report()}\n  {FrameHistory.Report(doc)}\n  last box: cropped={_alreadyCropped} {_lastBox}");
        }

        private static bool CheckSpace(Document doc)
        {
            string problem = null;
            if (doc.Database.CurrentSpaceId != SymbolUtilityServices.GetBlockModelSpaceId(doc.Database))
                problem = Tr("剖面框只能在模型空間使用。", "Section frames can only be used in model space.");
            else if (!doc.Editor.CurrentUserCoordinateSystem.CoordinateSystem3d.Zaxis.IsParallelTo(Vector3d.ZAxis))
                problem = Tr("目前 UCS 必須平行世界 XY 平面 (可繞 Z 軸旋轉)。", "The current UCS must be parallel to the World XY plane (rotation about Z is fine).");
            if (problem != null) doc.Editor.WriteMessage("\n" + problem);
            return problem == null;
        }

        /// <summary>只有一個時直接使用；有多個時讓使用者點選，取框線最近的。</summary>
        private static ClipFrame PickFrame(Editor ed, IReadOnlyList<ClipFrame> frames, string purpose)
        {
            if (frames.Count == 0) ed.WriteMessage(Tr("\n此圖檔目前沒有剖面框，請先新增。", "\nThis drawing has no section frame. Add one first."));
            if (frames.Count <= 1) return frames.FirstOrDefault();
            PromptPointResult r = ed.GetPoint(Tr($"\n點選要{purpose}的剖面框: ", $"\nClick the section frame to {purpose}: "));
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
                    string text = Tr($"{id.ObjectClass.DxfName} ({id.ObjectClass.Name})，圖層 {entity.Layer}", $"{id.ObjectClass.DxfName} ({id.ObjectClass.Name}), layer {entity.Layer}");
                    if (entity is BlockReference br)
                    {
                        var block = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                        var content = block.Cast<ObjectId>().GroupBy(x => x.ObjectClass.DxfName).Select(g => $"{g.Key}×{g.Count()}");
                        text += Tr("，圖塊 ", ", block ") + br.Name
                        + (block.IsFromExternalReference ? Tr(" 外部參考", " (xref)") : "") + (br.IsDynamicBlock ? Tr(" 動態", " (dynamic)") : "")
                        + Tr("，比例 ", ", scale ") + br.ScaleFactors + Tr("，內容 ", ", content ") + string.Join(" ", content.Take(12))
                        + (br.ExtensionDictionary.IsNull ? "" : Tr("，有延伸字典", ", has extension dictionary"));
                    }
                    Extents3d box = entity.GeometricExtents;
                    text += Tr($"，外框 ({box.MinPoint.X:0.#},{box.MinPoint.Y:0.#})-({box.MaxPoint.X:0.#},{box.MaxPoint.Y:0.#})，判斷 {session.Classify(entity, band)}", $", extents ({box.MinPoint.X:0.#},{box.MinPoint.Y:0.#})-({box.MaxPoint.X:0.#},{box.MaxPoint.Y:0.#}), result {session.Classify(entity, band)}");
                    return text + Tr("，繪製：", ", drawing: ") + (session.DrawLog.TryGetValue(id, out string log) ? log : Tr("依線段計算", "computed per segment"));
                }
            }
            catch (System.Exception ex) { return id.ObjectClass.DxfName + Tr("，讀取失敗：", ", read failed: ") + ex.Message; }
        }

        /// <summary>以選取物件的外框為起點，定一條水平或垂直切線，再點選要保留的一側。取消時傳回 null。</summary>
        private static ClipBand PromptCut(Document doc, ref ObjectId[] ids, Dictionary<ObjectId, ClipRegion> regions)
        {
            Editor ed = doc.Editor;
            Matrix3d ucs = ed.CurrentUserCoordinateSystem;
            Vector3d axis = ucs.CoordinateSystem3d.Xaxis; // 切線沿目前 UCS 的水平、垂直方向
            List<Pt> points = ExtentsOf(ref ids, regions);
            // 在已裁剪的圖形上再裁剪時幾乎不留邊距，以免露出先前隱藏的部分
            ClipBand box = ClipBand.Around(points, axis.X, axis.Y, ids.Any(regions.ContainsKey) ? 0.0005 : 0.02);
            if (box == null)
            {
                ed.WriteMessage(Tr("\n無法取得選取物件的範圍。", "\nCould not get the extents of the selected objects."));
                return null;
            }
            using (new RangeFrame(box))
                while (true)
                {
                    PromptPointResult first = ed.GetPoint(Tr("\n點選切線要通過的位置 (橙色框為選取物件的範圍): ", "\nClick where the cutting line should pass (the orange box surrounds the selected objects): "));
                    if (first.Status != PromptStatus.OK) return null;
                    Pt p = EntityGeometry.ToPt(first.Value.TransformBy(ucs));
                    var line = new CutJig(ed, box, p);
                    if (line.Run() != PromptStatus.OK) return null;
                    if (box.CutLine(p, line.AlongLength) == null)
                    {
                        ed.WriteMessage(Tr("\n這條切線沒有通過橙色框內部，請重新指定。", "\nThat line does not cross the inside of the orange box. Try again."));
                        continue;
                    }
                    var side = new CutJig(ed, box, p, line.AlongLength);
                    return side.Run() == PromptStatus.OK ? box.Cut(p, line.AlongLength, side.Cursor) : null;
                }
        }

        private static string _lastBox = "-"; // 供 DRAWINGCLIPINFO 找出外框過大的原因

        /// <param name="regions">目前正在裁剪物件的範圍。</param>
        /// <param name="ids">傳回時已去掉完全隱藏的物件。</param>
        private static List<Pt> ExtentsOf(ref ObjectId[] ids, Dictionary<ObjectId, ClipRegion> regions)
        {
            var points = new List<Pt>();
            var kept = new List<ObjectId>();
            var sizes = new List<KeyValuePair<double, string>>();
            using (var tr = new OpenCloseTransaction())
            {
                var visible = new VisibleExtents(tr);
                foreach (ObjectId id in ids)
                {
                    regions.TryGetValue(id, out ClipRegion region);
                    if (tr.GetObject(id, OpenMode.ForRead) is Entity entity && !(entity is Xline || entity is Ray)
                        && !(entity is DBText text && string.IsNullOrWhiteSpace(text.TextString)))
                    {
                        try
                        {
                            List<Pt> own = visible.PointsOf(entity, region);
                            if (own.Count == 0) continue; // 完全隱藏
                            points.AddRange(own);
                            double x0 = own.Min(p => p.X), x1 = own.Max(p => p.X), y0 = own.Min(p => p.Y), y1 = own.Max(p => p.Y);
                            sizes.Add(new KeyValuePair<double, string>(System.Math.Max(x1 - x0, y1 - y0), $"{id.ObjectClass.DxfName}{(entity is BlockReference b ? " " + b.Name : "")}, layer {entity.Layer}, ({x0:0},{y0:0})-({x1:0},{y1:0})"));
                        }
                        catch (System.Exception) { } // 空圖塊等沒有外框的物件
                    }
                    kept.Add(id);
                }
                tr.Commit();
            }
            _lastBox = $"objects={kept.Count}/{ids.Length}" + string.Concat(sizes.OrderByDescending(s => s.Key).Take(3).Select(s => "\n    " + s.Value));
            ids = kept.ToArray();
            return points;
        }

        /// <summary>顯示可拖動的框，直到按 Enter 確認。按 Esc 或刪除時傳回 null。</summary>
        /// <param name="beforeDrag">每次開始拖動前呼叫。</param>
        /// <param name="action">點了叉叉、眼睛或移動圖示時，為該控制點的編號。</param>
        private static ClipBand Adjust(Editor ed, ClipBand band, bool paused, System.Action beforeDrag, out int action)
        {
            action = -1;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                var pick = new RangeJig(ed, band, paused);
                PromptStatus status = pick.Run();
                if (pick.Finished) return band;
                if (status == PromptStatus.OK && watch.ElapsedMilliseconds < 500) continue; // 雙擊的第二下，不是選控制點
                if (status != PromptStatus.OK) return null;
                if (pick.Handle < 0) continue; // 沒點在控制點上

                // 先當作「按住拖動」；若放開時滑鼠幾乎沒動，就是點選，改為移動後再點一下放下
                if (pick.Handle == RangeJig.DeleteHandle || pick.Handle == RangeJig.MoveHandle || pick.Handle == RangeJig.EyeHandle)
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
