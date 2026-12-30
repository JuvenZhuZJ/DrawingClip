using System;
using System.Linq;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using DrawingClip.Geometry;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using static DrawingClip.Lang;

namespace DrawingClip
{
    /// <summary>
    /// 沒有執行指令時，直接點圖面上的剖面框邊線就進入調整 (含紅色叉叉刪除)。
    /// 框是暫時圖形，AutoCAD 無法選取，因此自行比對游標位置並攔截該次點擊。
    /// 滑鼠事件有四個來源，任一個有效即可：執行緒滑鼠掛鉤、AutoCAD 的 PreTranslateMessage、閒置時檢查左鍵、雙擊事件。
    /// </summary>
    internal static class FrameClick
    {
        private const int LeftDown = 0x0201, LeftUp = 0x0202, LeftDouble = 0x0203;
        private static ClipFrame _hover, _pressed, _clicked;
        private static Document _hoverDocument;
        private static Commands.ScreenPoint _hoverScreen;
        private static IntPtr _hoverWindow;
        private static int _clickedAt;

        // 閒置時檢查左鍵用
        private static ClipFrame _pending, _polled;
        private static bool _wasDown;
        private static Commands.ScreenPoint _downAt;

        // 供 DRAWINGCLIPINFO 找出點選無效的原因
        private static int _moves, _hovers, _hookClicks, _messageClicks, _doubleClicks, _polledClicks, _runs;
        private static string _lastClick = "-", _lastError = "-";

        /// <summary>在目前指令結束後，對指定的剖面框執行另一個指令。</summary>
        /// <param name="cancelFirst">先取消點擊時已開始的框選。</param>
        public static void Run(Document doc, ClipFrame frame, string command, bool cancelFirst = false)
        {
            _runs++;
            _clicked = frame;
            _clickedAt = Environment.TickCount;
            doc.SendStringToExecute((cancelFirst ? "\x03\x03" : "") + "_." + command + " ", true, false, false);
        }

        /// <summary>剛送出的指令還沒開始執行。</summary>
        private static bool Waiting => _clicked != null && unchecked(Environment.TickCount - _clickedAt) < 1000;

        public static ClipFrame TakeClicked()
        {
            ClipFrame frame = _clicked;
            _clicked = _hover = null;
            return frame;
        }

        public static string Report() =>
            $"moves={_moves} hovers={_hovers} hook={(_hook != IntPtr.Zero ? "on" : "off")}/{_hookClicks} messages={_messageClicks} doubleClicks={_doubleClicks} polled={_polledClicks} runs={_runs}"
            + $"\n  last click: {_lastClick}\n  last error: {_lastError}";

        public static void Start()
        {
            CadApp.PreTranslateMessage += OnMessage;
            CadApp.BeginDoubleClick += OnDoubleClick;
            CadApp.Idle += OnIdle;
            _hook = SetWindowsHookEx(7 /* WH_MOUSE */, HookProc, IntPtr.Zero, GetCurrentThreadId());
        }

        public static void Stop()
        {
            CadApp.PreTranslateMessage -= OnMessage;
            CadApp.BeginDoubleClick -= OnDoubleClick;
            CadApp.Idle -= OnIdle;
            _pending = _polled = null;
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }

        // 必須用 PointMonitor：PointFilter 只在指令要求輸入點時才可靠，閒置時不一定觸發
        public static void OnPointMonitor(object sender, PointMonitorEventArgs e)
        {
            ClipFrame hover = null;
            Document doc = null;
            try
            {
                _moves++;
                doc = e.Context.Document;
                ClipSession session = doc == null ? null : ClipRegistry.Get(doc);
                if (session != null && IsIdle()) hover = Hit(doc, EntityGeometry.ToPt(e.Context.RawPoint));
                if (hover != null)
                {
                    _hovers++;
                    _hoverDocument = doc;
                    Commands.GetCursorPos(out _hoverScreen);
                    _hoverWindow = WindowFromPoint(_hoverScreen);
                    e.AppendToolTipText(hover.Paused
                        ? Tr("此處有剖面框，目前暫時完整顯示。點一下，再點眼睛恢復裁剪", "Section frame, currently showing everything: click it, then the eye, to resume cropping")
                        : Tr("剖面框：點一下調整、暫時顯示或刪除", "Section frame: click to adjust, show everything or delete"));
                }
                if (hover != _hover && doc != null) ClipRegistry.Get(doc)?.Highlight(hover);
            }
            catch (System.Exception ex) { _lastError = "monitor: " + ex.Message; }
            _hover = hover;
        }

        private static void OnMessage(object sender, PreTranslateMessageEventArgs e)
        {
            int message = e.Message.message;
            if (message != LeftDown && message != LeftUp && message != LeftDouble) return;
            if (message != LeftUp) _messageClicks++;
            Commands.GetCursorPos(out Commands.ScreenPoint p);
            if (Process(message, e.Message.hwnd, p)) e.Handled = true;
        }

        private static IntPtr OnHook(int code, IntPtr wParam, IntPtr lParam)
        {
            int message = wParam.ToInt32();
            if (code == 0 && (message == LeftDown || message == LeftUp || message == LeftDouble))
            {
                if (message != LeftUp) _hookClicks++;
                var info = (MouseHook)Marshal.PtrToStructure(lParam, typeof(MouseHook));
                if (Process(message, info.Window, info.Point)) return new IntPtr(1);
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private static void OnDoubleClick(object sender, BeginDoubleClickEventArgs e)
        {
            try
            {
                _doubleClicks++;
                Document doc = CadApp.DocumentManager.MdiActiveDocument;
                if (doc == null || ClipRegistry.Get(doc) == null || !IsIdle() || Waiting) return;
                ClipFrame frame = Hit(doc, EntityGeometry.ToPt(e.Location));
                if (frame != null) Run(doc, frame, "DRAWINGCLIPEDIT");
            }
            catch (System.Exception ex) { _lastError = "double-click: " + ex.Message; }
        }

        private static void OnIdle(object sender, EventArgs e)
        {
            try
            {
                bool down = GetKeyState(1 /* VK_LBUTTON */) < 0, was = _wasDown;
                _wasDown = down;
                if (_pending == null && down == was) return;

                Document doc = CadApp.DocumentManager.MdiActiveDocument;
                ClipFrame frame = _pending;
                _pending = null;
                if (frame != null)
                {
                    _polled = null;
                    if (doc != null && ClipRegistry.Frames(doc).Contains(frame) && IsIdle() && !Waiting) Run(doc, frame, "DRAWINGCLIPEDIT");
                    return;
                }

                // 備用：掛鉤沒有認出這次點擊時，在這裡補上
                Commands.GetCursorPos(out Commands.ScreenPoint p);
                if (down)
                {
                    _downAt = p;
                    _polled = _pressed == null && doc != null && !Waiting ? Find(doc, WindowFromPoint(p), p) : null;
                    return;
                }
                frame = _polled;
                _polled = null;
                if (frame == null || doc == null || Waiting || Math.Abs(p.X - _downAt.X) > 5 || Math.Abs(p.Y - _downAt.Y) > 5) return;
                if (!ClipRegistry.Frames(doc).Contains(frame) || !IsIdle()) return;
                _polledClicks++;
                Run(doc, frame, "DRAWINGCLIPEDIT", cancelFirst: true);
            }
            catch (System.Exception ex) { _lastError = "idle: " + ex.Message; }
        }

        /// <summary>按下時認定剖面框，放開時才執行，避免調整一開始就收到放開的動作。傳回 true 表示攔截。</summary>
        private static bool Process(int message, IntPtr window, Commands.ScreenPoint screen)
        {
            try
            {
                Document doc = CadApp.DocumentManager.MdiActiveDocument;
                if (message == LeftUp)
                {
                    ClipFrame frame = _pressed;
                    _pressed = null;
                    if (frame == null) return false;
                    // 不先送取消字元 (^C)：它可能連剛開始的調整一併取消
                    // 在掛鉤內直接送指令，AutoCAD 可能要等下一個輸入才處理，因此改在閒置時送出並喚醒訊息迴圈
                    _pending = frame;
                    PostMessage(CadApp.MainWindow.Handle, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);
                    return true;
                }

                _pressed = null;
                if (doc != null) _pressed = Find(doc, window, screen);
                return _pressed != null;
            }
            catch (System.Exception ex)
            {
                _lastError = "click: " + ex.Message;
                return false;
            }
        }

        private static bool IsIdle() => Convert.ToInt32(CadApp.GetSystemVariable("CMDACTIVE")) == 0;

        private static ClipFrame Hit(Document doc, Pt p)
        {
            ClipFrame nearest = ClipRegistry.Frames(doc).OrderBy(f => f.Band.DistanceToEdge(p)).FirstOrDefault();
            return nearest != null && nearest.Band.DistanceToEdge(p) <= RangeFrame.ViewHeight() * 0.01 ? nearest : null;
        }

        /// <summary>游標仍在先前記下的位置時才採用，避免攔到功能區或其他視窗的點擊。</summary>
        private static ClipFrame Hovered(Document doc, Commands.ScreenPoint now) =>
            doc == _hoverDocument && Math.Abs(now.X - _hoverScreen.X) <= 5 && Math.Abs(now.Y - _hoverScreen.Y) <= 5 ? _hover : null;

        /// <summary>點擊處的剖面框；不是圖面上的點擊，或正在執行指令時傳回 null。</summary>
        private static ClipFrame Find(Document doc, IntPtr window, Commands.ScreenPoint screen)
        {
            if (ClipRegistry.Get(doc) == null) return null;
            // 掛鉤會收到整個執行緒的點擊，包括對話框和功能區。必須先確認點在圖面上，才能呼叫 AutoCAD 的視圖功能：
            // 開新圖檔的對話框開啟時讀取視圖，會讓 AutoCAD 直接當掉，無法以 catch 攔下。
            if (!IsWindowEnabled(CadApp.MainWindow.Handle)) return null;
            bool child = IsChild(doc.Window.Handle, window);
            if (!child && window != _hoverWindow) return null;
            if (!IsIdle())
            {
                _lastClick = "not idle";
                return null;
            }
            string detail = "";
            double distance = -1;
            ClipFrame frame = (child ? Locate(doc, window, screen, out distance, out detail) : null) ?? Hovered(doc, screen);
            _lastClick = $"frame={(frame != null ? "yes" : "no")} hover={_hover != null} child={child} distance={distance:0.###} view={RangeFrame.ViewHeight():0.###} {detail}";
            return frame;
        }

        /// <summary>游標處的剖面框。window 必須在 doc 的圖面視窗內。</summary>
        private static ClipFrame Locate(Document doc, IntPtr window, Commands.ScreenPoint point, out double distance, out string detail)
        {
            distance = -1;
            if (!GetClientRect(window, out Rect r) || !ScreenToClient(window, ref point)) { detail = "no window"; return null; }
            using (ViewTableRecord view = doc.Editor.GetCurrentView())
            {
                detail = $"client={r.Right}x{r.Bottom} at {point.X},{point.Y} viewSize={view.Width:0.###}x{view.Height:0.###}";
                if (!view.ViewDirection.IsCodirectionalTo(Vector3d.ZAxis) || view.PerspectiveEnabled) return null;
                if (ViewMap.TryToWorld(point.X, point.Y, r.Right, r.Bottom,
                    new Pt(view.CenterPoint.X, view.CenterPoint.Y), view.Width, view.Height,
                    EntityGeometry.ToPt(view.Target), view.ViewTwist, out Pt world))
                {
                    distance = ClipRegistry.Frames(doc).Min(f => f.Band.DistanceToEdge(world));
                    if (Hit(doc, world) is ClipFrame hit) return hit;
                }
            }
            // 視窗與視圖不符 (例如分割視埠) 時，由 AutoCAD 換算
            Pt p = EntityGeometry.ToPt(doc.Editor.PointToWorld(new System.Drawing.Point(point.X, point.Y)));
            detail += $" autocad={ClipRegistry.Frames(doc).Min(f => f.Band.DistanceToEdge(p)):0.###}";
            return Hit(doc, p);
        }

        private delegate IntPtr HookCallback(int code, IntPtr wParam, IntPtr lParam);
        private static readonly HookCallback HookProc = OnHook; // 必須保留參考，否則會被回收
        private static IntPtr _hook;

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseHook { public Commands.ScreenPoint Point; public IntPtr Window; public uint HitTest; public IntPtr Extra; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        private static extern IntPtr SetWindowsHookEx(int type, HookCallback callback, IntPtr module, uint thread);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr window, out Rect rect);

        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr window, ref Commands.ScreenPoint point);

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int key);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr window);

        [DllImport("user32.dll")]
        internal static extern IntPtr WindowFromPoint(Commands.ScreenPoint point);

        [DllImport("user32.dll")]
        internal static extern bool ClientToScreen(IntPtr window, ref Commands.ScreenPoint point);

        [DllImport("user32.dll")]
        internal static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern bool IsChild(IntPtr parent, IntPtr window);
    }
}
