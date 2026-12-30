using System;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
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
                if (!ClipRegistry.TryGetBand(entity, out ClipBand band) || !EntityGeometry.TryRead(entity, out ClipPath path))
                    return base.WorldDraw(drawable, wd);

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
            if (!TryFind(entity, mode, pick, last, points))
                base.GetObjectSnapPoints(entity, mode, marker, pick, last, view, points, geometryIds, insertion);
        }

        private static bool TryFind(Entity entity, ObjectSnapModes mode, Point3d pick, Point3d last, Point3dCollection points)
        {
            try
            {
                if (!ClipRegistry.TryGetBand(entity, out ClipBand band) || !EntityGeometry.TryRead(entity, out ClipPath path)) return false;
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
                Vector3d x = entity.Database.Ucsxdir;
                foreach (Pt p in VisibleSnap.Find(band, clip, kind, EntityGeometry.ToPt(pick), EntityGeometry.ToPt(last), Math.Atan2(x.Y, x.X)))
                    points.Add(EntityGeometry.ToPoint(p));
                return true;
            }
            catch (System.Exception) { return false; }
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
}
