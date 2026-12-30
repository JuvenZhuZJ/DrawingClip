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
    /// 位置有兩個來源：點擊當下由視圖換算；換算不適用時 (例如多個視埠) 採用游標移動時記下的框。
    /// </summary>
    internal static class FrameClick
    {
        private const int LeftDown = 0x0201, LeftUp = 0x0202;
        private static ClipFrame _hover, _clicked;
        private static Document _hoverDocument;
        private static Commands.ScreenPoint _hoverScreen;
        private static bool _swallowUp;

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

        // 必須用 PointMonitor：PointFilter 只在指令要求輸入點時才可靠，閒置時不一定觸發
        public static void OnPointMonitor(object sender, PointMonitorEventArgs e)
        {
            try
            {
                _hover = null;
                Document doc = e.Context.Document;
                if (doc == null || ClipRegistry.Get(doc)?.Paused != false || !IsIdle()) return;
                _hover = Hit(doc, EntityGeometry.ToPt(e.Context.RawPoint));
                if (_hover == null) return;
                _hoverDocument = doc;
                Commands.GetCursorPos(out _hoverScreen);
                e.AppendToolTipText(Tr("剖面框：點一下調整或刪除", "Section frame: click to adjust or delete"));
            }
            catch (System.Exception) { _hover = null; }
        }

        public static void OnMessage(object sender, PreTranslateMessageEventArgs e)
        {
            try
            {
                int message = e.Message.message;
                if (message == LeftUp && _swallowUp)
                {
                    _swallowUp = false;
                    e.Handled = true;
                    return;
                }
                if (message != LeftDown) return;
                _swallowUp = false;

                Document doc = CadApp.DocumentManager.MdiActiveDocument;
                if (doc == null || ClipRegistry.Get(doc)?.Paused != false || !IsIdle()) return;
                ClipFrame frame = TryLocate(doc, e.Message.hwnd, e.Message.lParam, out Pt p) ? Hit(doc, p) : Hovered(doc);
                if (frame == null) return;

                _hover = null;
                _swallowUp = true;
                e.Handled = true;
                // 不先送取消字元 (^C)：它可能連剛開始的調整一併取消
                Run(doc, frame, "DRAWINGCLIPEDIT");
            }
            catch (System.Exception) { _hover = null; }
        }

        private static bool IsIdle() => Convert.ToInt32(CadApp.GetSystemVariable("CMDACTIVE")) == 0;

        private static ClipFrame Hit(Document doc, Pt p)
        {
            ClipFrame nearest = ClipRegistry.Frames(doc).OrderBy(f => f.Band.DistanceToEdge(p)).FirstOrDefault();
            return nearest != null && nearest.Band.DistanceToEdge(p) <= RangeFrame.ViewHeight() * 0.01 ? nearest : null;
        }

        /// <summary>游標仍在先前記下的位置時才採用，避免攔到功能區或其他視窗的點擊。</summary>
        private static ClipFrame Hovered(Document doc)
        {
            Commands.GetCursorPos(out Commands.ScreenPoint now);
            return doc == _hoverDocument && Math.Abs(now.X - _hoverScreen.X) <= 5 && Math.Abs(now.Y - _hoverScreen.Y) <= 5
                ? _hover : null;
        }

        private static bool TryLocate(Document doc, IntPtr window, IntPtr position, out Pt world)
        {
            world = default(Pt);
            if (!IsChild(doc.Window.Handle, window) || !GetClientRect(window, out Rect r)) return false;
            long packed = position.ToInt64();
            using (ViewTableRecord view = doc.Editor.GetCurrentView())
            {
                if (!view.ViewDirection.IsCodirectionalTo(Vector3d.ZAxis) || view.PerspectiveEnabled) return false;
                return ViewMap.TryToWorld((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF), r.Right, r.Bottom,
                    new Pt(view.CenterPoint.X, view.CenterPoint.Y), view.Width, view.Height,
                    EntityGeometry.ToPt(view.Target), view.ViewTwist, out world);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr window, out Rect rect);

        [DllImport("user32.dll")]
        private static extern bool IsChild(IntPtr parent, IntPtr window);
    }
}
