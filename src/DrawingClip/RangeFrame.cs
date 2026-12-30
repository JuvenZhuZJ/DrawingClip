using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using DrawingClip.Geometry;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Polyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace DrawingClip
{
    /// <summary>畫面上的範圍框。使用暫時圖形：不入圖檔、不可選取、不會出圖。</summary>
    internal sealed class RangeFrame : IDisposable
    {
        internal const short FrameColor = 30;
        private const short HandleColor = 150;
        private readonly List<Polyline> _shapes = new List<Polyline>();

        public RangeFrame(ClipBand band, bool withHandles)
        {
            try
            {
                Pt[] corners = band.Corners();
                Add(corners, FrameColor);
                if (!withHandles) return;
                double half = ViewHeight() * 0.006;
                for (int i = 0; i < 4; i++)
                {
                    Pt a = corners[i], b = corners[(i + 1) % 4];
                    Add(Square(a, half), HandleColor);
                    Add(Square(new Pt((a.X + b.X) / 2, (a.Y + b.Y) / 2), half), HandleColor);
                }
            }
            catch (System.Exception) { Dispose(); } // 框只是輔助顯示，失敗不影響裁剪
        }

        public static double ViewHeight() => Convert.ToDouble(CadApp.GetSystemVariable("VIEWSIZE"));

        private static Pt[] Square(Pt c, double h) =>
            new[] { new Pt(c.X - h, c.Y - h), new Pt(c.X + h, c.Y - h), new Pt(c.X + h, c.Y + h), new Pt(c.X - h, c.Y + h) };

        private void Add(Pt[] points, short color)
        {
            var shape = new Polyline(points.Length) { Closed = true, ColorIndex = color };
            for (int i = 0; i < points.Length; i++) shape.AddVertexAt(i, new Point2d(points[i].X, points[i].Y), 0, 0, 0);
            _shapes.Add(shape);
            // 空集合 = 所有視埠
            TransientManager.CurrentTransientManager.AddTransient(shape, TransientDrawingMode.DirectTopmost, 128, new IntegerCollection());
        }

        public void Dispose()
        {
            foreach (Polyline shape in _shapes)
            {
                try
                {
                    TransientManager.CurrentTransientManager.EraseTransient(shape, new IntegerCollection());
                }
                catch (System.Exception) { } // 圖檔關閉中
                shape.Dispose();
            }
            _shapes.Clear();
        }
    }

    /// <summary>拖動框的一個邊、角或整個框，並即時預覽。</summary>
    internal sealed class RangeJig : DrawJig
    {
        private readonly ClipBand _start;
        private readonly int _handle;
        private readonly Pt _from;
        private Point3d _cursor;

        public ClipBand Result { get; private set; }

        public RangeJig(ClipBand start, int handle, Pt from)
        {
            Result = _start = start;
            _handle = handle;
            _from = from;
            _cursor = EntityGeometry.ToPoint(from);
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            PromptPointResult r = prompts.AcquirePoint(new JigPromptPointOptions("\n指定新位置: ")
            {
                UserInputControls = UserInputControls.Accept3dCoordinates,
            });
            if (r.Status != PromptStatus.OK) return SamplerStatus.Cancel;
            if (r.Value.IsEqualTo(_cursor)) return SamplerStatus.NoChange;
            _cursor = r.Value;
            Result = _start.Drag(_handle, _from, EntityGeometry.ToPt(_cursor)) ?? Result; // 長寬為零時保留上一個
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            draw.SubEntityTraits.Color = RangeFrame.FrameColor;
            Pt[] c = Result.Corners();
            for (int i = 0; i < 4; i++)
                draw.Geometry.WorldLine(EntityGeometry.ToPoint(c[i]), EntityGeometry.ToPoint(c[(i + 1) % 4]));
            return true;
        }
    }
}
