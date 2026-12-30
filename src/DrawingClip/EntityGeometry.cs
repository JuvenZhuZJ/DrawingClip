using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using DrawingClip.Geometry;

namespace DrawingClip
{
    /// <summary>AutoCAD 圖元與純幾何模型之間的轉換。只讀取原圖元，從不修改。</summary>
    internal static class EntityGeometry
    {
        /// <summary>不支援的類型，或圓弧／聚合線不平行世界 XY 平面時，傳回 false。</summary>
        public static bool TryRead(Entity entity, out ClipPath path)
        {
            path = new ClipPath();
            switch (entity)
            {
                case Line line:
                    path.Segments.Add(Segment.Line(ToPt(line.StartPoint), ToPt(line.EndPoint)));
                    return true;

                case Arc arc:
                {
                    if (!IsFlat(arc.Normal, out int sign)) return false;
                    // 由 WCS 起點推算角度，鏡射圓弧 (法線 -Z) 也適用
                    Vector3d v = arc.StartPoint - arc.Center;
                    path.Segments.Add(Segment.Arc(ToPt(arc.Center), arc.Radius, Math.Atan2(v.Y, v.X), sign * arc.TotalAngle));
                    return true;
                }

                case Circle circle:
                    if (!IsFlat(circle.Normal, out _)) return false;
                    path.Closed = true;
                    path.Segments.Add(Segment.Arc(ToPt(circle.Center), circle.Radius, 0, Segment.TwoPi));
                    return true;

                case Polyline pl:
                {
                    if (!IsFlat(pl.Normal, out int sign)) return false;
                    int n = pl.NumberOfVertices, count = pl.Closed ? n : n - 1;
                    path.Closed = pl.Closed;
                    for (int i = 0; i < count; i++)
                        path.Segments.Add(Segment.Bulge(
                            ToPt(pl.GetPoint3dAt(i)), ToPt(pl.GetPoint3dAt((i + 1) % n)), sign * pl.GetBulgeAt(i)));
                    return count > 0;
                }
            }
            return false;
        }

        /// <summary>為一串可見段建立不入資料庫的繪圖用圖元，保留厚度與聚合線寬度。</summary>
        public static IEnumerable<Entity> CreateFragments(Entity source, List<Piece> run)
        {
            if (source is Polyline pl)
            {
                yield return CreatePolyline(pl, run);
                yield break;
            }
            foreach (Piece p in run)
            {
                if (!p.Seg.IsArc)
                {
                    var line = (Line)source;
                    yield return new Line(ToPoint(p.Start), ToPoint(p.End)) { Normal = line.Normal, Thickness = line.Thickness };
                    continue;
                }
                Vector3d normal = source is Arc a ? a.Normal : ((Circle)source).Normal;
                double thickness = source is Arc b ? b.Thickness : ((Circle)source).Thickness;
                double from = p.Seg.AngleAt(p.T0), to = p.Seg.AngleAt(p.T1);
                yield return new Arc(ToPoint(p.Seg.Center), Vector3d.ZAxis, p.Seg.Radius, Math.Min(from, to), Math.Max(from, to))
                {
                    Thickness = normal.Z < 0 ? -thickness : thickness,
                };
            }
        }

        private static Polyline CreatePolyline(Polyline source, List<Piece> run)
        {
            var result = new Polyline(run.Count + 1)
            {
                Normal = source.Normal,
                Elevation = source.Elevation,
                Thickness = source.Thickness,
                Plinegen = source.Plinegen,
            };
            Matrix3d toOcs = Matrix3d.WorldToPlane(source.Normal);
            int sign = source.Normal.Z < 0 ? -1 : 1;
            for (int i = 0; i < run.Count; i++)
            {
                Piece p = run[i];
                double w0 = source.GetStartWidthAt(p.Index), dw = source.GetEndWidthAt(p.Index) - w0;
                double bulge = p.Seg.IsArc ? sign * Math.Tan(p.Seg.Sweep * (p.T1 - p.T0) / 4) : 0;
                result.AddVertexAt(i, ToOcs(p.Start, toOcs), bulge, w0 + dw * p.T0, w0 + dw * p.T1);
            }
            result.AddVertexAt(run.Count, ToOcs(run[run.Count - 1].End, toOcs), 0, 0, 0);
            return result;
        }

        public static Pt ToPt(Point3d p) => new Pt(p.X, p.Y, p.Z);
        public static Point3d ToPoint(Pt p) => new Point3d(p.X, p.Y, p.Z);

        private static Point2d ToOcs(Pt p, Matrix3d toOcs)
        {
            Point3d q = ToPoint(p).TransformBy(toOcs);
            return new Point2d(q.X, q.Y);
        }

        private static bool IsFlat(Vector3d normal, out int sign)
        {
            sign = normal.Z < 0 ? -1 : 1;
            return Math.Abs(normal.X) < 1e-8 && Math.Abs(normal.Y) < 1e-8;
        }
    }
}
