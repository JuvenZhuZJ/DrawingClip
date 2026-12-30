using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using DrawingClip.Geometry;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using static DrawingClip.Lang;

namespace DrawingClip
{
    // 覆寫由 AutoCAD 原生程式碼呼叫，例外不可外漏；失敗時一律退回原生行為 (完整顯示)。

    /// <summary>只畫窄帶內的部分。</summary>
    internal sealed class ClipDrawOverrule : DrawableOverrule
    {
        public ClipDrawOverrule() { SetCustomFilter(); }

        public override bool IsApplicable(RXObject subject) =>
            subject is Entity e && ClipRegistry.TryGet(e, out _, out _);

        public override bool WorldDraw(Drawable drawable, WorldDraw wd)
        {
            var fragments = new DBObjectCollection();
            try
            {
                var entity = (Entity)drawable;
                Redraw.Seen(entity.ObjectId, wd);
                if (!ClipRegistry.TryGet(entity, out ClipSession session, out ClipRegion region)) return base.WorldDraw(drawable, wd);
                if (entity is Line line)
                {
                    // 平面圖大多是直線：整條在範圍內或外時直接決定，不必計算切段
                    switch (region.Classify(EntityGeometry.ToPt(line.StartPoint), EntityGeometry.ToPt(line.EndPoint)))
                    {
                        case Overlap.Inside: return base.WorldDraw(drawable, wd);
                        case Overlap.Outside: return true;
                    }
                }
                else if (entity is Autodesk.AutoCAD.DatabaseServices.Polyline pl && pl.NumberOfVertices > 8)
                {
                    // 頂點多時先比對外框，不必逐點讀取；整個在範圍外就不畫，整個在範圍內就照原樣畫
                    List<ClipBand> crossing = Crossing(entity, session, region, out bool inside);
                    if (inside) return base.WorldDraw(drawable, wd);
                    if (crossing.Count == 0) return true;
                }
                if (!EntityGeometry.TryRead(entity, out ClipPath path)) return DrawWithBoundary(entity, session, region, wd);

                ClipResult clip = region.Clip(path);
                if (clip.FullyVisible) return base.WorldDraw(drawable, wd);

                // 先全部建立成功才開始畫，避免中途失敗時重複繪製
                foreach (var run in clip.Runs)
                    foreach (Entity f in EntityGeometry.CreateFragments(entity, run)) fragments.Add(f);
            }
            catch (System.Exception ex)
            {
                if (drawable is Entity failed && ClipRegistry.TryGet(failed, out ClipSession s, out _)) s.DrawLog[failed.ObjectId] = Tr("繪製錯誤：", "drawing error: ") + ex.Message;
                DisposeAll(fragments);
                return base.WorldDraw(drawable, wd);
            }

            try
            {
                // 直接呼叫 WorldDraw，沿用原圖元已設定的圖層、顏色、線型與線寬
                foreach (Entity f in fragments) f.WorldDraw(wd);
            }
            catch (System.Exception) { }
            finally { DisposeAll(fragments); }
            return true; // 已完成，不需要 ViewportDraw
        }

        /// <summary>圖塊、文字、標註等：交給 AutoCAD 以裁剪邊界切開，機制和 XCLIP 相同。</summary>
        private bool DrawWithBoundary(Entity entity, ClipSession session, ClipRegion region, WorldDraw wd)
        {
            List<ClipBand> crossing = Crossing(entity, session, region, out bool inside);
            if (inside)
            {
                session.DrawLog[entity.ObjectId] = Tr("整個在範圍內，完整顯示", "entirely inside, shown in full");
                return base.WorldDraw(entity, wd);
            }
            if (crossing.Count == 0) // 不畫，也不需要 ViewportDraw
            {
                session.DrawLog[entity.ObjectId] = Tr("整個在範圍外，已隱藏", "entirely outside, hidden");
                return true;
            }
            bool done = true;
            foreach (ClipBand band in crossing) // 每個剖面框各畫一次
                using (ClipBoundary boundary = CreateBoundary(band))
                {
                    boundary.TransformInverseBlockRefXForm = wd.Geometry.WorldToModelTransform;
                    bool pushed = wd.Geometry.PushClipBoundary(boundary);
                    session.DrawLog[entity.ObjectId] = pushed ? Tr("已套用裁剪邊界", "clip boundary applied") : Tr("AutoCAD 拒絕裁剪邊界", "AutoCAD rejected the clip boundary");
                    try { done &= base.WorldDraw(entity, wd); }
                    finally { if (pushed) wd.Geometry.PopClipBoundary(); }
                }
            return done;
        }

        public override void ViewportDraw(Drawable drawable, ViewportDraw vd)
        {
            bool inside = true;
            List<ClipBand> crossing = null;
            if (drawable is Entity entity && ClipRegistry.TryGet(entity, out ClipSession session, out ClipRegion region))
                crossing = Crossing(entity, session, region, out inside);
            if (inside)
            {
                base.ViewportDraw(drawable, vd);
                return;
            }
            foreach (ClipBand band in crossing)
                using (ClipBoundary boundary = CreateBoundary(band))
                {
                    boundary.TransformInverseBlockRefXForm = vd.Geometry.WorldToModelTransform;
                    bool pushed = vd.Geometry.PushClipBoundary(boundary);
                    try { base.ViewportDraw(drawable, vd); }
                    finally { if (pushed) vd.Geometry.PopClipBoundary(); }
                }
        }

        private static List<ClipBand> Crossing(Entity entity, ClipSession session, ClipRegion region, out bool inside)
        {
            inside = false;
            var crossing = new List<ClipBand>();
            foreach (ClipBand band in region.Bands)
                switch (session.Classify(entity, band))
                {
                    case Overlap.Inside: inside = true; return crossing;
                    case Overlap.Crossing: crossing.Add(band); break;
                }
            return crossing;
        }

        private static ClipBoundary CreateBoundary(ClipBand band)
        {
            var points = new Point2dCollection();
            foreach (Pt p in band.Corners()) points.Add(new Point2d(p.X, p.Y));
            var boundary = new ClipBoundary
            {
                // 模型空間圖元以世界座標繪製，因此裁剪空間就是世界座標；
                // TransformInverseBlockRefXForm 由呼叫端依當時的模型變換設定
                NormalVector = Vector3d.ZAxis,
                Point = Point3d.Origin,
                TransformToClipSpace = Matrix3d.Identity,
                ClippingFront = false,
                ClippingBack = false,
                DrawBoundary = false,
            };
            boundary.SetAptPoints(points);
            return boundary;
        }

        private static void DisposeAll(DBObjectCollection items)
        {
            foreach (DBObject o in items) o.Dispose();
            items.Clear();
        }
    }

    /// <summary>鎖點只由可見段產生 (交點由 <see cref="ClipIntersectOverrule"/> 處理)。</summary>
    internal sealed class ClipSnapOverrule : OsnapOverrule
    {
        public ClipSnapOverrule() { SetCustomFilter(); }

        public override bool IsApplicable(RXObject subject) =>
            subject is Entity e && ClipRegistry.TryGet(e, out _, out _);

        public override void GetObjectSnapPoints(Entity entity, ObjectSnapModes mode, IntPtr marker, Point3d pick, Point3d last,
            Matrix3d view, Point3dCollection points, IntegerCollection geometryIds)
        {
            if (!TryFind(entity, mode, pick, last, points))
                base.GetObjectSnapPoints(entity, mode, marker, pick, last, view, points, geometryIds);
        }

        public override void GetObjectSnapPoints(Entity entity, ObjectSnapModes mode, IntPtr marker, Point3d pick, Point3d last,
            Matrix3d view, Point3dCollection points, IntegerCollection geometryIds, Matrix3d insertion)
        {
            if (!TryFind(entity, mode, pick, last, points) && !TryFindInBlock(entity, insertion, mode, pick, last, points))
                base.GetObjectSnapPoints(entity, mode, marker, pick, last, view, points, geometryIds, insertion);
        }

        private static bool TryFind(Entity entity, ObjectSnapModes mode, Point3d pick, Point3d last, Point3dCollection points)
        {
            try
            {
                if (!ClipRegistry.TryGet(entity, out _, out ClipRegion region) || !EntityGeometry.TryRead(entity, out ClipPath path)) return false;
                return Find(region, path, entity.Database, mode, pick, last, points);
            }
            catch (System.Exception) { return false; }
        }

        /// <summary>圖塊內的線段：以世界座標副本計算可見段，讓切口也能鎖端點。</summary>
        private static bool TryFindInBlock(Entity entity, Matrix3d insertion, ObjectSnapModes mode, Point3d pick, Point3d last,
            Point3dCollection points)
        {
            try
            {
                ClipRegion region = ClipRegistry.FindBlockRegion(entity, insertion);
                if (region == null) return false;
                // 不等比縮放的圓弧無法轉成圓弧，會擲出例外並退回原生鎖點 (仍由 HiddenSnapFilter 過濾)
                using (Entity copy = entity.GetTransformedCopy(insertion))
                    return EntityGeometry.TryRead(copy, out ClipPath path) && Find(region, path, entity.Database, mode, pick, last, points);
            }
            catch (System.Exception) { return false; }
        }

        private static bool Find(ClipRegion region, ClipPath path, Database db, ObjectSnapModes mode, Point3d pick, Point3d last,
            Point3dCollection points)
        {
            ClipResult clip = region.Clip(path);
            if (clip.FullyVisible && mode != ObjectSnapModes.ModeCenter) return false;

            SnapKind kind;
            switch (mode)
            {
                case ObjectSnapModes.ModeEnd: kind = SnapKind.End; break;
                case ObjectSnapModes.ModeMid: kind = SnapKind.Mid; break;
                case ObjectSnapModes.ModeCenter: kind = SnapKind.Center; break;
                case ObjectSnapModes.ModeQuad: kind = SnapKind.Quad; break;
                case ObjectSnapModes.ModePerpendicular: kind = SnapKind.Perpendicular; break;
                case ObjectSnapModes.ModeTangent: kind = SnapKind.Tangent; break;
                case ObjectSnapModes.ModeNear: kind = SnapKind.Near; break;
                default: return true; // 這幾類圖元沒有其他鎖點
            }
            Vector3d x = db.Ucsxdir;
            foreach (Pt p in VisibleSnap.Find(region, clip, kind, EntityGeometry.ToPt(pick), EntityGeometry.ToPt(last), Math.Atan2(x.Y, x.X)))
                points.Add(EntityGeometry.ToPoint(p));
            return true;
        }
    }

    /// <summary>移除落在隱藏部分的交點。</summary>
    internal sealed class ClipIntersectOverrule : GeometryOverrule
    {
        // 這些指令會依交點修改或產生圖元，必須看到真實交點，否則可能改錯原圖
        private static readonly string[] EditCommands =
            { "TRIM", "EXTEND", "FILLET", "CHAMFER", "BREAK", "HATCH", "-HATCH", "HATCHEDIT", "BOUNDARY", "-BOUNDARY" };

        public ClipIntersectOverrule() { SetCustomFilter(); }

        public override bool IsApplicable(RXObject subject) => subject is Entity;

        public override void IntersectWith(Entity a, Entity b, Intersect type, Point3dCollection points, IntPtr markerA, IntPtr markerB)
        {
            if (!IsClipped(a) && !IsClipped(b))
            {
                base.IntersectWith(a, b, type, points, markerA, markerB);
                return;
            }
            using (var found = new Point3dCollection())
            {
                base.IntersectWith(a, b, type, found, Marker(a, markerA), Marker(b, markerB));
                AddVisible(a, b, found, points);
            }
        }

        public override void IntersectWith(Entity a, Entity b, Intersect type, Autodesk.AutoCAD.Geometry.Plane plane,
            Point3dCollection points, IntPtr markerA, IntPtr markerB)
        {
            if (!IsClipped(a) && !IsClipped(b))
            {
                base.IntersectWith(a, b, type, plane, points, markerA, markerB);
                return;
            }
            using (var found = new Point3dCollection())
            {
                base.IntersectWith(a, b, type, plane, found, Marker(a, markerA), Marker(b, markerB));
                AddVisible(a, b, found, points);
            }
        }

        private static bool IsClipped(Entity e) => ClipRegistry.TryGet(e, out _, out _);

        // 裁剪後的聚合線，圖形標記對應切段編號而非原段號，因此改用 0 (整個圖元)
        private static IntPtr Marker(Entity e, IntPtr marker) => IsClipped(e) ? IntPtr.Zero : marker;

        private static void AddVisible(Entity a, Entity b, Point3dCollection found, Point3dCollection points)
        {
            foreach (Point3d p in found)
                if (!(IsHidden(a, p) || IsHidden(b, p)) || IsEditing()) points.Add(p);
        }

        private static bool IsHidden(Entity e, Point3d p)
        {
            try
            {
                return ClipRegistry.TryGet(e, out _, out ClipRegion region) && EntityGeometry.TryRead(e, out ClipPath path)
                    && region.Hides(path, EntityGeometry.ToPt(p));
            }
            catch (System.Exception) { return false; }
        }

        private static bool IsEditing()
        {
            try
            {
                string names = (string)CadApp.GetSystemVariable("CMDNAMES");
                return names.ToUpperInvariant().Split('\'').Any(EditCommands.Contains);
            }
            catch (System.Exception) { return false; }
        }
    }

    /// <summary>
    /// 最後一道檢查：任何來自裁剪物件、但落在窄帶外的鎖點 (圖塊內容、文字插入點、交點等) 一律退回游標位置。
    /// </summary>
    internal static class HiddenSnapFilter
    {
        public static void OnPointFilter(object sender, PointFilterEventArgs e)
        {
            try
            {
                InputPointContext c = e.Context;
                if (!c.PointComputed || (c.History & PointHistoryBits.ObjectSnapped) == 0) return;
                ClipSession session = ClipRegistry.Get(c.Document);
                if (session == null) return;
                if (c.GetAlignmentPaths().Length > 0) return; // 延伸、平行追蹤是使用者刻意離開窄帶

                foreach (FullSubentityPath path in c.GetKeyPointEntities())
                {
                    ObjectId[] ids = path.GetObjectIds();
                    if (ids == null || !ids.Any(id => session.Regions.TryGetValue(id, out ClipRegion region)
                            && !region.Contains(EntityGeometry.ToPt(c.ObjectSnappedPoint)))) continue;
                    e.Result.NewPoint = c.RawPoint;
                    e.Result.DisplayObjectSnapGlyph = false;
                    return;
                }
            }
            catch (System.Exception) { }
        }
    }
}
