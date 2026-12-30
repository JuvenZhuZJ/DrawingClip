using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Autodesk.AutoCAD.Geometry;
using DrawingClip.Geometry;

namespace DrawingClip
{
    /// <summary>
    /// 物件看得見的部分的外框。圖塊的 GeometricExtents 會包括凍結圖層、隱藏的動態圖塊狀態和 XCLIP 以外的內容，
    /// 直接使用時新剖面框可能遠大於畫面上看到的圖形。
    /// </summary>
    internal sealed class VisibleExtents
    {
        private readonly Transaction _tr;
        private readonly Dictionary<ObjectId, Extents3d?> _blocks = new Dictionary<ObjectId, Extents3d?>();
        private readonly Dictionary<ObjectId, int> _layers = new Dictionary<ObjectId, int>(); // 0 顯示、1 關閉、2 凍結

        public VisibleExtents(Transaction tr) => _tr = tr;

        public Extents3d Of(Entity entity)
        {
            Extents3d full = entity.GeometricExtents;
            if (!(entity is BlockReference br)) return full;
            Extents3d box = full;
            try
            {
                if (OfBlock(br.BlockTableRecord, 0) is Extents3d content) box = Intersect(box, Transform(content, br.BlockTransform));
                if (OfClip(br) is Extents3d clip) box = Intersect(box, clip);
            }
            catch (System.Exception) { box = full; } // 無法讀取內容時沿用完整外框
            ClipSession.AddAttributes(br, ref box);
            return box;
        }

        /// <summary>物件可見部分的外框點。region 為目前裁剪它的範圍 (沒有則為 null)；完全隱藏時沒有任何點。</summary>
        public List<Pt> PointsOf(Entity entity, ClipRegion region)
        {
            if (region != null && EntityGeometry.TryRead(entity, out ClipPath path)) return region.VisiblePoints(path);
            Extents3d box = Of(entity);
            Pt min = EntityGeometry.ToPt(box.MinPoint), max = EntityGeometry.ToPt(box.MaxPoint);
            return region != null ? region.VisiblePoints(min, max) : new List<Pt> { min, new Pt(max.X, min.Y), max, new Pt(min.X, max.Y) };
        }

        private Extents3d? OfBlock(ObjectId id, int depth)
        {
            if (_blocks.TryGetValue(id, out Extents3d? known)) return known;
            Extents3d? result = null;
            if (depth > 16) return null;
            foreach (ObjectId child in (BlockTableRecord)_tr.GetObject(id, OpenMode.ForRead))
            {
                if (!(_tr.GetObject(child, OpenMode.ForRead) is Entity e) || !e.Visible || e is Xline || e is Ray) continue;
                if (e is AttributeDefinition definition && !definition.Constant) continue;
                if (e is DBText text && string.IsNullOrWhiteSpace(text.TextString)) continue;
                int layer = Layer(e.LayerId);
                if (layer == 2 || (layer == 1 && !(e is BlockReference))) continue;
                Extents3d? part = null;
                if (e is BlockReference br)
                {
                    if (OfBlock(br.BlockTableRecord, depth + 1) is Extents3d inner) part = Transform(inner, br.BlockTransform);
                }
                else
                {
                    try { part = e.GeometricExtents; }
                    catch (Autodesk.AutoCAD.Runtime.Exception) { } // 空文字等沒有外框的物件
                }
                if (!part.HasValue) continue;
                if (result.HasValue)
                {
                    Extents3d sum = result.Value;
                    sum.AddExtents(part.Value);
                    result = sum;
                }
                else result = part;
            }
            _blocks[id] = result;
            return result;
        }

        private int Layer(ObjectId id)
        {
            if (_layers.TryGetValue(id, out int state)) return state;
            var layer = (LayerTableRecord)_tr.GetObject(id, OpenMode.ForRead);
            // 圖塊內 0 圖層的物件跟隨圖塊所在的圖層
            return _layers[id] = layer.Name == "0" ? 0 : layer.IsFrozen ? 2 : layer.IsOff ? 1 : 0;
        }

        /// <summary>圖塊的 XCLIP 範圍；沒有、已停用或反向時傳回 null。</summary>
        private Extents3d? OfClip(BlockReference br)
        {
            if (br.ExtensionDictionary.IsNull) return null;
            var extension = (DBDictionary)_tr.GetObject(br.ExtensionDictionary, OpenMode.ForRead);
            if (!extension.Contains("ACAD_FILTER")) return null;
            var filters = (DBDictionary)_tr.GetObject(extension.GetAt("ACAD_FILTER"), OpenMode.ForRead);
            if (!filters.Contains("SPATIAL") || !(_tr.GetObject(filters.GetAt("SPATIAL"), OpenMode.ForRead) is SpatialFilter filter)) return null;
            if (!filter.Definition.Enabled || filter.Inverted) return null;

            Matrix3d toWorld = br.BlockTransform * filter.OriginalInverseBlockTransform * filter.ClipSpaceToWorldCoordinateSystemTransform;
            Point2d[] p = filter.Definition.GetPoints().Cast<Point2d>().ToArray();
            if (p.Length == 2) p = new[] { p[0], new Point2d(p[1].X, p[0].Y), p[1], new Point2d(p[0].X, p[1].Y) }; // 矩形只存對角
            return p.Length < 3 ? (Extents3d?)null : Bounds(p.Select(q => new Point3d(q.X, q.Y, 0).TransformBy(toWorld)));
        }

        private static Extents3d Transform(Extents3d box, Matrix3d m)
        {
            Point3d a = box.MinPoint, b = box.MaxPoint;
            return Bounds(from x in new[] { a.X, b.X } from y in new[] { a.Y, b.Y } from z in new[] { a.Z, b.Z } select new Point3d(x, y, z).TransformBy(m));
        }

        private static Extents3d Bounds(IEnumerable<Point3d> points)
        {
            Point3d[] p = points.ToArray(); // 不使用 new Extents3d()：初值可能把原點算進去
            return new Extents3d(new Point3d(p.Min(q => q.X), p.Min(q => q.Y), p.Min(q => q.Z)), new Point3d(p.Max(q => q.X), p.Max(q => q.Y), p.Max(q => q.Z)));
        }

        /// <summary>只取 XY 的交集；不相交時保留 a，表示 b 的換算不可靠。</summary>
        private static Extents3d Intersect(Extents3d a, Extents3d b)
        {
            double x0 = Math.Max(a.MinPoint.X, b.MinPoint.X), x1 = Math.Min(a.MaxPoint.X, b.MaxPoint.X);
            double y0 = Math.Max(a.MinPoint.Y, b.MinPoint.Y), y1 = Math.Min(a.MaxPoint.Y, b.MaxPoint.Y);
            return x0 > x1 || y0 > y1 ? a : new Extents3d(new Point3d(x0, y0, a.MinPoint.Z), new Point3d(x1, y1, a.MaxPoint.Z));
        }
    }
}
