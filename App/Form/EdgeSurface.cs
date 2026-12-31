// Licensed under the MIT license.
using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MouseWithoutBorders;

// Owned by the overlay on its UI thread. GDI+ and UpdateLayeredWindow
// share the same premultiplied BGRA storage throughout the surface's life.
internal sealed class EdgeSurface : IDisposable
{
    private IntPtr dc, dib, previous;
    internal Size Size { get; }
    internal Bitmap Pixels { get; }
    internal Graphics Graphics { get; }

    internal EdgeSurface(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) throw new ArgumentOutOfRangeException(nameof(size));
        int stride = checked(size.Width * 4);
        Size = size;
        var info = new BitmapInfo
        {
            Size = 40, Width = size.Width, Height = -size.Height, // top down
            Planes = 1, BitCount = 32, ImageSize = checked((uint)(stride * size.Height)),
        };
        dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) throw new Win32Exception();
        try
        {
            dib = CreateDIBSection(dc, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero) throw new Win32Exception();
            previous = SelectObject(dc, dib);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) throw new Win32Exception();
            Pixels = new Bitmap(size.Width, size.Height, stride, PixelFormat.Format32bppPArgb, bits);
            Graphics = System.Drawing.Graphics.FromImage(Pixels);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void Present(IntPtr handle, Rectangle region)
    {
        ObjectDisposedException.ThrowIf(dc == IntPtr.Zero, this);
        var size = region.Size;
        if (size.Width <= 0 || size.Height <= 0 || size.Width > Size.Width || size.Height > Size.Height)
            throw new ArgumentOutOfRangeException(nameof(region));
        var destination = region.Location;
        Graphics.Flush(FlushIntention.Sync);
        var origin = Point.Empty;
        var blend = new Blend { Alpha = 255, Format = 1 }; // AC_SRC_ALPHA
        if (!UpdateLayeredWindow(handle, IntPtr.Zero, ref destination, ref size, dc, ref origin, 0, ref blend, 2))
            throw new Win32Exception();
    }

    public void Dispose()
    {
        if (dc == IntPtr.Zero) return;
        // Both wrappers borrow the DIB's memory. Release them before
        // deselecting and deleting the native bitmap.
        try { Graphics?.Dispose(); }
        finally
        {
            try { Pixels?.Dispose(); }
            finally
            {
                if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(dc, previous);
                DeleteDC(dc);
                dc = IntPtr.Zero;
                if (dib != IntPtr.Zero) DeleteObject(dib);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blend { internal byte Op, Flags, Alpha, Format; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        internal uint Size;
        internal int Width, Height;
        internal ushort Planes, BitCount;
        internal uint Compression, ImageSize;
        internal int XPels, YPels;
        internal uint ColorsUsed, ColorsImportant;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr destinationDc, ref Point destination,
        ref Size size, IntPtr sourceDc, ref Point source, uint key, ref Blend blend, uint flags);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
}
