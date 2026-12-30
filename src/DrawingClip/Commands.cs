using System.Linq;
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
            ClipRegistry.Clear();
            try { RibbonUi.Stop(); }
            catch (System.Exception) { }
        }
    }

    public static class Commands
    {
        // NoUndoMarker：裁剪狀態不是圖面變更，U 不應停在這裡
        [CommandMethod("DRAWINGCLIP", CommandFlags.Modal | CommandFlags.NoUndoMarker)]
        public static void Clip()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            if (doc.Database.CurrentSpaceId != SymbolUtilityServices.GetBlockModelSpaceId(doc.Database))
            {
                ed.WriteMessage("\nDRAWINGCLIP 只能在模型空間使用。");
                return;
            }
            if (!ed.CurrentUserCoordinateSystem.CoordinateSystem3d.Zaxis.IsParallelTo(Vector3d.ZAxis))
            {
                ed.WriteMessage("\n目前 UCS 必須平行世界 XY 平面 (可繞 Z 軸旋轉)。");
                return;
            }

            // 重選時先顯示完整圖形；未完成 (Esc 或錯誤) 則還原先前狀態
            ClipSession previous = ClipRegistry.Get(doc), next = null;
            double seconds = 0;
            if (previous != null)
            {
                ClipRegistry.Set(doc, null);
                Regen(doc);
            }
            try
            {
                next = Prompt(doc, previous);
            }
            finally
            {
                if (previous != null || next != null)
                {
                    ClipRegistry.Set(doc, next ?? previous);
                    seconds = Regen(doc);
                }
            }
            ed.WriteMessage(next != null
                ? $"\n已裁剪顯示 {next.Ids.Count} 個物件，顯示範圍 {next.Band.Length:0.###} × {next.Band.Width:0.###} (更新畫面 {seconds:0.0} 秒)。執行 DRAWINGCLIPOFF 還原完整顯示。"
                : "\n已取消，顯示狀態未變更。");
        }

        [CommandMethod("DRAWINGCLIPOFF", CommandFlags.Modal | CommandFlags.NoUndoMarker)]
        public static void Off()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            if (ClipRegistry.Get(doc) == null)
            {
                doc.Editor.WriteMessage("\n此圖檔目前沒有裁剪顯示。");
                return;
            }
            ClipRegistry.Set(doc, null);
            double seconds = Regen(doc);
            doc.Editor.WriteMessage($"\n已還原完整顯示 (更新畫面 {seconds:0.0} 秒)。");
        }

        private static ClipSession Prompt(Document doc, ClipSession previous)
        {
            Editor ed = doc.Editor;
            PromptSelectionResult selection = ed.GetSelection(new PromptSelectionOptions
            {
                MessageForAdding = previous == null ? "\n選取要裁剪顯示的平面圖物件" : "\n選取要裁剪顯示的平面圖物件 (直接按 Enter 沿用上次的物件)",
            });
            ObjectId[] ids;
            if (selection.Status == PromptStatus.OK) ids = selection.Value.GetObjectIds();
            else if (selection.Status == PromptStatus.Error && previous != null) ids = previous.Ids.Where(id => !id.IsErased).ToArray(); // Enter
            else return null;
            if (ids.Length == 0) return null;

            ClipBand band = PromptRange(ed, previous);
            return band == null ? null : new ClipSession(band, ids);
        }

        /// <summary>預設以兩個角點框選範圍；選項 L 改用剖切線加總寬度。取消時傳回 null。</summary>
        private static ClipBand PromptRange(Editor ed, ClipSession previous)
        {
            var firstOptions = new PromptPointOptions("\n框選要顯示的範圍，指定第一個角點");
            firstOptions.Keywords.Add("Line", "L", "剖切線(L)");
            PromptPointResult first = ed.GetPoint(firstOptions);
            if (first.Status == PromptStatus.Keyword) return PromptSectionLine(ed, previous);
            if (first.Status != PromptStatus.OK) return null;

            Matrix3d ucs = ed.CurrentUserCoordinateSystem;
            while (true)
            {
                PromptPointResult corner = ed.GetCorner("\n指定對角點: ", first.Value);
                if (corner.Status != PromptStatus.OK) return null;

                // 矩形等同以水平中線為剖切線、高度為總寬度的窄帶 (沿目前 UCS 方向)
                Point3d p = first.Value, q = corner.Value;
                double width = System.Math.Abs(q.X - p.X), height = System.Math.Abs(q.Y - p.Y), middle = (p.Y + q.Y) / 2;
                if (width > 1e-6 && height > 1e-6)
                    return new ClipBand(
                        EntityGeometry.ToPt(new Point3d(p.X, middle, p.Z).TransformBy(ucs)),
                        EntityGeometry.ToPt(new Point3d(q.X, middle, p.Z).TransformBy(ucs)), height);
                ed.WriteMessage("\n範圍的長和寬都必須大於零，請重新指定。");
            }
        }

        private static ClipBand PromptSectionLine(Editor ed, ClipSession previous)
        {
            PromptPointResult first = ed.GetPoint("\n指定剖切線第一點: ");
            if (first.Status != PromptStatus.OK) return null;

            Matrix3d ucs = ed.CurrentUserCoordinateSystem;
            Pt a = EntityGeometry.ToPt(first.Value.TransformBy(ucs)), b;
            while (true)
            {
                PromptPointResult second = ed.GetPoint(new PromptPointOptions("\n指定剖切線第二點: ") { UseBasePoint = true, BasePoint = first.Value });
                if (second.Status != PromptStatus.OK) return null;
                b = EntityGeometry.ToPt(second.Value.TransformBy(ucs));
                if (a.DistanceXY(b) > 1e-6) break;
                ed.WriteMessage("\n兩端點不可重合，請重新指定。");
            }

            var widthOptions = new PromptDistanceOptions("\n輸入窄帶總寬度") { AllowNegative = false, AllowZero = false, AllowNone = false };
            if (previous != null)
            {
                widthOptions.DefaultValue = previous.Band.Width;
                widthOptions.UseDefaultValue = true;
            }
            PromptDoubleResult width = ed.GetDistance(widthOptions);
            return width.Status == PromptStatus.OK ? new ClipBand(a, b, width.Value) : null;
        }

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
