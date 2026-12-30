using System;

namespace DrawingClip.Geometry
{
    internal static class ViewMap
    {
        /// <summary>視窗內像素位置換算為世界座標 (俯視)。視窗與視圖比例不符時傳回 false，代表不是單一繪圖視窗。</summary>
        /// <param name="center">視圖中心，相對於 target 的顯示座標。</param>
        public static bool TryToWorld(double x, double y, double pixelWidth, double pixelHeight,
            Pt center, double width, double height, Pt target, double twist, out Pt world)
        {
            world = default(Pt);
            if (pixelWidth < 1 || pixelHeight < 1 || width <= 0 || height <= 0) return false;
            if (Math.Abs(pixelWidth / pixelHeight * height / width - 1) > 0.03) return false;

            double u = center.X + (x / pixelWidth - 0.5) * width, v = center.Y + (0.5 - y / pixelHeight) * height;
            double cos = Math.Cos(twist), sin = Math.Sin(twist);
            world = new Pt(target.X + u * cos + v * sin, target.Y - u * sin + v * cos);
            return true;
        }
    }
}
