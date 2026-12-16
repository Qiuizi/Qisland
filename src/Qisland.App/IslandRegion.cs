using System.Runtime.InteropServices;

namespace Qisland.App;

/// <summary>
/// Physical-pixel envelope for SetWindowRgn. This is a visibility clip too,
/// not just a hit test: leave the actual antialiasing to WPF / composition.
/// </summary>
internal readonly record struct IslandRegion(double X0, double Y0, double X1, double Y1, double Rx, double Ry)
{
    // Round outwards on an eighth-pixel grid. Keeps the mask cache stable at
    // rest without moving the silhouette by whole pixels during spring motion.
    private static double Down(double v) => Math.Floor(v * 8) / 8;

    public static IslandRegion Enclose(double left, double top, double right, double bottom, double rx, double ry) =>
        new(Down(left), Down(top), -Down(-right), -Down(-bottom), Down(rx), Down(ry));

    public int Bottom => (int)Math.Ceiling(Y1);

    [ThreadStatic] private static int[]? _buffer;

    public IntPtr CreateRegion(IslandRegion? bubble = null)
    {
        var body = CreateSingle();
        if (body == IntPtr.Zero || bubble is not { } shape) return body;
        var other = shape.CreateSingle();
        if (other != IntPtr.Zero)
        {
            var result = Native.CombineRgn(body, body, other, 2); // RGN_OR
            Native.DeleteObject(other);
            if (result != 0) return body;
        }
        Native.DeleteObject(body);
        return IntPtr.Zero;
    }

    private IntPtr CreateSingle()
    {
        int left = (int)Math.Floor(X0), right = (int)Math.Ceiling(X1);
        int top = (int)Math.Floor(Y0), bottom = Bottom;
        if (Rx <= 0 || Ry <= 0) return Native.CreateRectRgn(left, top, right, bottom);

        // RGNDATAHEADER followed by sorted, disjoint RECTs. Reuse the storage
        // across frames; ExtCreateRegion copies it before returning.
        double cy0 = Y0 + Ry, cy1 = Y1 - Ry;
        int middleTop = (int)Math.Floor(cy0), middleBottom = (int)Math.Ceiling(cy1);
        int count = middleTop - top + bottom - middleBottom + (middleTop < middleBottom ? 1 : 0);
        int length = 8 + 4 * count;
        if (_buffer == null || _buffer.Length < length) _buffer = new int[Math.Max(512, 2 * length)];
        var rows = _buffer;
        rows[0] = 32; rows[1] = 1; rows[2] = count; rows[3] = count * 16;
        rows[4] = left; rows[5] = top; rows[6] = right; rows[7] = bottom;

        // Widest cross section of the arc touching each pixel row. Account
        // for rasterizer subpixel precision at curves, never grow the box.
        const double guard = 1d / 16;
        double inv = 1 / (Ry + guard);
        int p = 8;
        for (int y = top; y < bottom; )
        {
            if (y == middleTop && y < middleBottom)
            {
                rows[p++] = left; rows[p++] = y; rows[p++] = right; rows[p++] = middleBottom;
                y = middleBottom;
                continue;
            }
            double dy = (y < middleTop ? cy0 - y - 1 : y - cy1) * inv;
            double inset = Math.Max(0, Rx - (Rx + guard) * Math.Sqrt(1 - dy * dy));
            rows[p++] = (int)Math.Floor(X0 + inset); rows[p++] = y;
            rows[p++] = (int)Math.Ceiling(X1 - inset); rows[p++] = y + 1;
            y++;
        }
        return ExtCreateRegion(IntPtr.Zero, (uint)(length * sizeof(int)), rows);
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr ExtCreateRegion(IntPtr transform, uint byteCount, [In] int[] data);
}
