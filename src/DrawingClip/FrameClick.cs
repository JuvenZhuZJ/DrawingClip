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
    /// 滑鼠事件有三個來源，任一個有效即可：執行緒滑鼠掛鉤、AutoCAD 的 PreTranslateMessage、雙擊事件。
    /// </summary>
    internal static class FrameClick
    {
        private const int LeftDown = 0x0201, LeftUp = 0x0202, LeftDouble = 0x0203;
        private static ClipFrame _hover, _pressed, _clicked;
        private static Document _hoverDocument;
        private static Commands.ScreenPoint _hoverScreen;

        // 供 DRAWINGCLIPINFO 找出點選無效的原因
        private static int _moves, _hovers, _hookClicks, _messageClicks, _doubleClicks;
        private static string _lastClick = "-", _lastError = "-";

        /// <summary>在目前指令結束後，對指定的剖面框執行另一個指令。</summary>
        public static void Run(Document doc, ClipFrame frame, string command)
        {
            _clicked = frame;
            doc.SendStringToExecute("_." + command + " ", true, false, false);
        }

        public static ClipFrame TakeClicked()
        {
            ClipFrame frame = _clicked;
            _clicked = _hover = null;
            return frame;
        }

        public static string Report() =>
            $"moves={_moves} hovers={_hovers} hook={(_hook != IntPtr.Zero ? "on" : "off")}/{_hookClicks} messages={_messageClicks} doubleClicks={_doubleClicks}"
            + $"\n  last click: {_lastClick}\n  last error: {_lastError}";

        public static void Start()
        {
            CadApp.PreTranslateMessage += OnMessage;
            CadApp.BeginDoubleClick += OnDoubleClick;
            _hook = SetWindowsHookEx(7 /* WH_MOUSE */, HookProc, IntPtr.Zero, GetCurrentThreadId());
        }

        public static void Stop()
        {
            CadApp.PreTranslateMessage -= OnMessage;
            CadApp.BeginDoubleClick -= OnDoubleClick;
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
                if (hover != null && session.Paused)
                {
                    // 只提示，不攔截點選，以免妨礙選取物件
                    e.AppendToolTipText(Tr("此處有剖面框，目前暫時顯示完整圖形。按「暫時顯示」恢復裁剪。", "There is a section frame here, currently showing everything. Click Show All to resume cropping."));
                    hover = null;
                }
                if (hover != null)
                {
                    _hovers++;
                    _hoverDocument = doc;
                    Commands.GetCursorPos(out _hoverScreen);
                    e.AppendToolTipText(Tr("剖面框：點一下調整或刪除", "Section frame: click to adjust or delete"));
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
                if (doc == null || ClipRegistry.Get(doc)?.Paused != false || !IsIdle() || _clicked != null) return;
                ClipFrame frame = Hit(doc, EntityGeometry.ToPt(e.Location));
                if (frame != null) Run(doc, frame, "DRAWINGCLIPEDIT");
            }
            catch (System.Exception ex) { _lastError = "double-click: " + ex.Message; }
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
                    if (doc != null) Run(doc, frame, "DRAWINGCLIPEDIT");
                    return true;
                }

                _pressed = null;
                if (doc == null || ClipRegistry.Get(doc) == null) return false;
                bool idle = IsIdle(), located = TryLocate(doc, window, screen, out Pt p, out string detail);
                if (idle && !ClipRegistry.Get(doc).Paused) _pressed = (located ? Hit(doc, p) : null) ?? Hovered(doc, screen);
                double distance = located ? ClipRegistry.Frames(doc).Min(f => f.Band.DistanceToEdge(p)) : -1;
                _lastClick = $"frame={(_pressed != null ? "yes" : "no")} idle={idle} hover={_hover != null} located={located} distance={distance:0.###} view={RangeFrame.ViewHeight():0.###} {detail}";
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

        private static bool TryLocate(Document doc, IntPtr window, Commands.ScreenPoint point, out Pt world, out string detail)
        {
            world = default(Pt);
            bool child = IsChild(doc.Window.Handle, window);
            if (!GetClientRect(window, out Rect r) || !ScreenToClient(window, ref point)) { detail = "no window"; return false; }
            using (ViewTableRecord view = doc.Editor.GetCurrentView())
            {
                detail = $"child={child} client={r.Right}x{r.Bottom} at {point.X},{point.Y} viewSize={view.Width:0.###}x{view.Height:0.###}";
                if (!child || !view.ViewDirection.IsCodirectionalTo(Vector3d.ZAxis) || view.PerspectiveEnabled) return false;
                return ViewMap.TryToWorld(point.X, point.Y, r.Right, r.Bottom,
                    new Pt(view.CenterPoint.X, view.CenterPoint.Y), view.Width, view.Height,
                    EntityGeometry.ToPt(view.Target), view.ViewTwist, out world);
            }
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
        private static extern bool IsChild(IntPtr parent, IntPtr window);
    }
}
