using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using DrawingClip.Geometry;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Polyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using static DrawingClip.Lang;

namespace DrawingClip
{
    /// <summary>畫面上的範圍框。使用暫時圖形：不入圖檔、不可選取、不會出圖。</summary>
    internal sealed class RangeFrame : IDisposable
    {
        internal const short FrameColor = 30;
        private readonly List<Polyline> _shapes = new List<Polyline>();

        public readonly ClipBand Band;
        private bool _hot;

        public void SetHot(bool hot)
        {
            if (hot == _hot) return;
            _hot = hot;
            foreach (Polyline shape in _shapes)
            {
                shape.ColorIndex = hot ? 1 : FrameColor;
                TransientManager.CurrentTransientManager.UpdateTransient(shape, new IntegerCollection());
            }
        }

        public RangeFrame(ClipBand band)
        {
            Band = band;
            try
            {
                Add(band.Corners(), FrameColor);
            }
            catch (System.Exception) { Dispose(); } // 框只是輔助顯示，失敗不影響裁剪
        }

        public static double ViewHeight() => Convert.ToDouble(CadApp.GetSystemVariable("VIEWSIZE"));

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

    /// <summary>
    /// 調整範圍框的兩個步驟共用此拖曳器：先「選控制點」(靠近時吸附並變紅)，再「拖動」。
    /// </summary>
    internal sealed class RangeJig : DrawJig
    {
        private const short HandleColor = 150, HotColor = 1;
        private readonly Editor _ed;
        private readonly ClipBand _start;
        private readonly bool _dragging, _releaseDrops;
        /// <summary>框右上角外側的紅色叉叉。</summary>
        public const int DeleteHandle = 9;
        /// <summary>FlipHandle + 0..3：各邊外側的綠色箭頭，翻到該側。</summary>
        public const int FlipHandle = 10;
        /// <summary>框左上角外側的移動圖示：物件和框一起移動。</summary>
        public const int MoveHandle = 14;
        private readonly Pt _from;
        private Point3d _cursor;
        private double _drawnHeight; // 上次繪製時的視圖高度

        public ClipBand Result { get; private set; }
        public int Handle { get; private set; }
        /// <summary>選控制點時使用者按了 Enter。</summary>
        public bool Finished { get; private set; }
        public Pt Cursor => EntityGeometry.ToPt(_cursor);

        /// <summary>選控制點。</summary>
        public RangeJig(Editor ed, ClipBand band)
        {
            _ed = ed;
            Result = _start = band;
            Handle = -1;
        }

        /// <summary>拖動已選的控制點。</summary>
        /// <param name="releaseDrops">放開滑鼠鍵也算放下 (按住拖動)。</param>
        public RangeJig(Editor ed, ClipBand band, int handle, Pt from, bool releaseDrops) : this(ed, band)
        {
            _dragging = true;
            _releaseDrops = releaseDrops;
            Handle = handle;
            _from = from;
            _cursor = EntityGeometry.ToPoint(from);
        }

        private static double Radius => RangeFrame.ViewHeight() / 25;

        public PromptStatus Run()
        {
            if (_dragging) return _ed.Drag(this).Status; // 拖動時保留物件鎖點，方便對齊圖面

            // 選控制點時暫停物件鎖點，避免游標被附近圖形吸走
            object osmode = CadApp.GetSystemVariable("OSMODE");
            _ed.PointFilter += OnPointFilter;
            try
            {
                CadApp.SetSystemVariable("OSMODE", (short)(Convert.ToInt32(osmode) | 16384));
                return _ed.Drag(this).Status;
            }
            finally
            {
                _ed.PointFilter -= OnPointFilter;
                CadApp.SetSystemVariable("OSMODE", osmode);
            }
        }

        private Pt DeletePoint() => OutsideCorner(2);
        private Pt MovePoint() => OutsideCorner(3);

        private Pt OutsideCorner(int index)
        {
            Pt corner = _start.HandlePoint(index), center = _start.HandlePoint(8);
            double d = corner.DistanceXY(center), offset = RangeFrame.ViewHeight() * 0.045;
            return new Pt(corner.X + (corner.X - center.X) / d * offset, corner.Y + (corner.Y - center.Y) / d * offset);
        }

        private Pt FlipPoint(int edge, double extra = 0)
        {
            Pt middle = _start.HandlePoint(4 + edge), center = _start.HandlePoint(8);
            double d = middle.DistanceXY(center), offset = RangeFrame.ViewHeight() * 0.065 + extra;
            return new Pt(middle.X + (middle.X - center.X) / d * offset, middle.Y + (middle.Y - center.Y) / d * offset);
        }

        private int Grab(Pt p, out Pt magnet)
        {
            for (int i = 0; i < 4; i++)
            {
                magnet = FlipPoint(i);
                if (p.DistanceXY(magnet) <= RangeFrame.ViewHeight() * 0.02) return FlipHandle + i;
            }
            magnet = MovePoint();
            if (p.DistanceXY(magnet) <= RangeFrame.ViewHeight() * 0.022) return MoveHandle;
            magnet = DeletePoint();
            if (p.DistanceXY(magnet) <= RangeFrame.ViewHeight() * 0.022) return DeleteHandle;
            return _start.Grab(p, Radius, out magnet);
        }

        private void OnPointFilter(object sender, PointFilterEventArgs e)
        {
            try
            {
                Pt raw = EntityGeometry.ToPt(e.Context.RawPoint);
                Grab(raw, out Pt magnet);
                if (magnet.DistanceXY(raw) > 0) e.Result.NewPoint = new Point3d(magnet.X, magnet.Y, raw.Z);
            }
            catch (System.Exception) { } // 吸附失敗時仍可依紅色標示點選
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var options = new JigPromptPointOptions(_dragging
                ? Tr("\n移到新位置 (可使用目前開啟的物件鎖點)，點一下放下: ", "\nMove to the new position (your running object snaps work) and click: ")
                : Tr("\n點藍色方塊調整、框內移動、綠色箭頭翻到另一側、左上角十字箭頭連同物件移動、紅色叉叉刪除，按 Enter 完成: ", "\nBlue squares resize, inside moves the frame, green arrows flip, four-way arrow moves the objects too, red X deletes. Press Enter when done: "))
            {
                UserInputControls = UserInputControls.Accept3dCoordinates
                    | (_dragging ? 0 : UserInputControls.NullResponseAccepted)
                    | (_releaseDrops ? UserInputControls.AcceptMouseUpAsPoint : 0),
            };
            PromptPointResult r = prompts.AcquirePoint(options);
            if (r.Status == PromptStatus.None && !_dragging) Finished = true;
            if (r.Status != PromptStatus.OK) return SamplerStatus.Cancel;

            // 縮放後必須重畫，控制點在螢幕上才會維持相同大小
            bool zoomed = RangeFrame.ViewHeight() != _drawnHeight;
            bool moved = !r.Value.IsEqualTo(_cursor);
            _cursor = r.Value;
            if (_dragging)
            {
                if (!moved && !zoomed) return SamplerStatus.NoChange;
                Result = _start.Drag(Handle, _from, Cursor) ?? Result; // 長寬為零時保留上一個
                return SamplerStatus.OK;
            }
            int handle = Grab(Cursor, out _);
            if (handle == Handle && !zoomed) return SamplerStatus.NoChange;
            Handle = handle;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            Pt[] c = Result.Corners();
            _drawnHeight = RangeFrame.ViewHeight();
            double size = _drawnHeight * 0.008;
            for (int i = 0; i < 4; i++)
            {
                draw.SubEntityTraits.Color = Handle == 8 || Handle == 4 + i ? HotColor : RangeFrame.FrameColor;
                draw.Geometry.WorldLine(EntityGeometry.ToPoint(c[i]), EntityGeometry.ToPoint(c[(i + 1) % 4]));
            }
            // 被選中的最後畫，才不會被蓋住。整框拖過對邊時編號會對調，因此拖動中只標示游標處
            for (int i = 0; i < 9; i++)
                if (_dragging || i != Handle) Square(draw, Result.HandlePoint(i), size, HandleColor);
            if (_dragging) Square(draw, Handle == 8 ? Result.HandlePoint(8) : Cursor, size * 1.6, HotColor);
            else if (Handle >= 0 && Handle < DeleteHandle) Square(draw, Result.HandlePoint(Handle), size * 1.6, HotColor);
            if (!_dragging)
                for (int i = 0; i < 4; i++) DrawFlip(draw, i, size * (Handle == FlipHandle + i ? 2.4 : 1.6));
            if (!_dragging) DrawMove(draw, MovePoint(), size * (Handle == MoveHandle ? 2.2 : 1.6), Handle == MoveHandle ? HotColor : HandleColor);
            if (!_dragging) DrawDelete(draw, DeletePoint(), size * (Handle == DeleteHandle ? 2.2 : 1.6));
            return true;
        }

        private void DrawFlip(WorldDraw draw, int edge, double h)
        {
            Pt tip = FlipPoint(edge, h), back = FlipPoint(edge, -h);
            double nx = -(tip.Y - back.Y) / 2, ny = (tip.X - back.X) / 2;
            Fill(draw, Handle == FlipHandle + edge ? HotColor : (short)3, tip, new Pt(back.X + nx, back.Y + ny), new Pt(back.X - nx, back.Y - ny));
        }

        private static void DrawMove(WorldDraw draw, Pt p, double h, short color)
        {
            Square(draw, p, h, color);
            foreach (int s in new[] { 1, -1 }) // 白色十字箭頭
            {
                double tip = h * 0.85 * s, neck = h * 0.4 * s, w = h * 0.35, t = h * 0.1;
                Fill(draw, 7, new Pt(p.X + tip, p.Y), new Pt(p.X + neck, p.Y + w), new Pt(p.X + neck, p.Y - w));
                Fill(draw, 7, new Pt(p.X, p.Y + tip), new Pt(p.X + w, p.Y + neck), new Pt(p.X - w, p.Y + neck));
                Fill(draw, 7, new Pt(p.X, p.Y - t), new Pt(p.X + neck, p.Y - t), new Pt(p.X + neck, p.Y + t), new Pt(p.X, p.Y + t));
                Fill(draw, 7, new Pt(p.X - t, p.Y), new Pt(p.X - t, p.Y + neck), new Pt(p.X + t, p.Y + neck), new Pt(p.X + t, p.Y));
            }
        }

        private static void DrawDelete(WorldDraw draw, Pt p, double h)
        {
            Square(draw, p, h, HotColor);
            foreach (int sign in new[] { 1, -1 })
            {
                double a = h * 0.62, t = h * 0.14;
                Fill(draw, 7, new Pt(p.X - a - t, p.Y - sign * (a - t)), new Pt(p.X - a + t, p.Y - sign * (a + t)),
                    new Pt(p.X + a + t, p.Y + sign * (a - t)), new Pt(p.X + a - t, p.Y + sign * (a + t)));
            }
        }

        private static void Square(WorldDraw draw, Pt p, double h, short color) =>
            Fill(draw, color, new Pt(p.X - h, p.Y - h), new Pt(p.X + h, p.Y - h), new Pt(p.X + h, p.Y + h), new Pt(p.X - h, p.Y + h));

        private static void Fill(WorldDraw draw, short color, params Pt[] corners)
        {
            draw.SubEntityTraits.Color = color;
            draw.SubEntityTraits.FillType = FillType.FillAlways;
            using (var points = new Point3dCollection())
            {
                foreach (Pt c in corners) points.Add(new Point3d(c.X, c.Y, 0));
                draw.Geometry.Polygon(points);
            }
            draw.SubEntityTraits.FillType = FillType.FillNever;
        }
    }

    /// <summary>
    /// 新增剖面框的兩個步驟：先由游標方向決定切線水平或垂直，再由游標位置決定保留哪一側。
    /// </summary>
    internal sealed class CutJig : DrawJig
    {
        private readonly Editor _ed;
        private readonly ClipBand _box;
        private readonly Pt _through;
        private readonly bool _choosingSide;
        private Point3d _cursor;

        public bool AlongLength { get; private set; }
        public Pt Cursor => EntityGeometry.ToPt(_cursor);

        /// <summary>決定切線方向。</summary>
        public CutJig(Editor ed, ClipBand box, Pt through)
        {
            _ed = ed;
            _box = box;
            _through = through;
            _cursor = EntityGeometry.ToPoint(through);
            AlongLength = true;
        }

        /// <summary>決定保留哪一側。</summary>
        public CutJig(Editor ed, ClipBand box, Pt through, bool alongLength) : this(ed, box, through)
        {
            _choosingSide = true;
            AlongLength = alongLength;
        }

        public PromptStatus Run() => _ed.Drag(this).Status;

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var options = new JigPromptPointOptions(_choosingSide
                ? Tr("\n點選要保留的一側 (打叉的一側會隱藏): ", "\nClick the side to keep (the crossed-out side will be hidden): ")
                : Tr("\n移動滑鼠決定切線方向 (左右移動為水平，上下移動為垂直)，點一下確定: ", "\nMove the mouse sideways for a horizontal line or up/down for a vertical one, then click: "))
            {
                UserInputControls = UserInputControls.Accept3dCoordinates,
            };
            PromptPointResult r = prompts.AcquirePoint(options);
            if (r.Status != PromptStatus.OK) return SamplerStatus.Cancel;
            if (r.Value.IsEqualTo(_cursor)) return SamplerStatus.NoChange;
            _cursor = r.Value;
            if (!_choosingSide) AlongLength = _box.IsAlongLength(_through, Cursor);
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            Pt[] line = _box.CutLine(_through, AlongLength);
            if (line == null) return true;
            if (_choosingSide)
            {
                // 游標所在側保留：綠色框；另一側會隱藏：紅色大叉
                Pt[] c = _box.Cut(_through, AlongLength, Cursor).Corners();
                draw.SubEntityTraits.Color = 3;
                for (int i = 0; i < 4; i++) Line(draw, c[i], c[(i + 1) % 4]);
                c = _box.Cut(_through, AlongLength, Cursor, other: true).Corners();
                draw.SubEntityTraits.Color = 1;
                Line(draw, c[0], c[2]);
                Line(draw, c[1], c[3]);
            }
            draw.SubEntityTraits.Color = 1;
            Line(draw, line[0], line[1]);
            return true;
        }

        private static void Line(WorldDraw draw, Pt a, Pt b) =>
            draw.Geometry.WorldLine(EntityGeometry.ToPoint(a), EntityGeometry.ToPoint(b));
    }
}
