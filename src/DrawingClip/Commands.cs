using System.Collections.Generic;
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
                    Regen(doc);
                }
            }
            ed.WriteMessage(next != null
                ? $"\n已裁剪顯示 {next.Ids.Count} 個物件。執行 DRAWINGCLIPOFF 還原完整顯示。"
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
            Regen(doc);
            doc.Editor.WriteMessage("\n已還原完整顯示。");
        }

        private static ClipSession Prompt(Document doc, ClipSession previous)
        {
            Editor ed = doc.Editor;
            PromptSelectionResult selection = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n選取要裁剪顯示的平面圖物件" });
            if (selection.Status != PromptStatus.OK) return null;

            List<ObjectId> ids = Supported(doc, selection.Value.GetObjectIds(), out string skipped);
            if (skipped != null) ed.WriteMessage($"\n下列物件不支援裁剪，將照常完整顯示：{skipped}");
            if (ids.Count == 0)
            {
                ed.WriteMessage("\n選取範圍內沒有可裁剪的物件 (支援直線、圓弧、圓、輕量聚合線)。");
                return null;
            }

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
            return width.Status == PromptStatus.OK ? new ClipSession(new ClipBand(a, b, width.Value), ids) : null;
        }

        private static List<ObjectId> Supported(Document doc, ObjectId[] selected, out string skipped)
        {
            var ids = new List<ObjectId>();
            var other = new SortedDictionary<string, int>();
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in selected)
                {
                    if (tr.GetObject(id, OpenMode.ForRead) is Entity e && EntityGeometry.TryRead(e, out _))
                    {
                        ids.Add(id);
                        continue;
                    }
                    string name = id.ObjectClass.DxfName;
                    if (name == "ARC" || name == "CIRCLE" || name == "LWPOLYLINE") name += " (不平行世界 XY 平面)";
                    other.TryGetValue(name, out int n);
                    other[name] = n + 1;
                }
                tr.Commit();
            }
            skipped = other.Count == 0 ? null : string.Join("、", other.Select(p => $"{p.Key} × {p.Value}"));
            return ids;
        }

        /// <summary>重生畫面。不把圖元開啟為寫入，因此不影響 DBMOD 與復原紀錄。</summary>
        internal static void Regen(Document doc)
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
