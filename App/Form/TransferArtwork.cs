// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MouseWithoutBorders;

// Draw the same line weight at each desktop scale.
internal sealed class TransferArrowButton : Button
{
    internal bool Up { get; }
    internal TransferArrowButton(bool up)
    {
        Up = up; AccessibleName = up ? "Move up" : "Move down";
        DoubleBuffered = true;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 8 || Height < 8) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(Width / 2f, Height / 2f);
        if (!Up) g.RotateTransform(180);
        float scale = Math.Min(Width, Height) / 28f;
        g.ScaleTransform(scale, scale);
        using var pen = new Pen(Enabled ? ForeColor : SystemColors.GrayText, 1.5f);
        g.DrawLine(pen, 0, -7, 0, 7);
        g.DrawLines(pen, new Point[] { new(-6, -1), new(0, -7), new(6, -1) });
    }
}

// SHGFI_USEFILEATTRIBUTES looks up a type without opening the source or an
// unfinished destination. One background STA worker and a bounded per-window
// cache avoid repeated shell calls during progress refreshes.
internal sealed class TransferIconCache : IDisposable
{
    private readonly object sync = new();
    private readonly Dictionary<string, Image> images = new(StringComparer.OrdinalIgnoreCase);
    private const int Capacity = 128;
    private readonly BlockingCollection<string> pending = new(Capacity);
    private readonly HashSet<string> loading = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> previewTypes = new();
    private readonly Image file = Fallback(false), folder = Fallback(true);
    private bool disposed, stopped;
    private readonly Func<string, bool, Image> previewLoader;
    internal event Action Changed;
    internal TransferIconCache(bool highResolution = false)
        : this(highResolution ? DragPreviewIcons.Load : null) { }

    internal TransferIconCache(Func<string, bool, Image> previewLoader)
    {
        this.previewLoader = previewLoader;
        var worker = new Thread(Load) { IsBackground = true, Name = "MWB file type icons" };
        worker.SetApartmentState(ApartmentState.STA); worker.Start();
    }
    internal Image Get(string name, bool directory)
    {
        string extension = directory ? "folder" : Path.GetExtension(name ?? "");
        if (!directory && (extension.Length > 17 || extension.Length < 2 || !System.Text.RegularExpressions.Regex.IsMatch(extension, @"^\.[a-zA-Z0-9]+$"))) extension = "file";
        lock (sync)
        {
            if (disposed) return null;
            var emergency = directory ? folder : file;
            bool preview = previewLoader != null;
            if (preview && extension[0] == '.') extension = extension.ToUpperInvariant();
            if (images.TryGetValue(extension, out var image))
            {
                if (preview && previewTypes.Remove(extension)) previewTypes.AddLast(extension);
                return image ?? emergency;
            }
            if (stopped) return emergency;
            if (!loading.Contains(extension))
            {
                // Only the drag preview borrows icons for one synchronous UI draw.
                // Keep the three most recently requested images safe within that
                // draw, plus the two generic types. Transfer rows retain images.
                if (preview && images.Count + loading.Count >= Capacity && previewTypes.Count > 3)
                {
                    string oldest = previewTypes.First.Value;
                    if (images.Remove(oldest, out var old))
                    {
                        previewTypes.RemoveFirst();
                        old?.Dispose();
                    }
                }
                if (images.Count + loading.Count < Capacity && pending.TryAdd(extension))
                {
                    loading.Add(extension);
                    if (preview && extension[0] == '.') previewTypes.AddLast(extension);
                }
            }
            if (!preview) return emergency;
            // Avoid flashing a hand-drawn folder before the native one arrives.
            // The renderer can show the count and caption immediately.
            return !directory && images.TryGetValue("file", out var generic) ? generic : null;
        }
    }
    private void Load()
    {
        try
        {
            Application.OleRequired();
            LoadPending();
        }
        catch (Exception) { /* Shell failure must not stop input sharing. */ }
        finally { lock (sync) { stopped = true; if (disposed) pending.Dispose(); } }
    }
    private void LoadPending()
    {
        foreach (string key in pending.GetConsumingEnumerable())
        {
            lock (sync) if (disposed) break;
            Image image = null;
            FileInfoNative info = default;
            try
            {
                string name = key == "folder" ? "folder" : key == "file" ? "file.mwb-unknown" : "file" + key;
                if (previewLoader != null)
                {
                    try { image = previewLoader(name, key == "folder"); }
                    catch (Exception) { /* Try the ordinary shell icon below. */ }
                }
                else if (!SystemInformation.HighContrast && key.ToUpperInvariant() is ".STEP" or ".STP" or ".STL" or ".3MF")
                    image = ModelIcon();
                if (image == null && SHGetFileInfo(name, key == "folder" ? 0x10u : 0x80u, ref info, (uint)Marshal.SizeOf<FileInfoNative>(), 0x100 | 0x10) != IntPtr.Zero && info.Icon != IntPtr.Zero)
                { using var borrowed = Icon.FromHandle(info.Icon); image = borrowed.ToBitmap(); }
            }
            catch (Exception) { /* A generic icon remains usable if a shell handler fails. */ }
            finally { if (info.Icon != IntPtr.Zero) DestroyIcon(info.Icon); }
            lock (sync)
            {
                if (disposed) { image?.Dispose(); break; }
                loading.Remove(key);
                images[key] = image;
            }
            try { Changed?.Invoke(); } catch (Exception) { /* A closed preview has no work to refresh. */ }
        }
    }
    // Many Windows installations have no file association for 3D models.
    private static Image ModelIcon()
    {
        var image = new Bitmap(44, 44);
        using var g = Graphics.FromImage(image);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var top = new SolidBrush(Color.FromArgb(95, 185, 255));
        using var left = new SolidBrush(Color.FromArgb(50, 145, 230));
        using var right = new SolidBrush(Color.FromArgb(15, 103, 196));
        using var edge = new Pen(Color.FromArgb(18, 116, 204), 2);
        Point a = new(22, 2), b = new(40, 12), c = new(40, 32), d = new(22, 42),
            e = new(4, 32), f = new(4, 12), center = new(22, 22);
        g.FillPolygon(top, new[] { a, b, center, f });
        g.FillPolygon(left, new[] { f, center, d, e });
        g.FillPolygon(right, new[] { center, b, c, d });
        using var seam = new Pen(Color.White, 2);
        g.DrawLines(seam, new[] { f, center, b });
        g.DrawLine(seam, center, d);
        g.DrawPolygon(edge, new[] { a, b, c, d, e, f });
        return image;
    }

    private static Image Fallback(bool folder)
    {
        var image = new Bitmap(32, 32);
        using var g = Graphics.FromImage(image); g.SmoothingMode = SmoothingMode.AntiAlias;
        using var edge = new Pen(folder ? Color.DarkGoldenrod : Color.SlateGray, 1.5f);
        using var fill = new LinearGradientBrush(new Rectangle(2, 4, 27, 24), folder ? Color.LightGoldenrodYellow : Color.White, folder ? Color.Goldenrod : Color.LightSteelBlue, 90);
        if (folder)
        {
            var points = new[] { new Point(3, 8), new Point(12, 8), new Point(15, 12), new Point(29, 12), new Point(27, 27), new Point(3, 27) };
            g.FillPolygon(fill, points); g.DrawPolygon(edge, points);
        }
        else
        {
            var points = new[] { new Point(7, 3), new Point(20, 3), new Point(26, 9), new Point(26, 29), new Point(7, 29) };
            g.FillPolygon(fill, points); g.DrawPolygon(edge, points); g.DrawLines(edge, new[] { new Point(20, 3), new Point(20, 9), new Point(26, 9) });
        }
        return image;
    }
    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return; disposed = true; pending.CompleteAdding();
            if (stopped) pending.Dispose();
            loading.Clear(); previewTypes.Clear();
            foreach (var image in images.Values) image?.Dispose();
            images.Clear(); file.Dispose(); folder.Dispose();
        }
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoNative
    {
        internal IntPtr Icon;
        internal int Index;
        internal uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] internal string Type;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref FileInfoNative info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
}
