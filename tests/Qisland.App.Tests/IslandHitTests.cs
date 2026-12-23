using System.Windows;
using System.Windows.Media;
using Qisland.Core;

namespace Qisland.App.Tests;

// 真实几何命中：圆角胶囊 / 气泡 / 悬停容差。纯几何，不碰桌面、鼠标或窗口。
// 只验证 IslandHit 的判定；窗口侧换算是同一份坐标（窗口内 DIP），由真机探针覆盖四角、遮蔽、气泡、侧边与 DPI。
internal static class IslandHitTests
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    internal static int Run()
    {
        int cases = 0;

        // 1) 四角圆弧：idle / compact / expanded 半径，沿 45° 对角线内外各几个距离
        foreach (var (w, h, r) in new[] { (132.0, 34.0, 17.0), (216.0, 36.0, 18.0), (452.0, 158.0, 30.0), (452.0, 44.0, 22.0), (30.0, 30.0, 15.0) })
        {
            const double left = 114, top = 10;
            // 圆心在 (left + r, top + r)；45° 方向上离圆心的距离 d：d < r 在内，d > r 在外
            foreach (var (cx, cy, sx, sy) in new[]
                     {
                         (left + r, top + r, -1, -1), (left + w - r, top + r, 1, -1),
                         (left + r, top + h - r, -1, 1), (left + w - r, top + h - r, 1, 1),
                     })
            {
                foreach (double d in new[] { r - 6, r - 1, r - 0.2, r + 0.2, r + 1, r + 6, r + 16 })
                {
                    double x = cx + sx * d / Math.Sqrt(2), y = cy + sy * d / Math.Sqrt(2);
                    bool inside = IslandHit.InRoundedRect(x, y, left, top, w, h, r);
                    Check(inside == (d < r), $"corner ({cx:0},{cy:0}) d={d:0.0} w={w} h={h} r={r} expected {d < r}");
                    cases++;
                }
            }
            // 外接矩形四角（离圆弧最远的透明角）一定在外
            foreach (var (x, y) in new[] { (left + 0.5, top + 0.5), (left + w - 0.5, top + 0.5), (left + 0.5, top + h - 0.5), (left + w - 0.5, top + h - 0.5) })
            {
                Check(!IslandHit.InRoundedRect(x, y, left, top, w, h, r), $"bbox corner ({x},{y}) must be transparent for w={w} h={h} r={r}");
                cases++;
            }
            // 四条直边外侧 / 内侧
            Check(IslandHit.InRoundedRect(left + w / 2, top + 0.1, left, top, w, h, r), "top edge inside");
            Check(!IslandHit.InRoundedRect(left + w / 2, top - 0.1, left, top, w, h, r), "top edge outside");
            Check(IslandHit.InRoundedRect(left + w / 2, top + h - 0.1, left, top, w, h, r), "bottom edge inside");
            Check(!IslandHit.InRoundedRect(left + w / 2, top + h + 0.1, left, top, w, h, r), "bottom edge outside");
            Check(IslandHit.InRoundedRect(left + 0.1, top + h / 2, left, top, w, h, r), "left edge inside");
            Check(!IslandHit.InRoundedRect(left - 0.1, top + h / 2, left, top, w, h, r), "left edge outside");
            Check(IslandHit.InRoundedRect(left + w - 0.1, top + h / 2, left, top, w, h, r), "right edge inside");
            Check(!IslandHit.InRoundedRect(left + w + 0.1, top + h / 2, left, top, w, h, r), "right edge outside");
            cases += 8;
        }

        // 2) 圆角半径按短边夹紧：h=34, r=30 时等同半圆端（胶囊）
        foreach (double d in new[] { 16.9, 17.1, 22.0 })
        {
            double x = 114 + 17 - d / Math.Sqrt(2), y = 10 + 17 - d / Math.Sqrt(2);
            Check(IslandHit.InRoundedRect(x, y, 114, 10, 132, 34, 30) == (d < 17), $"radius clamp d={d}");
            cases++;
        }

        // 3) 悬停容差：允许在真实形体半径外扩 slop（只给胀大/悬停展开），slop 之外不触发
        Check(IslandHit.InHoverRoundedRect(114 - 3, 10 + 17, 114, 10, 132, 34, 17, 6), "hover slop 3 inside");
        Check(!IslandHit.InHoverRoundedRect(114 - 7, 10 + 17, 114, 10, 132, 34, 17, 6), "hover slop 7 outside");
        // 圆角对角：真实边界外 2 DIP，在 6 DIP 容差里（悬停够得着），但点击命中必须仍是 false
        {
            double cx = 114 + 30, cy = 10 + 30;
            double d = 30 + 2;
            double x = cx - d / Math.Sqrt(2), y = cy - d / Math.Sqrt(2);
            Check(!IslandHit.InRoundedRect(x, y, 114, 10, 452, 158, 30), "2 DIP outside arc is not a click hit");
            Check(IslandHit.InHoverRoundedRect(x, y, 114, 10, 452, 158, 30, 6), "2 DIP outside arc is within hover slop");
            cases += 2;
        }

        // 4) 气泡圆形
        Check(IslandHit.InCircle(80, 27, 80, 27, 18), "bubble center");
        Check(IslandHit.InCircle(80 + 17.9, 27, 80, 27, 18), "bubble inside rim");
        Check(!IslandHit.InCircle(80 + 18.1, 27, 80, 27, 18), "bubble outside rim");
        Check(!IslandHit.InCircle(80 + 12.8, 27 - 12.8, 80, 27, 18), "bubble bbox corner outside");
        Check(!IslandHit.InCircle(0, 0, 0, 0, 0), "zero radius bubble hidden");
        cases += 5;

        // 5) 退化尺寸（首次 ApplyFrame 前 / 气泡缩放为 0）不算命中
        Check(!IslandHit.InRoundedRect(10, 10, 0, 0, 0, 0, 0), "empty pill rect");
        Check(!IslandHit.InRoundedRect(10, 10, 10, 10, 0.4, 34, 17), "sub-pixel width pill not hittable");
        cases += 2;

        // 6) 和渲染用的 WPF RectangleGeometry 对照（同一圆角矩形，抽点验证边界一致，容差 0.05 DIP）
        var random = new Random(550);
        foreach (var (w, h, r) in new[] { (132.0, 34.0, 17.0), (452.0, 158.0, 30.0), (216.0, 36.0, 18.0), (350.0, 56.0, 28.0) })
        {
            var geo = new RectangleGeometry(new Rect(114, 10, w, h), r, r);
            for (int i = 0; i < 400; i++)
            {
                double x = 114 - 4 + random.NextDouble() * (w + 8), y = 10 - 4 + random.NextDouble() * (h + 8);
                bool analytic = IslandHit.InRoundedRect(x, y, 114, 10, w, h, r);
                bool wpf = geo.FillContains(new System.Windows.Point(x, y), 0.001, ToleranceType.Absolute);
                // 圆弧被 WPF 折线化后边界有极小的偏差：只有贴着边界 0.08 DIP 内的点允许不一致
                Check(wpf == analytic || Math.Abs(DistanceToRoundedBoundary(x, y, 114, 10, w, h, r)) < 0.08,
                    $"WPF geometry mismatch at ({x:0.00},{y:0.00}) w={w} h={h} r={r} analytic={analytic} wpf={wpf}");
                cases++;
            }
        }

        Console.WriteLine($"PASS  Island hit geometry: {cases} checks");
        return 0;
    }

    // 近似到圆角矩形边界的距离（只用于容忍 WPF 对圆弧的折线化误差）
    private static double DistanceToRoundedBoundary(double x, double y, double left, double top, double w, double h, double r)
    {
        double cx = Math.Clamp(x, left + r, left + w - r), cy = Math.Clamp(y, top + r, top + h - r);
        double dCorner = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - r;
        double dBox = Math.Min(Math.Min(x - left, left + w - x), Math.Min(y - top, top + h - y));
        bool inCorner = (x < left + r || x > left + w - r) && (y < top + r || y > top + h - r);
        return inCorner ? dCorner : dBox;
    }
}