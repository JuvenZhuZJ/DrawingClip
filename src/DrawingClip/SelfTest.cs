using System;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using DrawingClip.Geometry;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using static DrawingClip.Lang;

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
                ed.WriteMessage(Tr("\nDRAWINGCLIPTEST 會新增圖形，請在新的空白圖、模型空間及世界 UCS 中執行。", "\nDRAWINGCLIPTEST adds geometry. Run it in a new, empty drawing, in model space with the World UCS."));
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
                ed.WriteMessage(Tr($"\n[{(ok ? "通過" : "失敗")}] {name}", $"\n[{(ok ? "PASS" : "FAIL")}] {name}"));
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
                Check(when + Tr("：直線原端點可鎖", ": original line endpoint snaps"), Snaps("_end", 20, 50, 0, -0.3));
                Check(when + Tr("：帶外交點可鎖", ": outside intersection snaps"), Snaps("_int", 20, 30, 0.2, 0.2));
                Check(when + Tr("：緊鄰邊界外的交點可鎖", ": intersection just outside the edge snaps"), Snaps("_int", 20, 10.4, 0.2, -0.2));
                Check(when + Tr("：帶外線段可選取", ": outside line can be selected"), Picked(20, 40) == 1);
                Check(when + Tr("：帶外圖塊內容可選取", ": outside block content can be selected"), Picked(155, 40) == 1);
                Check(when + Tr("：帶外文字可選取", ": outside text can be selected"), Picked(62, 42) == 1);
                Check(when + Tr("：圖塊原端點可鎖", ": original block endpoint snaps"), Snaps("_end", 155, 50, 0, -0.3));
                Check(when + Tr("：切點位置不是端點", ": no endpoint at the cut position"), !Snaps("_end", 20, 10, 0, -0.3));
            }

            object dbmod = null;
            try
            {
                Refresh();
                CheckFull(Tr("裁剪前", "Before cropping"));

                dbmod = CadApp.GetSystemVariable("DBMOD");
                var first = new ClipFrame(new ClipBand(new Pt(0, 0), new Pt(160, 0), 20), plan);
                ClipRegistry.Set(doc, new[] { first });
                Refresh();

                Check(Tr("裁剪中：直線切點可鎖端點", "Cropped: line cut end snaps"), Snaps("_end", 20, 10, 0, -0.3));
                double h = Math.Sqrt(25 * 25 - 10 * 10);
                Check(Tr("裁剪中：圓弧切點可鎖端點", "Cropped: arc cut end snaps"), Snaps("_end", 50 - h, -10, 0.05, 0.12));
                Check(Tr("裁剪中：鏡射圓弧切點可鎖端點", "Cropped: mirrored arc cut end snaps"), Snaps("_end", 125 - h, -10, 0.05, 0.12));
                Check(Tr("裁剪中：聚合線原頂點可鎖端點", "Cropped: polyline vertex snaps"), Snaps("_end", 85, 0, 0, -0.3));
                Check(Tr("裁剪中：聚合線切點可鎖端點", "Cropped: polyline cut end snaps"), Snaps("_end", 95, -10, 0, 0.3));
                Check(Tr("裁剪中：圓切點可鎖端點", "Cropped: circle cut end snaps"), Snaps("_end", 4, 10, 0, -0.2));
                Check(Tr("裁剪中：帶內交點 (直線×未選取線) 可鎖", "Cropped: inside intersection (line x unselected line) snaps"), Snaps("_int", 20, 3, 0.2, 0.2));
                double ax = 50 - Math.Sqrt(25 * 25 - 23 * 23);
                Check(Tr("裁剪中：帶內交點 (圓弧×未選取線) 可鎖", "Cropped: inside intersection (arc x unselected line) snaps"), Snaps("_int", ax, 3, 0.1, 0.1));
                double px = 90 - Math.Sqrt(25 - 9);
                Check(Tr("裁剪中：帶內交點 (聚合線弧段×未選取線) 可鎖", "Cropped: inside intersection (polyline arc x unselected line) snaps"), Snaps("_int", px, 3, 0.1, 0.1));
                Check(Tr("裁剪中：帶外原端點不可鎖", "Cropped: outside endpoint does not snap"), !Snaps("_end", 20, 50, 0, -0.3));
                Check(Tr("裁剪中：帶外交點不可鎖", "Cropped: outside intersection does not snap"), !Snaps("_int", 20, 30, 0.2, 0.2));
                Check(Tr("裁剪中：緊鄰邊界外的交點不可鎖", "Cropped: intersection just outside the edge does not snap"), !Snaps("_int", 20, 10.4, 0.2, -0.2));
                Check(Tr("裁剪中：帶外線段未顯示 (無法選取)", "Cropped: outside line is hidden (cannot be selected)"), Picked(20, 40) == 0);
                Check(Tr("裁剪中：帶外弧段未顯示 (無法選取)", "Cropped: outside arc is hidden (cannot be selected)"), Picked(25, -18) == 0);
                Check(Tr("裁剪中：帶內線段仍可選取", "Cropped: inside line can be selected"), Picked(20, -5) == 1);
                Check(Tr("裁剪中：帶外圖塊內容未顯示 (無法選取)", "Cropped: outside block content is hidden (cannot be selected)"), Picked(155, 40) == 0);
                Check(Tr("裁剪中：帶內圖塊內容仍可選取", "Cropped: inside block content can be selected"), Picked(155, -5) == 1);
                Check(Tr("裁剪中：圖塊的裁切邊位置正確", "Cropped: block is cut at the right position"), Picked(155, 8.5) == 1 && Picked(155, 12) == 0 && Picked(155, -8.5) == 1 && Picked(155, -12) == 0);
                Check(Tr("裁剪中：帶外文字未顯示 (無法選取)", "Cropped: outside text is hidden (cannot be selected)"), Picked(62, 42) == 0);
                Check(Tr("裁剪中：圖塊切點可鎖端點", "Cropped: block cut end snaps"), Snaps("_end", 155, 10, 0, -0.3));
                Check(Tr("裁剪中：圖塊帶外端點不可鎖", "Cropped: outside block endpoint does not snap"), !Snaps("_end", 155, 50, 0, -0.3));
                Check(Tr("裁剪中：帶內交點 (圖塊×未選取線) 可鎖", "Cropped: inside intersection (block x unselected line) snaps"), Snaps("_int", 155, 3, 0.2, 0.2));
                Check(Tr("裁剪中：未選取的剖面線在帶外照常顯示", "Cropped: unselected section lines still show outside"), Picked(-5, 3) == 1);

                // 第二個剖面框 (y = 35 到 45) 使用相同物件，再單獨還原
                ClipRegistry.Set(doc, new[] { first, new ClipFrame(new ClipBand(new Pt(0, 40), new Pt(160, 40), 10), plan) });
                Refresh();
                Check(Tr("兩個剖面框：直線在兩個框內都顯示", "Two frames: line shows in both"), Picked(20, 40) == 1 && Picked(20, -5) == 1);
                Check(Tr("兩個剖面框：直線在框與框之間隱藏", "Two frames: line is hidden between them"), Picked(20, 20) == 0);
                Check(Tr("兩個剖面框：圖塊在兩個框內都顯示", "Two frames: block shows in both"), Picked(155, 40) == 1 && Picked(155, -5) == 1);
                Check(Tr("兩個剖面框：圖塊在框與框之間隱藏", "Two frames: block is hidden between them"), Picked(155, 20) == 0);
                Check(Tr("兩個剖面框：第二個框的切點可鎖端點", "Two frames: cut end in the second frame snaps"), Snaps("_end", 20, 45, 0, -0.3));
                ClipRegistry.Set(doc, new[] { first });
                Refresh();
                Check(Tr("還原一個剖面框：只有該框的部分消失", "One frame removed: only its part disappears"), Picked(20, 40) == 0 && Picked(20, -5) == 1);

                // 在已裁剪的圖形上再裁剪：只套用新框，刪除後恢復第一個框
                ClipRegistry.Set(doc, new[] { first, new ClipFrame(new ClipBand(new Pt(0, 5), new Pt(160, 5), 10), plan, false, plan) });
                Refresh();
                Check(Tr("再次裁剪：只顯示新框內的部分", "Cropped again: only the new frame's part shows"), Picked(20, 7) == 1 && Picked(20, -5) == 0);
                ClipRegistry.Set(doc, new[] { first });
                Refresh();
                Check(Tr("再次裁剪：刪除新框後恢復第一個框", "Cropped again: deleting the new frame brings back the first"), Picked(20, -5) == 1 && Picked(20, 40) == 0);

                ClipRegistry.Set(doc, new[] { first.With(true) });
                Refresh();
                Check(Tr("暫時顯示：隱藏的部分重新出現", "Show All: hidden parts reappear"), Picked(20, 40) == 1);
                ClipRegistry.Set(doc, new[] { first });
                Refresh();
                Check(Tr("恢復裁剪：再次隱藏", "Cropping resumed: hidden again"), Picked(20, 40) == 0);
            }
            finally
            {
                ClipRegistry.Clear(doc);
                Refresh();
            }
            CheckFull(Tr("還原後", "After removing"));
            Check(Tr("裁剪與還原未修改圖檔 (DBMOD 不變)", "Cropping and removing did not modify the drawing (DBMOD unchanged)"), Equals(dbmod, CadApp.GetSystemVariable("DBMOD")));
            CheckTypes(doc, Check, Picked, Refresh);
            ed.WriteMessage(failed == 0 ? Tr("\n全部通過。圖形已保留，可接著做手動驗收。", "\nAll checks passed. The geometry is kept for manual checks.") : Tr($"\n有 {failed} 項失敗。請保留此輸出，並附上 AutoCAD 版本。", $"\n{failed} checks failed. Please keep this output and note your AutoCAD version."));
        }

        /// <summary>逐一檢查各種圖元：每個都是 y = -50 到 50 的直立圖形，範圍外的部分不可再選取。</summary>
        private static void CheckTypes(Document doc, Action<string, bool> check, Func<double, double, int> picked, Action refresh)
        {
            Database db = doc.Database;
            var items = new System.Collections.Generic.List<Tuple<string, double, ObjectId>>();
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                double x = 200;
                Point3d P(double dx, double y) => new Point3d(x + dx, y, 0);
                void Try(string name, Func<Entity> create, Action<Entity> afterAppend = null)
                {
                    Entity e = null;
                    try
                    {
                        e = create();
                        e.SetDatabaseDefaults(db);
                        ObjectId id = space.AppendEntity(e);
                        tr.AddNewlyCreatedDBObject(e, true);
                        afterAppend?.Invoke(e);
                        items.Add(Tuple.Create(name, x, id));
                    }
                    catch (System.Exception ex) { doc.Editor.WriteMessage(Tr($"\n[略過] {name}：無法建立測試圖形 ({ex.Message})", $"\n[SKIP] {name}: could not create test geometry ({ex.Message})")); }
                    x += 12;
                }

                Try(Tr("橢圓", "ellipse"), () => new Ellipse(P(0, 0), Vector3d.ZAxis, new Vector3d(0, 52, 0), 0.01, 0, 2 * Math.PI));
                Try(Tr("雲形線", "spline"), () => new Spline(new Point3dCollection(new[] { P(0, -50), P(0.3, -20), P(-0.3, 20), P(0, 50) }), 3, 0));
                Try(Tr("舊式聚合線", "old-style polyline"), () => new Polyline2d(Poly2dType.SimplePoly, new Point3dCollection(new[] { P(0, -50), P(0, 50) }), 0, false, 0, 0, new DoubleCollection(new double[] { 0, 0 })));
                Try(Tr("3D 聚合線", "3D polyline"), () => new Polyline3d(Poly3dType.SimplePoly, new Point3dCollection(new[] { P(0, -50), P(0, 50) }), false));
                Try(Tr("單行文字", "single-line text"), () => new DBText { Position = P(1.5, -50), Height = 3, Rotation = Math.PI / 2, TextString = new string('M', 40) });
                Try(Tr("標註", "dimension"), () => new RotatedDimension(Math.PI / 2, P(-3, -50), P(-3, 50), P(0, 0), "", db.Dimstyle));
                Try(Tr("引線", "leader"), () =>
                {
                    var leader = new Leader();
                    leader.AppendVertex(P(0, -50));
                    leader.AppendVertex(P(0, 50));
                    return leader;
                });
                Try(Tr("複線", "multiline"), () =>
                {
                    var line = new Mline { Style = db.CmlstyleID, Normal = Vector3d.ZAxis };
                    line.AppendSegment(P(0, -50));
                    line.AppendSegment(P(0, 50));
                    return line;
                });
                Try(Tr("2D 實面", "2D solid"), () => new Solid(P(-0.5, -50), P(0.5, -50), P(-0.5, 50), P(0.5, 50)));
                Try(Tr("3D 面", "3D face"), () => new Face(P(-0.5, -50), P(0.5, -50), P(0.5, 50), P(-0.5, 50), true, true, true, true));
                Try(Tr("填充線", "hatch"), () => new Hatch(), e =>
                {
                    var hatch = (Hatch)e;
                    hatch.SetHatchPattern(HatchPatternType.PreDefined, "SOLID");
                    hatch.AppendLoop(HatchLoopTypes.External,
                        new Point2dCollection(new[] { new Point2d(x - 0.5, -50), new Point2d(x + 0.5, -50), new Point2d(x + 0.5, 50), new Point2d(x - 0.5, 50), new Point2d(x - 0.5, -50) }),
                        new DoubleCollection(new double[5]));
                    hatch.EvaluateHatch(true);
                });
                Try(Tr("建構線", "construction line"), () => new Xline { BasePoint = P(0, 0), UnitDir = Vector3d.YAxis });
                Try(Tr("射線", "ray"), () => new Ray { BasePoint = P(0, -50), UnitDir = Vector3d.YAxis });

                // 巢狀、鏡射、不等比縮放的圖塊
                var blocks = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                ObjectId outer;
                if (blocks.Has("DRAWINGCLIP_TEST2")) outer = blocks["DRAWINGCLIP_TEST2"];
                else
                {
                    var block = new BlockTableRecord { Name = "DRAWINGCLIP_TEST2" };
                    outer = blocks.Add(block);
                    tr.AddNewlyCreatedDBObject(block, true);
                    var inner = new BlockReference(Point3d.Origin, blocks["DRAWINGCLIP_TEST"]) { Rotation = Math.PI / 2 };
                    inner.SetDatabaseDefaults(db);
                    block.AppendEntity(inner);
                    tr.AddNewlyCreatedDBObject(inner, true);
                }
                Try(Tr("巢狀圖塊", "nested block"), () => new BlockReference(P(0, 0), outer) { ScaleFactors = new Scale3d(2) });
                Try(Tr("鏡射圖塊", "mirrored block"), () => new BlockReference(P(0, 0), outer) { ScaleFactors = new Scale3d(-2, 2, 2) });
                Try(Tr("不等比縮放圖塊", "non-uniformly scaled block"), () => new BlockReference(P(0, 0), outer) { ScaleFactors = new Scale3d(0.5, 2, 1) });
                tr.Commit();
            }

            using (ViewTableRecord view = doc.Editor.GetCurrentView())
            {
                double ratio = view.Width / view.Height;
                view.CenterPoint = new Point2d(295, 0);
                view.Height = Math.Max(120, 220 / ratio);
                view.Width = view.Height * ratio;
                doc.Editor.SetCurrentView(view);
            }
            refresh();
            bool[] full = items.Select(i => picked(i.Item2, 40) > 0 && picked(i.Item2, -40) > 0).ToArray();
            try
            {
                ClipRegistry.Set(doc, new[] { new ClipFrame(new ClipBand(new Pt(190, 0), new Pt(400, 0), 20), items.Select(i => i.Item3)) });
                refresh();
                for (int i = 0; i < items.Count; i++)
                {
                    double x = items[i].Item2;
                    if (!full[i]) doc.Editor.WriteMessage(Tr($"\n[略過] {items[i].Item1}：裁剪前就無法選取，不能判斷", $"\n[SKIP] {items[i].Item1}: could not be selected before cropping"));
                    else check(Tr("各類圖元裁剪：", "Object type cropped: ") + items[i].Item1,
                        picked(x, 40) == 0 && picked(x, -40) == 0 && picked(x, 12) == 0 && (picked(x, 5) > 0 || picked(x, -5) > 0));
                }
            }
            finally
            {
                ClipRegistry.Clear(doc);
                refresh();
            }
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
