using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;

namespace Qisland.App.Tests;

// No application, desktop pixels, foreground window or device input. Compare
// WPF's own vector coverage to the exact HRGN selected by the shipping code.
internal static class IslandEdges
{
    [DllImport("gdi32.dll")] private static extern bool PtInRegion(IntPtr r, int x, int y);
    [DllImport("gdi32.dll")] private static extern int GetRgnBox(IntPtr r, out Native.RECT box);
    [DllImport("user32.dll")] private static extern IntPtr CreateWindowExW(int ex, [MarshalAs(UnmanagedType.LPWStr)] string cls,
        IntPtr title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(IntPtr hwnd, IntPtr r);
    [DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr process, int flags);

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    internal static int Run()
    {
        NativeRoundTrip();
        int cases = 0;
        foreach (double s in new[] { 1.0, 1.25, 1.5, 1.75, 2, 2.25, 2.5, 3 })
        {
            Test(s, 240, 10, 200, 36, 18, baseline: true);
            Test(s, 284, 10, 112, 34, 17);
            Test(s, 311, 10, 58, 5, 2.5);
            Test(s, 10, 234, 5, 132, 2.5);
            Test(s, 114, 10, 452, 281, 36);
            Test(s, 114, 10, 452, 185, 32);
            Test(s, 165, 10, 350, 56, 28);
            Test(s, 155.87, -2.352, 368.26, 95.751, 37.625);
            Test(s, 426.775, 11.3, 33.4, 33.4, 16.7);
            Test(s, -17.75, 261.65, 34, 76.7, 17);
        }
        var random = new Random(530);
        for (int i = 0; i < 1400; i++)
        {
            double s = 1 + random.Next(0, 9) * .25;
            double x = 125 + random.NextDouble(), y = -3 + random.NextDouble();
            double w = 10 + random.NextDouble() * 155, h = 4 + random.NextDouble() * 90;
            double r = i % 2 == 0 ? Math.Min(w, h) / 2 : 2 + random.NextDouble() * (Math.Min(w, h) / 2 - 2);
            Test(s, x, y, w, h, r);
        }

        void Test(double s, double x, double y, double w, double h, double r, bool baseline = false)
        {
            int left = (int)Math.Floor(x * s), top = (int)Math.Floor(y * s);
            int right = (int)Math.Ceiling((x + w) * s), bottom = (int)Math.Ceiling((y + h) * s);
            int width = right - left + 4, height = bottom - top + 4;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.PushTransform(new TranslateTransform((2 - left) / s, (2 - top) / s));
                dc.DrawGeometry(Brushes.White, null, new RectangleGeometry(new Rect(x, y, w, h), r, r));
                if (!baseline)
                {
                    double p = 1 / s;
                    dc.DrawGeometry(null, new Pen(Brushes.White, p), new RectangleGeometry(
                        new Rect(x + p / 2, y + p / 2, w - p, h - p), r - p / 2, r - p / 2));
                }
                dc.Pop();
            }
            var image = new RenderTargetBitmap(width, height, 96 * s, 96 * s, PixelFormats.Pbgra32);
            image.Render(visual);
            var pixels = new byte[width * height * 4];
            image.CopyPixels(pixels, width * 4, 0);
            var shape = IslandRegion.Enclose(x * s, y * s, (x + w) * s, (y + h) * s, r * s, r * s);
            var mask = shape.CreateRegion();
            int d = (int)Math.Round(2 * r * s);
            var old = baseline ? Native.CreateRoundRectRgn(left, top, right, bottom, d, d) : IntPtr.Zero;
            try
            {
                Check(mask != IntPtr.Zero && (!baseline || old != IntPtr.Zero), "cannot create HRGN");
                Check(GetRgnBox(mask, out var box) > 1 && box.Left == left && box.Top == top
                    && box.Right == right && box.Bottom == bottom, "physical bounding box");
                int aa = 0, cut = 0, full = 0;
                for (int row = 0; row < height; row++)
                for (int col = 0; col < width; col++)
                {
                    int a = pixels[4 * (row * width + col) + 3];
                    int px = left + col - 2, py = top + row - 2;
                    bool inside = PtInRegion(mask, px, py);
                    if (a > 0 && !inside)
                        throw new InvalidOperationException($"lost alpha {a} at {px},{py} case {cases} scale {s}");
                    if (inside && a == 0)
                    {
                        double dx = Math.Max(0, Math.Abs(px + .5 - (x + w / 2) * s) - (w / 2 - r) * s);
                        double dy = Math.Max(0, Math.Abs(py + .5 - (y + h / 2) * s) - (h / 2 - r) * s);
                        Check(Math.Sqrt(dx * dx + dy * dy) - r * s <= 1, "oversized hit region");
                    }
                    if (!baseline || a == 0) continue;
                    if (a < 255) aa++;
                    if (!PtInRegion(old, px, py)) { if (a < 255) cut++; else full++; }
                }
                if (baseline) Console.WriteLine($"compact {96 * s}dpi: legacy clipped {cut}/{aa} AA, {full} full; now 0.");
                cases++;
            }
            finally { Native.DeleteObject(mask); if (old != IntPtr.Zero) Native.DeleteObject(old); }
        }
        Console.WriteLine($"PASS edge-530: {cases} raster cases, no alpha loss, exterior hit distance <= 1 physical px.");
        return 0;
    }

    private static void NativeRoundTrip()
    {
        // Unshown, process-local STATIC; SetWindowRgn transfers ownership only on success.
        var hwnd = CreateWindowExW(0, "STATIC", 0, 0x80000000u, 0, 0, 1360, 96, 0, 0, 0, 0);
        Check(hwnd != IntPtr.Zero, "invisible test HWND");
        var body = IslandRegion.Enclose(480, 20, 880, 92, 36, 36);
        var bubble = IslandRegion.Enclose(896, 20, 968, 92, 36, 36);
        var read = Native.CreateRectRgn(0, 0, 0, 0);
        try
        {
            Set(body, bubble);
            Check(GetWindowRgn(hwnd, read) == 3 && PtInRegion(read, 680, 55) && PtInRegion(read, 932, 55)
                && !PtInRegion(read, 888, 55) && !PtInRegion(read, 480, 20), "bubble/desktop separation");
            Set(default, null);
            Check(GetWindowRgn(hwnd, read) == 1 && !PtInRegion(read, 680, 55), "hidden window must have empty region");
            Set(body, null);
            Check(GetWindowRgn(hwnd, read) == 3 && PtInRegion(read, 680, 91)
                && PtInRegion(read, 879, 55) && !PtInRegion(read, 932, 55), "body-only bounds");
            using var process = Process.GetCurrentProcess();
            int before = GetGuiResources(process.Handle, 0);
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < 2048; i++) Set(body, i % 2 == 0 ? bubble : null);
            timer.Stop();
            int after = GetGuiResources(process.Handle, 0);
            Console.WriteLine($"Native hidden window: 2048 replacements, {timer.Elapsed.TotalMilliseconds:F1}ms, GDI {before} -> {after}.");
            Check(after <= before + 1, "leaked regions");
        }
        finally { Native.DeleteObject(read); DestroyWindow(hwnd); }

        void Set(IslandRegion shape, IslandRegion? extra)
        {
            var mask = shape.CreateRegion(extra);
            Check(mask != IntPtr.Zero, "region creation failed");
            if (Native.SetWindowRgn(hwnd, mask, false) != 0) return;
            Native.DeleteObject(mask);
            throw new InvalidOperationException("SetWindowRgn failed");
        }
    }
}
