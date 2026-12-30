using System;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using DrawingClip.Geometry;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace DrawingClip
{
    /// <summary>
    /// 沒有執行指令時，直接點圖面上的剖面框邊線就進入調整 (含紅色叉叉刪除)。
    /// 框是暫時圖形，AutoCAD 無法選取，因此自行比對游標位置並攔截該次點擊。
    /// </summary>
    internal static class FrameClick
    {
        private const int LeftDown = 0x0201, LeftUp = 0x0202;
        private static ClipFrame _hover, _clicked;
        private static Document _hoverDocument;
        private static Commands.ScreenPoint _hoverScreen;
        private static bool _swallowUp;

        public static ClipFrame TakeClicked()
        {
            ClipFrame frame = _clicked;
            _clicked = _hover = null;
            return frame;
        }

        public static void OnPointFilter(object sender, PointFilterEventArgs e)
        {
            try
            {
                _hover = null;
                Document doc = e.Context.Document;
                if (doc == null || !doc.Editor.IsQuiescent) return;
                Pt p = EntityGeometry.ToPt(e.Context.RawPoint);
                ClipFrame nearest = ClipRegistry.Frames(doc).OrderBy(f => f.Band.DistanceToEdge(p)).FirstOrDefault();
                if (nearest == null || nearest.Band.DistanceToEdge(p) > RangeFrame.ViewHeight() * 0.008) return;

                _hover = nearest;
                _hoverDocument = doc;
                Commands.GetCursorPos(out _hoverScreen);
                e.Result.ToolTipText = "剖面框：點一下調整或刪除";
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
                if (message != LeftDown || _hover == null) return;
                _swallowUp = false;

                // 游標必須仍在剛才比對的位置，避免攔到功能區或其他視窗的點擊
                Commands.GetCursorPos(out Commands.ScreenPoint now);
                Document doc = CadApp.DocumentManager.MdiActiveDocument;
                if (doc == null || doc != _hoverDocument || !doc.Editor.IsQuiescent
                    || Math.Abs(now.X - _hoverScreen.X) > 3 || Math.Abs(now.Y - _hoverScreen.Y) > 3) return;

                _clicked = _hover;
                _hover = null;
                _swallowUp = true;
                e.Handled = true;
                doc.SendStringToExecute("_.DRAWINGCLIPEDIT ", true, false, false);
            }
            catch (System.Exception) { _hover = null; }
        }
    }
}
