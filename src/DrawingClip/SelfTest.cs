using System;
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
    /// <summary>
    /// DRAWINGCLIPTEST：在空白圖建立驗收圖形，並用 AutoCAD 真正的鎖點與選取引擎驗證裁剪結果。
    /// 圖形會保留，供接著做手動驗收。
    /// </summary>
    public static class SelfTest
    {
        [CommandMethod("DRAWINGCLIPTEST", CommandFlags.Modal)]
        public static void Run()
        {
            Document doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;
            if (db.CurrentSpaceId != SymbolUtilityServices.GetBlockModelSpaceId(db)
                || !ed.CurrentUserCoordinateSystem.IsEqualTo(Matrix3d.Identity) || !IsModelSpaceEmpty(db))
            {
                ed.WriteMessage("\nDRAWINGCLIPTEST 會新增圖形，請在新的空白圖、模型空間及世界 UCS 中執行。");
                return;
            }

            ObjectId[] plan = CreateGeometry(db);
            using (ViewTableRecord view = ed.GetCurrentView())
            {
                double ratio = view.Width / view.Height;
                view.CenterPoint = new Point2d(80, 0);
                view.Height = Math.Max(120, 190 / ratio);
                view.Width = view.Height * ratio;
                ed.SetCurrentView(view);
            }

            ed.WriteMessage($"\nDrawingClip {typeof(SelfTest).Assembly.GetName().Version}，AutoCAD {CadApp.GetSystemVariable("ACADVER")}");
            int failed = 0;
            void Check(string name, bool ok)
            {
                if (!ok) failed++;
                ed.WriteMessage($"\n[{(ok ? "通過" : "失敗")}] {name}");
            }
            bool Snaps(string mode, double x, double y, double dx, double dy)
            {
                try { return ed.Snap(mode, new Point3d(x + dx, y + dy, 0)).DistanceTo(new Point3d(x, y, 0)) < 1e-4; }
                catch (System.Exception) { return false; } // 找不到鎖點
            }
            int Picked(double x, double y)
            {
                PromptSelectionResult r = ed.SelectCrossingWindow(new Point3d(x - 1, y - 1, 0), new Point3d(x + 1, y + 1, 0));
                return r.Status == PromptStatus.OK ? r.Value.Count : 0;
            }
            void Refresh() { Commands.Regen(doc); CadApp.UpdateScreen(); }
            // 完整顯示時這些位置都必須抓得到，否則後面「抓不到」的檢查沒有意義
            void CheckFull(string when)
            {
                Check(when + "：直線原端點可鎖", Snaps("_end", 20, 50, 0, -0.3));
                Check(when + "：帶外交點可鎖", Snaps("_int", 20, 30, 0.2, 0.2));
                Check(when + "：緊鄰邊界外的交點可鎖", Snaps("_int", 20, 10.4, 0.2, -0.2));
                Check(when + "：帶外線段可選取", Picked(20, 40) == 1);
                Check(when + "：帶外圖塊內容可選取", Picked(155, 40) == 1);
                Check(when + "：帶外文字可選取", Picked(62, 42) == 1);
                Check(when + "：圖塊原端點可鎖", Snaps("_end", 155, 50, 0, -0.3));
                Check(when + "：切點位置不是端點", !Snaps("_end", 20, 10, 0, -0.3));
            }

            object dbmod = null;
            try
            {
                Refresh();
                CheckFull("裁剪前");

                dbmod = CadApp.GetSystemVariable("DBMOD");
                ClipRegistry.Set(doc, new ClipSession(new ClipBand(new Pt(0, 0), new Pt(160, 0), 20), plan));
                Refresh();

                Check("裁剪中：直線切點可鎖端點", Snaps("_end", 20, 10, 0, -0.3));
                double h = Math.Sqrt(25 * 25 - 10 * 10);
                Check("裁剪中：圓弧切點可鎖端點", Snaps("_end", 50 - h, -10, 0.05, 0.12));
                Check("裁剪中：鏡射圓弧切點可鎖端點", Snaps("_end", 125 - h, -10, 0.05, 0.12));
                Check("裁剪中：聚合線原頂點可鎖端點", Snaps("_end", 85, 0, 0, -0.3));
                Check("裁剪中：聚合線切點可鎖端點", Snaps("_end", 95, -10, 0, 0.3));
                Check("裁剪中：圓切點可鎖端點", Snaps("_end", 4, 10, 0, -0.2));
                Check("裁剪中：帶內交點 (直線×未選取線) 可鎖", Snaps("_int", 20, 3, 0.2, 0.2));
                double ax = 50 - Math.Sqrt(25 * 25 - 23 * 23);
                Check("裁剪中：帶內交點 (圓弧×未選取線) 可鎖", Snaps("_int", ax, 3, 0.1, 0.1));
                double px = 90 - Math.Sqrt(25 - 9);
                Check("裁剪中：帶內交點 (聚合線弧段×未選取線) 可鎖", Snaps("_int", px, 3, 0.1, 0.1));
                Check("裁剪中：帶外原端點不可鎖", !Snaps("_end", 20, 50, 0, -0.3));
                Check("裁剪中：帶外交點不可鎖", !Snaps("_int", 20, 30, 0.2, 0.2));
                Check("裁剪中：緊鄰邊界外的交點不可鎖", !Snaps("_int", 20, 10.4, 0.2, -0.2));
                Check("裁剪中：帶外線段未顯示 (無法選取)", Picked(20, 40) == 0);
                Check("裁剪中：帶外弧段未顯示 (無法選取)", Picked(25, -18) == 0);
                Check("裁剪中：帶內線段仍可選取", Picked(20, -5) == 1);
                Check("裁剪中：帶外圖塊內容未顯示 (無法選取)", Picked(155, 40) == 0);
                Check("裁剪中：帶內圖塊內容仍可選取", Picked(155, -5) == 1);
                Check("裁剪中：圖塊的裁切邊位置正確", Picked(155, 8.5) == 1 && Picked(155, 12) == 0 && Picked(155, -8.5) == 1 && Picked(155, -12) == 0);
                Check("裁剪中：帶外文字未顯示 (無法選取)", Picked(62, 42) == 0);
                Check("裁剪中：圖塊切點可鎖端點", Snaps("_end", 155, 10, 0, -0.3));
                Check("裁剪中：圖塊帶外端點不可鎖", !Snaps("_end", 155, 50, 0, -0.3));
                Check("裁剪中：帶內交點 (圖塊×未選取線) 可鎖", Snaps("_int", 155, 3, 0.2, 0.2));
                Check("裁剪中：未選取的剖面線在帶外照常顯示", Picked(-5, 3) == 1);
            }
            finally
            {
                ClipRegistry.Set(doc, null);
                Refresh();
            }
            CheckFull("還原後");
            Check("裁剪與還原未修改圖檔 (DBMOD 不變)", Equals(dbmod, CadApp.GetSystemVariable("DBMOD")));
            ed.WriteMessage(failed == 0 ? "\n全部通過。圖形已保留，可接著做手動驗收。" : $"\n有 {failed} 項失敗。請保留此輸出，並附上 AutoCAD 版本。");
        }

        private static bool IsModelSpaceEmpty(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
                return !((BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead)).Cast<ObjectId>().Any();
        }

        /// <returns>代表平面圖、要被裁剪的物件。</returns>
        private static ObjectId[] CreateGeometry(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                ObjectId Add(Entity e, short color)
                {
                    e.SetDatabaseDefaults(db);
                    e.ColorIndex = color;
                    ObjectId id = space.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                    return id;
                }
                Line Horizontal(double y) => new Line(new Point3d(-10, y, 0), new Point3d(170, y, 0));

                var pl = new Polyline();
                pl.AddVertexAt(0, new Point2d(85, -40), 0, 0, 0);
                pl.AddVertexAt(1, new Point2d(85, 0), -1, 0, 0);
                pl.AddVertexAt(2, new Point2d(95, 0), 0, 0, 0);
                pl.AddVertexAt(3, new Point2d(95, -40), 0, 0, 0);

                // 旋轉且放大 2 倍的圖塊，內含一條直線：世界座標為 x = 155、y = -50 到 50
                var blocks = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                ObjectId blockId;
                if (blocks.Has("DRAWINGCLIP_TEST")) blockId = blocks["DRAWINGCLIP_TEST"];
                else
                {
                    var block = new BlockTableRecord { Name = "DRAWINGCLIP_TEST" };
                    blockId = blocks.Add(block);
                    tr.AddNewlyCreatedDBObject(block, true);
                    var line = new Line(new Point3d(-25, 0, 0), new Point3d(25, 0, 0));
                    line.SetDatabaseDefaults(db);
                    block.AppendEntity(line);
                    tr.AddNewlyCreatedDBObject(line, true);
                }
                var insert = new BlockReference(new Point3d(155, 0, 0), blockId) { Rotation = Math.PI / 2, ScaleFactors = new Scale3d(2) };
                var text = new MText { Location = new Point3d(60, 45, 0), TextHeight = 6, Contents = "MMMM" };

                var plan = new[]
                {
                    Add(new Line(new Point3d(20, -50, 0), new Point3d(20, 50, 0)), 7),
                    Add(new Arc(new Point3d(50, -20, 0), 25, 0, Math.PI), 7),
                    Add(pl, 7),
                    Add(new Circle(new Point3d(10, 10, 0), Vector3d.ZAxis, 6), 7),
                    Add(new Arc(new Point3d(125, -20, 0), -Vector3d.ZAxis, 25, 0, Math.PI), 7),
                    Add(insert, 7),
                    Add(text, 7),
                };
                // 未選取的「剖面線」：紅色
                Add(Horizontal(3), 1);
                Add(Horizontal(30), 1);
                Add(Horizontal(10.4), 1);
                tr.Commit();
                return plan;
            }
        }
    }
}
