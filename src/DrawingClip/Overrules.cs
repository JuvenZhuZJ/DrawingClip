using System;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using DrawingClip.Geometry;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace DrawingClip
{
    // 覆寫由 AutoCAD 原生程式碼呼叫，例外不可外漏；失敗時一律退回原生行為 (完整顯示)。

    /// <summary>只畫窄帶內的部分。</summary>
    internal sealed class ClipDrawOverrule : DrawableOverrule
    {
        public ClipDrawOverrule() { SetCustomFilter(); }

        public override bool IsApplicable(RXObject subject) =>
            subject is Entity e && ClipRegistry.TryGetBand(e, out _);

        public override bool WorldDraw(Drawable drawable, WorldDraw wd)
        {
            var fragments = new DBObjectCollection();
            try
            {
                var entity = (Entity)drawable;
                if (!ClipRegistry.TryGetBand(entity, out ClipBand band)) return base.WorldDraw(drawable, wd);
                if (!EntityGeometry.TryRead(entity, out ClipPath path)) return DrawWithBoundary(entity, band, wd);

                ClipResult clip = band.Clip(path);
                if (clip.FullyVisible) return base.WorldDraw(drawable, wd);

                // 先全部建立成功才開始畫，避免中途失敗時重複繪製
                foreach (var run in clip.Runs)
                    foreach (Entity f in EntityGeometry.CreateFragments(entity, run)) fragments.Add(f);
            }
            catch (System.Exception)
            {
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
        private bool DrawWithBoundary(Entity entity, ClipBand band, WorldDraw wd)
        {
            switch (Classify(entity, band))
            {
                case Overlap.Outside: return true; // 不畫，也不需要 ViewportDraw
                case Overlap.Inside: return base.WorldDraw(entity, wd);
            }
            using (ClipBoundary boundary = CreateBoundary(band))
            {
                bool pushed = wd.Geometry.PushClipBoundary(boundary);
                try { return base.WorldDraw(entity, wd); }
                finally { if (pushed) wd.Geometry.PopClipBoundary(); }
            }
        }

        public override void ViewportDraw(Drawable drawable, ViewportDraw vd)
        {
            if (!(drawable is Entity entity) || !ClipRegistry.TryGetBand(entity, out ClipBand band)
                || Classify(entity, band) == Overlap.Inside)
            {
                base.ViewportDraw(drawable, vd);
                return;
            }
            using (ClipBoundary boundary = CreateBoundary(band))
            {
                bool pushed = vd.Geometry.PushClipBoundary(boundary);
                try { base.ViewportDraw(drawable, vd); }
                finally { if (pushed) vd.Geometry.PopClipBoundary(); }
            }
        }

        private static Overlap Classify(Entity entity, ClipBand band)
        {
            try
            {
                Extents3d box = entity.GeometricExtents;
                return band.Classify(EntityGeometry.ToPt(box.MinPoint), EntityGeometry.ToPt(box.MaxPoint));
            }
            catch (System.Exception) { return Overlap.Crossing; } // 例如空圖塊沒有外框
        }

        private static ClipBoundary CreateBoundary(ClipBand band)
        {
            var points = new Point2dCollection();
            foreach (Pt p in band.Corners()) points.Add(new Point2d(p.X, p.Y));
            var boundary = new ClipBoundary
            {
                // 模型空間圖元以世界座標繪製，因此裁剪空間就是世界座標
                NormalVector = Vector3d.ZAxis,
                Point = Point3d.Origin,
                TransformToClipSpace = Matrix3d.Identity,
                TransformInverseBlockRefXForm = Matrix3d.Identity,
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
            subject is Entity e && ClipRegistry.TryGetBand(e, out _);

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
                if (!ClipRegistry.TryGetBand(entity, out ClipBand band) || !EntityGeometry.TryRead(entity, out ClipPath path)) return false;
                return Find(band, path, entity.Database, mode, pick, last, points);
            }
            catch (System.Exception) { return false; }
        }

        /// <summary>圖塊內的線段：以世界座標副本計算可見段，讓切口也能鎖端點。</summary>
        private static bool TryFindInBlock(Entity entity, Matrix3d insertion, ObjectSnapModes mode, Point3d pick, Point3d last,
            Point3dCollection points)
        {
            try
            {
                if (!ClipRegistry.TryGetBlockBand(entity, insertion, out ClipBand band)) return false;
                // 不等比縮放的圓弧無法轉成圓弧，會擲出例外並退回原生鎖點 (仍由 HiddenSnapFilter 過濾)
                using (Entity copy = entity.GetTransformedCopy(insertion))
                    return EntityGeometry.TryRead(copy, out ClipPath path) && Find(band, path, entity.Database, mode, pick, last, points);
            }
            catch (System.Exception) { return false; }
        }

        private static bool Find(ClipBand band, ClipPath path, Database db, ObjectSnapModes mode, Point3d pick, Point3d last,
            Point3dCollection points)
        {
            ClipResult clip = band.Clip(path);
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
            foreach (Pt p in VisibleSnap.Find(band, clip, kind, EntityGeometry.ToPt(pick), EntityGeometry.ToPt(last), Math.Atan2(x.Y, x.X)))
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

        private static bool IsClipped(Entity e) => ClipRegistry.TryGetBand(e, out _);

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
                return ClipRegistry.TryGetBand(e, out ClipBand band) && EntityGeometry.TryRead(e, out ClipPath path)
                    && band.Hides(path, EntityGeometry.ToPt(p));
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
                if (session == null || session.Band.Contains(EntityGeometry.ToPt(c.ObjectSnappedPoint))) return;
                if (c.GetAlignmentPaths().Length > 0) return; // 延伸、平行追蹤是使用者刻意離開窄帶

                foreach (FullSubentityPath path in c.GetKeyPointEntities())
                {
                    ObjectId[] ids = path.GetObjectIds();
                    if (ids == null || !ids.Any(session.Ids.Contains)) continue;
                    e.Result.NewPoint = c.RawPoint;
                    e.Result.DisplayObjectSnapGlyph = false;
                    return;
                }
            }
            catch (System.Exception) { }
        }
    }
}
