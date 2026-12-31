// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.ComponentModel;
using System.Linq;
using System.IO;
using MouseWithoutBorders.Core;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace MouseWithoutBorders;

internal static class DragPreviewSelection
{
    internal static TransferPreviewItem[] Representatives(TransferPreviewItem[] items)
    {
        var types = items.OrderByDescending(p => p.IsDirectory)
            .GroupBy(p => p.IsDirectory ? "folder" : "file:" + Path.GetExtension(p.Name), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First()).Take(3).ToArray();
        return types.Length == 1 ? Enumerable.Repeat(types[0], Math.Min(3, items.Length)).ToArray() : types;
    }
}

internal static class DragPreviewRendering
{
    internal const int Width = 208, Height = 158;
    private const string Hint = "Right-click to cancel";

    internal static Size SizeAt(int dpi)
    {
        double scale = Math.Clamp(dpi, 96, 768) / 96.0;
        return new Size((int)Math.Ceiling(Width * scale), (int)Math.Ceiling(Height * scale));
    }

    // Fit the actual font, preserving the extension and as much of both ends
    // as possible. Only shorten the displayed name. Do not split text elements.
    internal static string FitName(string name, Func<string, bool> fits)
    {
        if (fits(name)) return name;
        var starts = System.Globalization.StringInfo.ParseCombiningCharacters(name);
        string Shorten(int keep)
        {
            int tail = (keep + 1) / 2;
            return name[..starts[keep - tail]] + "…" + name[starts[starts.Length - tail]..];
        }
        int lo = 0, hi = starts.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (fits(Shorten(mid))) lo = mid;
            else hi = mid - 1;
        }
        return lo == 0 ? "…" : Shorten(lo);
    }

    internal static Bitmap Draw(Image icon, string caption, int count, int dpi)
        => Draw(Enumerable.Repeat(icon, Math.Clamp(count, 1, 3)).ToArray(), caption, count, dpi);

    internal static Bitmap Draw(Image[] icons, string caption, int count, int dpi)
    {
        float scale = Math.Clamp(dpi, 96, 768) / 96f;
        var size = SizeAt(dpi);
        var frame = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        try
        {
            using var g = Graphics.FromImage(frame);
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.ScaleTransform(scale, scale);
            using var title = new Font("Segoe UI Semibold", 13, GraphicsUnit.Pixel);
            using var hint = new Font("Segoe UI", 12, GraphicsUnit.Pixel);
            using var format = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
            };
            using var light = new SolidBrush(Color.FromArgb(213, 232, 246));
            using var paper = new SolidBrush(Color.FromArgb(242, 19, 37, 52));
            using var blue = new SolidBrush(Color.FromArgb(21, 108, 205));
            using var outline = new Pen(Color.White, 1.6f);
            using var dim = new SolidBrush(Color.FromArgb(22, 4, 17, 32));

            // Keep the real icon pixels on small and legacy associations. Place
            // the badge against the artwork, even on a high-DPI screen.
            var art = icons.Take(3).Where(i => i != null).ToArray();
            float span = art.Length == 0 ? 0 : Math.Min(80, art.Max(i => Math.Max(i.Width, i.Height)) / scale);
            float offset = art.Length == 2 ? .16f : .31f;
            float center = 94 - span / 2;
            float badgeX = 104, badgeY = 81;
            if (art.Length > 0)
            {
                float pad = span * (art.Length == 1 ? .65f : .95f);
                using var shade = new GraphicsPath();
                shade.AddEllipse(104 - pad, center - span * .53f, 2 * pad, span * 1.28f);
                using var shadow = new PathGradientBrush(shade)
                {
                    CenterColor = Color.FromArgb(103, 9, 24, 43), SurroundColors = new[] { Color.Transparent },
                };
                g.FillPath(shadow, shade);
                using var attributes = new ImageAttributes();
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                attributes.SetColorMatrix(new ColorMatrix { Matrix33 = .95f });
                for (int i = art.Length - 1; i >= 0; --i)
                {
                    var icon = art[i];
                    float side = art.Length == 1 ? 0 : art.Length == 2 ? (i == 0 ? -1 : 1) : i == 0 ? 0 : i == 1 ? 1 : -1;
                    float limit = i == 0 ? 80 : 73;
                    float ratio = Math.Min(1 / scale, limit / Math.Max(icon.Width, icon.Height));
                    float w = icon.Width * ratio, h = icon.Height * ratio;
                    var state = g.Save();
                    g.TranslateTransform(104 + side * span * offset, center);
                    g.RotateTransform(side * (art.Length == 2 ? 9 : 13));
                    PointF[] corners = { new(-w / 2, -h / 2), new(w / 2, -h / 2), new(-w / 2, h / 2) };
                    g.DrawImage(icon, corners, new RectangleF(0, 0, icon.Width, icon.Height), GraphicsUnit.Pixel, attributes);
                    g.Restore(state);
                    if (i == 0)
                    {
                        badgeX += Math.Max(8, w * .45f);
                        badgeY = Math.Min(84, center + h * .36f);
                    }
                }
            }

            float badgeWidth = count >= 100 ? 36 : count >= 10 ? 29 : 26;
            using (var badge = Rounded(badgeX - badgeWidth / 2, badgeY - 13, badgeWidth, 26, 13))
            {
                g.FillPath(blue, badge);
                g.DrawPath(outline, badge);
            }
            if (count < 2)
            {
                using var plus = new Pen(Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(plus, badgeX - 5, badgeY, badgeX + 5, badgeY);
                g.DrawLine(plus, badgeX, badgeY - 5, badgeX, badgeY + 5);
            }
            else
                g.DrawString(count.ToString(), title, Brushes.White, new RectangleF(badgeX - 18, badgeY - 12, 36, 24), format);

            float Measure(string s, Font font) => g.MeasureString(s, font, 8192, format).Width;
            string label = "Copy " + FitName(caption, s => Measure("Copy " + s, title) <= 174);
            float hintWidth = Measure(Hint, hint);
            float width = Math.Min(196, 22 + (float)Math.Ceiling(Math.Max(Measure(label, title), hintWidth + 15)));
            float x = (Width - width) / 2;
            for (int i = 3; i > 0; i--)
            {
                using var halo = Rounded(x - i, 105 - i, width + i * 2, 46 + i * 2, 7 + i);
                g.FillPath(dim, halo);
            }
            using var box = Rounded(x, 103, width, 46, 7);
            g.FillPath(paper, box);
            g.DrawString(label, title, Brushes.White, new RectangleF(x + 4, 106, width - 8, 20), format);
            g.DrawString(Hint, hint, light, new RectangleF(x + 15, 126, width - 15, 19), format);

            // Right-button glyph at the same scale as the hint.
            float mouseX = (float)Math.Round(104 - (hintWidth + 15) / 2);
            using var pen = new Pen(light, 1.1f);
            using var mouse = Rounded(mouseX, 129.5f, 8.5f, 12, 4.25f);
            g.DrawPath(pen, mouse);
            g.DrawLine(pen, mouseX, 135, mouseX + 8.5f, 135);
            g.SetClip(mouse);
            g.FillRectangle(light, mouseX + 4, 129, 5, 6);
            return frame;
        }
        catch { frame.Dispose(); throw; }
    }

    private static GraphicsPath Rounded(float x, float y, float width, float height, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + width - d, y, d, d, 270, 90);
        path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
        path.AddArc(x, y + height - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal static class DragPreviewIcons
{
    // Called only by the cache's background STA worker; no files are opened.
    internal static Bitmap Load(string name, bool directory)
    {
        FileInfoNative info = default;
        if (SHGetFileInfo(name, directory ? 0x10u : 0x80u, ref info, (uint)Marshal.SizeOf<FileInfoNative>(), 0x4000 | 0x10) == IntPtr.Zero) return null;
        Bitmap best = null;
        foreach (int size in new[] { 4, 2 }) // 256-pixel jumbo, then extra-large fallback.
        {
            IntPtr list = IntPtr.Zero, handle = IntPtr.Zero;
            try
            {
                Guid iid = new("46EB5926-582E-4017-9FDF-E8998DAA0950");
                if (SHGetImageList(size, ref iid, out list) < 0 || list == IntPtr.Zero) continue;
                // Own precisely the native reference returned by the shell. A
                // shared system list must not become an RCW released by another
                // icon-cache worker on a different apartment.
                IntPtr method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(list), 10 * IntPtr.Size);
                var getIcon = Marshal.GetDelegateForFunctionPointer<GetIcon>(method);
                if (getIcon(list, info.Index, 1, out handle) < 0 || handle == IntPtr.Zero) continue;
                using var icon = Icon.FromHandle(handle);
                using var bitmap = icon.ToBitmap();
                var cropped = CropVisible(bitmap);
                if (cropped == null) continue;
                if (best == null || Math.Max(cropped.Width, cropped.Height) > Math.Max(best.Width, best.Height)) { best?.Dispose(); best = cropped; }
                else cropped.Dispose();
                if (best.Width >= 200 || best.Height >= 200) break;
            }
            catch (Exception error) when (error is ExternalException or ArgumentException)
            {
                // A bad image at one resolution need not discard a usable one.
            }
            finally { if (handle != IntPtr.Zero) DestroyIcon(handle); if (list != IntPtr.Zero) Marshal.Release(list); }
        }
        return best;
    }
    internal static Bitmap CropVisible(Bitmap bitmap)
    {
        int left = bitmap.Width, top = bitmap.Height, right = -1, bottom = -1;
        // A shell jumbo canvas can contain only a small legacy icon. Measure
        // its actual pixels so that a large empty canvas is not mistaken for detail.
        // Read one row per interop call instead of GetPixel for every pixel.
        var row = new int[bitmap.Width];
        var bits = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < bits.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), row, 0, row.Length);
                int first = 0, last = row.Length - 1;
                while (first <= last && (row[first] >> 24) == 0) first++;
                if (first > last) continue;
                while (last > first && (row[last] >> 24) == 0) last--;
                left = Math.Min(left, first); right = Math.Max(right, last);
                top = Math.Min(top, y); bottom = y;
            }
        }
        finally { bitmap.UnlockBits(bits); }
        return right < left ? null : bitmap.Clone(Rectangle.FromLTRB(left, top, right + 1, bottom + 1), PixelFormat.Format32bppArgb);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoNative
    {
        internal IntPtr Icon; internal int Index; internal uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] internal string Type;
    }
    // IUnknown's 3 slots, then Add/ReplaceIcon/SetOverlayImage/Replace/
    // AddMasked/Draw/Remove: IImageList.GetIcon is slot 10.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetIcon(IntPtr list, int index, uint flags, out IntPtr icon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref FileInfoNative info, uint size, uint flags);
    [DllImport("shell32.dll")] private static extern int SHGetImageList(int size, ref Guid iid, out IntPtr list);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
}

internal static class LayeredDragWindow
{
    // Copy premultiplied BGRA directly into a top-down DIB. GetHbitmap can
    // flatten alpha against a background, so it is deliberately not used.
    internal static void Update(IntPtr window, Point destination, Bitmap bitmap)
    {
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero), dib = IntPtr.Zero, old = IntPtr.Zero;
        if (dc == IntPtr.Zero) throw new Win32Exception();
        try
        {
            var info = new BitmapInfo { Size = 40, Width = bitmap.Width, Height = -bitmap.Height, Planes = 1, BitCount = 32 };
            dib = CreateDIBSection(dc, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero) throw new Win32Exception();
            var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                byte[] row = new byte[bitmap.Width * 4];
                for (int y = 0; y < bitmap.Height; y++)
                { Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length); Marshal.Copy(row, 0, IntPtr.Add(bits, y * row.Length), row.Length); }
            }
            finally { bitmap.UnlockBits(data); }
            old = SelectObject(dc, dib);
            var origin = Point.Empty; var size = bitmap.Size;
            var blend = new Blend { Alpha = 255, Format = 1 };
            if (!UpdateLayeredWindow(window, IntPtr.Zero, ref destination, ref size, dc, ref origin, 0, ref blend, 2)) throw new Win32Exception();
        }
        finally
        {
            if (old != IntPtr.Zero && old != new IntPtr(-1)) SelectObject(dc, old);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            DeleteDC(dc);
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct Blend { internal byte Op, Flags, Alpha, Format; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        internal uint Size; internal int Width, Height; internal ushort Planes, BitCount;
        internal uint Compression, ImageSize; internal int XPels, YPels; internal uint ColorsUsed, ColorsImportant;
    }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr destinationDc, ref Point destination, ref Size size, IntPtr sourceDc, ref Point source, uint key, ref Blend blend, uint flags);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
}
