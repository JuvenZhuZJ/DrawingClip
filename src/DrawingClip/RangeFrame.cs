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
        internal const short FrameColor = 30, PausedColor = 32;
        private readonly List<Polyline> _shapes = new List<Polyline>();

        public readonly ClipBand Band;
        private readonly short _color;
        private bool _hot;

        public void SetHot(bool hot)
        {
            if (hot == _hot) return;
            _hot = hot;
            foreach (Polyline shape in _shapes)
            {
                shape.ColorIndex = hot ? (short)1 : _color;
                TransientManager.CurrentTransientManager.UpdateTransient(shape, new IntegerCollection());
            }
        }

        /// <param name="paused">暫時顯示期間：較暗的虛線框，提醒此處仍有剖面框。</param>
        public RangeFrame(ClipBand band, bool paused = false)
        {
            Band = band;
            _color = paused ? PausedColor : FrameColor;
            try
            {
                if (!paused) Add(band.Corners());
                else foreach (Pt[] dash in band.Dashes()) Add(dash);
            }
            catch (System.Exception) { Dispose(); } // 框只是輔助顯示，失敗不影響裁剪
        }

        public static double ViewHeight() => Convert.ToDouble(CadApp.GetSystemVariable("VIEWSIZE"));

        private void Add(Pt[] points)
        {
            var shape = new Polyline(points.Length) { Closed = points.Length > 2, ColorIndex = _color };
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
    /// 調整範圍框的兩個步驟共用此拖曳器：先「選控制點」(游標在控制點上時變色)，再「拖動」。
    /// </summary>
    internal sealed class RangeJig : DrawJig
    {
        private readonly short _gripColor = Variable("GRIPCOLOR", 150), _hoverColor = Variable("GRIPHOVER", 11), _hotColor = Variable("GRIPHOT", 12);
        private readonly short _contour = Variable("GRIPCONTOUR", 251), _gripSize = Variable("GRIPSIZE", 5);
        private readonly Editor _ed;
        private readonly ClipBand _start;
        private readonly bool _dragging, _releaseDrops;
        /// <summary>框右上角外側的紅色叉叉。</summary>
        public const int DeleteHandle = 9;
        /// <summary>FlipHandle + 0..3：各邊外側的翻轉圖示，翻到該側。</summary>
        public const int FlipHandle = 10;
        /// <summary>框左上角外側的移動圖示：物件和框一起移動。</summary>
        public const int MoveHandle = 14;
        /// <summary>叉叉正下方的眼睛：張開為裁剪中，閉上為暫時完整顯示。</summary>
        public const int EyeHandle = 15;
        private readonly bool _paused;
        private readonly Pt _from;
        private Point3d _cursor;
        private double _drawnHeight; // 上次繪製時的視圖高度

        public ClipBand Result { get; private set; }
        public int Handle { get; private set; }
        /// <summary>選控制點時使用者按了 Enter。</summary>
        public bool Finished { get; private set; }
        public Pt Cursor => EntityGeometry.ToPt(_cursor);

        /// <summary>選控制點。</summary>
        public RangeJig(Editor ed, ClipBand band, bool paused)
        {
            _paused = paused;
            _ed = ed;
            Result = _start = band;
            Handle = -1;
        }

        /// <summary>拖動已選的控制點。</summary>
        /// <param name="releaseDrops">放開滑鼠鍵也算放下 (按住拖動)。</param>
        public RangeJig(Editor ed, ClipBand band, int handle, Pt from, bool releaseDrops) : this(ed, band, false)
        {
            _dragging = true;
            _releaseDrops = releaseDrops;
            Handle = handle;
            _from = from;
            _cursor = EntityGeometry.ToPoint(from);
        }

        // 大小、顏色都沿用使用者的 AutoCAD 掣點設定 (選項 > 選取)
        private static short Variable(string name, short fallback)
        {
            try { return Convert.ToInt16(CadApp.GetSystemVariable(name)); }
            catch (System.Exception) { return fallback; }
        }

        /// <summary>螢幕上 n 個像素 (以 100% 縮放計) 對應的圖面長度。</summary>
        private static double Pixels(double n)
        {
            double height = ((Point2d)CadApp.GetSystemVariable("SCREENSIZE")).Y;
            return n * RibbonUi.DpiScale() * RangeFrame.ViewHeight() / Math.Max(height, 1);
        }

        private double Grip => Pixels(Math.Max(3, Math.Min((int)_gripSize, 12)));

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
        private Pt EyePoint()
        {
            Pt x = DeletePoint(), top = _start.HandlePoint(2), bottom = _start.HandlePoint(1);
            double step = (Pixels(18) + Grip * 2) / top.DistanceXY(bottom);
            return new Pt(x.X + (bottom.X - top.X) * step, x.Y + (bottom.Y - top.Y) * step);
        }

        private Pt MovePoint() => OutsideCorner(3);

        private Pt OutsideCorner(int index)
        {
            Pt corner = _start.HandlePoint(index), center = _start.HandlePoint(8);
            double d = corner.DistanceXY(center), offset = Pixels(18) + Grip * 2;
            return new Pt(corner.X + (corner.X - center.X) / d * offset, corner.Y + (corner.Y - center.Y) / d * offset);
        }

        private Pt Outward(int edge)
        {
            Pt middle = _start.HandlePoint(4 + edge), center = _start.HandlePoint(8);
            double d = middle.DistanceXY(center);
            return new Pt((middle.X - center.X) / d, (middle.Y - center.Y) / d);
        }

        private Pt FlipPoint(int edge)
        {
            Pt middle = _start.HandlePoint(4 + edge), n = Outward(edge);
            double offset = Pixels(14) + Grip * 2;
            return new Pt(middle.X + n.X * offset, middle.Y + n.Y * offset);
        }

        /// <summary>游標正下方的控制點或圖示，沒有則為 -1；只是靠近不算。</summary>
        private int Grab(Pt p, out Pt magnet)
        {
            double reach = Grip * 2 + Pixels(1);
            for (int i = 0; i < 4; i++)
            {
                magnet = FlipPoint(i);
                if (p.DistanceXY(magnet) <= reach) return FlipHandle + i;
            }
            magnet = EyePoint();
            if (p.DistanceXY(magnet) <= reach) return EyeHandle;
            magnet = MovePoint();
            if (p.DistanceXY(magnet) <= reach) return MoveHandle;
            magnet = DeletePoint();
            if (p.DistanceXY(magnet) <= reach) return DeleteHandle;
            int handle = _start.HandleAt(p, Grip * 1.6 + Pixels(1));
            magnet = handle < 0 ? p : _start.HandlePoint(handle);
            return handle;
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

        /// <summary>將十字游標移到方塊中心，同 AutoCAD 的掣點。</summary>
        private void SnapCrosshair(Pt target)
        {
            try
            {
                Commands.GetCursorPos(out Commands.ScreenPoint now);
                IntPtr window = FrameClick.WindowFromPoint(now);
                var pixel = _ed.PointToScreen(new Point3d(target.X, target.Y, _cursor.Z), Convert.ToInt32(CadApp.GetSystemVariable("CVPORT")));
                var p = new Commands.ScreenPoint { X = (int)Math.Round((double)pixel.X), Y = (int)Math.Round((double)pixel.Y) };
                if (!FrameClick.ClientToScreen(window, ref p)) return;
                // 滑鼠已快速經過，或換算結果不合理時不移動
                double limit = 30 * RibbonUi.DpiScale();
                if (Math.Abs(p.X - now.X) > limit || Math.Abs(p.Y - now.Y) > limit) return;
                FrameClick.SetCursorPos(p.X, p.Y);
            }
            catch (System.Exception) { } // 不跳過去時仍可點選
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var options = new JigPromptPointOptions(_dragging
                ? Tr("\n移到新位置 (可使用目前開啟的物件鎖點)，點一下放下: ", "\nMove to the new position (your running object snaps work) and click: ")
                : Tr("\n點方塊調整、中央方塊移動、雙箭頭翻到另一側、十字箭頭連同物件移動、眼睛暫時顯示、叉叉刪除，按 Enter 完成: ", "\nSquares resize, the center square moves the frame, double arrows flip, four-way arrow moves the objects too, eye shows everything or crops again, X deletes. Press Enter when done: "))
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
            int handle = Grab(Cursor, out Pt magnet);
            if (handle != Handle && handle >= 0 && handle < 9) SnapCrosshair(magnet); // 只在剛碰到時跳一次，之後可自由移開
            if (handle == Handle && !zoomed) return SamplerStatus.NoChange;
            Handle = handle;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            Pt[] c = Result.Corners();
            _drawnHeight = RangeFrame.ViewHeight();
            double g = Grip;
            short active = _dragging ? _hotColor : _hoverColor;
            Pt u = new Pt((c[1].X - c[0].X) / Result.Length, (c[1].Y - c[0].Y) / Result.Length), v = new Pt(-u.Y, u.X);
            if (_paused && !_dragging) // 與靜態外框相同的虛線
            {
                draw.SubEntityTraits.Color = RangeFrame.PausedColor;
                foreach (Pt[] dash in Result.Dashes()) draw.Geometry.WorldLine(EntityGeometry.ToPoint(dash[0]), EntityGeometry.ToPoint(dash[1]));
            }
            for (int i = 0; i < 4; i++)
            {
                bool lit = Handle == 8 || Handle == 4 + i;
                if (_paused && !_dragging && !lit) continue;
                draw.SubEntityTraits.Color = lit ? active : RangeFrame.FrameColor;
                draw.Geometry.WorldLine(EntityGeometry.ToPoint(c[i]), EntityGeometry.ToPoint(c[(i + 1) % 4]));
            }
            // 整框拖過對邊時編號會對調，因此拖動中只標示游標處
            for (int i = 0; i < 9; i++)
            {
                Pt axis = i == 5 || i == 7 ? v : u;
                Pt[] shape = i >= 4 && i < 8 ? GripShapes.Edge(Result.HandlePoint(i), axis.X, axis.Y, g) : GripShapes.Square(Result.HandlePoint(i), u.X, u.Y, g);
                Fill(draw, !_dragging && i == Handle ? active : _gripColor, true, shape);
            }
            if (_dragging)
            {
                Fill(draw, active, true, GripShapes.Square(Handle == 8 ? Result.HandlePoint(8) : Cursor, u.X, u.Y, g));
                return true;
            }
            for (int i = 0; i < 4; i++)
                Fill(draw, Handle == FlipHandle + i ? active : _gripColor, GripShapes.Flip(FlipPoint(i), Outward(i).X, Outward(i).Y, g));
            Fill(draw, Handle == MoveHandle ? active : _gripColor, GripShapes.FourWay(MovePoint(), g));
            Fill(draw, Handle == EyeHandle ? active : _gripColor, GripShapes.Eye(EyePoint(), g, !_paused));
            Fill(draw, Handle == DeleteHandle ? active : (short)1, GripShapes.Cross(DeletePoint(), g));
            return true;
        }

        private void Fill(WorldDraw draw, short color, IEnumerable<Pt[]> shapes)
        {
            foreach (Pt[] shape in shapes) Fill(draw, color, false, shape);
        }

        private void Fill(WorldDraw draw, short color, bool outlined, Pt[] corners)
        {
            draw.SubEntityTraits.Color = color;
            draw.SubEntityTraits.FillType = FillType.FillAlways;
            using (var points = new Point3dCollection())
            {
                foreach (Pt c in corners) points.Add(new Point3d(c.X, c.Y, 0));
                draw.Geometry.Polygon(points);
                draw.SubEntityTraits.FillType = FillType.FillNever;
                if (!outlined || _contour <= 0) return;
                draw.SubEntityTraits.Color = _contour;
                draw.Geometry.Polygon(points);
            }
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
