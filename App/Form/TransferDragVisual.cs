// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using MouseWithoutBorders.Core;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders;

internal sealed class TransferDragVisual : System.Windows.Forms.Form
{
    private static TransferDragVisual current;
    private readonly TransferIconCache icons = new(highResolution: true);
    private TransferPreviewItem[] items = Array.Empty<TransferPreviewItem>();
    private (ID Source, int Offer)? identity;
    private int count;
    private string caption = "files";
    private bool drawing, renderFailed, dirty = true;
    private int refreshPending;
    private Rectangle monitor;
    private int dpi = 96;
    private Point lastCursor, origin;
    private long started, firstMs, metadataMs = -1, slowestMove, slowestRender;
    private int frames, moves;
    private static long Now => System.Diagnostics.Stopwatch.GetTimestamp();
    private static double Ms(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    internal static string Diagnostics => current is { } view
        ? $"visible={view.Visible}, dpi={view.dpi}, first UI callback={view.firstMs} ms, metadata ms={view.metadataMs}, " +
          $"moves={view.moves}, slowest move={Ms(view.slowestMove):0.0} ms, " +
          $"renders={view.frames}, slowest render={Ms(view.slowestRender):0.0} ms"
        : "No incoming drag yet";

    internal TransferDragVisual()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        // Never set Form.TopMost, which may activate the drop target.
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = DragPreviewRendering.SizeAt(96);
        icons.Changed += IconLoaded;
        DpiChanged += (_, _) => { monitor = Rectangle.Empty; dirty = true; };
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x20 | 0x80 | 0x80000 | 0x8; return p; } }

    private static TransferDragVisual ForOffer((ID Source, int Offer) key)
    {
        current ??= new TransferDragVisual();
        if (current.identity != key)
        {
            current.ClearSelection();
            current.identity = key;
            current.started = MouseWithoutBorders.Core.DragDrop.PreviewStartedAt;
            if (current.started == 0) current.started = Now;
            current.firstMs = (long)Ms(Now - current.started);
            current.metadataMs = -1;
            current.frames = current.moves = 0;
            current.slowestRender = current.slowestMove = 0;
        }
        return current;
    }

    internal static void MoveImage()
    {
        if (DragLab.Invisible || MouseWithoutBorders.Core.DragDrop.CurrentPreview is not { } key) { HideImage(); return; }
        var view = ForOffer(key);
        var run = DragLab.For(key.Source);
        view.ShowAt(Cursor.Position);
        if (view.Visible) run?.Preview();
    }

    // Keep the frame inside the active monitor. Flip on a constrained axis
    // before clamping. Even over a taskbar the pointer still owns the drop.
    internal static Point Place(Rectangle bounds, Point cursor, Size size, int dpi)
    {
        int Axis(int position, int start, int length, int extent, int offset)
        {
            int gap = (int)Math.Ceiling(offset * dpi / 96.0);
            int far = start + length - extent;
            int value = position + gap <= far ? position + gap : position - gap - extent;
            return Math.Clamp(value, start, Math.Max(start, far));
        }
        return new(Axis(cursor.X, bounds.X, bounds.Width, size.Width, 14),
                   Axis(cursor.Y, bounds.Y, bounds.Height, size.Height, 18));
    }

    internal void ShowAt(Point cursor)
    {
        if (renderFailed || IsDisposed) return;
        if (Visible && !dirty && lastCursor == cursor && monitor.Contains(cursor)) return;
        long before = Now;
        lastCursor = cursor;
        if (!monitor.Contains(cursor))
        {
            monitor = Screen.FromPoint(cursor).Bounds;
            int next = PreviewMonitor.Dpi(cursor, DeviceDpi);
            dirty |= dpi != next;
            dpi = next;
        }
        var destination = Place(monitor, cursor, DragPreviewRendering.SizeAt(dpi), dpi);
        if (origin != destination || !Visible)
        {
            origin = destination;
            Location = origin;
            moves++;
            slowestMove = Math.Max(slowestMove, Now - before);
            DragLabMetrics.Active?.Move(before);
        }
        if (dirty || !Visible) PaintLayer();
        if (!Visible && !renderFailed) Show();
    }

    private void ClearSelection()
    {
        items = Array.Empty<TransferPreviewItem>();
        caption = "files"; count = 0; identity = null;
        renderFailed = false; dirty = true; monitor = Rectangle.Empty;
    }

    internal static void HideImage()
    {
        if (current == null || (MouseWithoutBorders.Core.DragDrop.IsDropping && !DragLab.Invisible)) return;
        if (current.Visible) current.Hide();
        if (current.identity != null) current.ClearSelection();
    }

    internal static void Shutdown()
    {
        current?.Dispose();
        current = null;
    }

    internal static void SetFiles(ID source, int offer, TransferPreviewItem[] selection, int total = 0)
    {
        if (MouseWithoutBorders.Core.DragDrop.CurrentPreview != (source, offer) || selection == null || selection.Length == 0) return;
        if (total == 0) total = selection.Length;
        if (DragLab.Invisible || total < selection.Length || total > QueuedFileTransfer.MaxFiles || selection.Any(p => p == null || !TransferJournal.ValidName(p.Name))) return;
        var view = ForOffer((source, offer));
        view.metadataMs = (long)Ms(Now - view.started);
        view.items = DragPreviewSelection.Representatives(selection);
        view.count = total;
        view.caption = view.count == 1 ? selection[0].Name : view.count + " items";
        view.dirty = true;
        if (view.Visible) view.PaintLayer();
    }

    private void IconLoaded()
    {
        // Several Windows associations may finish together. Redraw once
        // with the current selection, never the one from the old request.
        if (IsDisposed || !IsHandleCreated || System.Threading.Interlocked.Exchange(ref refreshPending, 1) != 0) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                System.Threading.Volatile.Write(ref refreshPending, 0);
                if (!IsDisposed && Visible && !DragLab.Invisible && identity != null && identity == MouseWithoutBorders.Core.DragDrop.CurrentPreview)
                    PaintLayer();
            }));
        }
        catch (InvalidOperationException) { System.Threading.Volatile.Write(ref refreshPending, 0); }
    }

    private void PaintLayer()
    {
        if (drawing || IsDisposed || renderFailed) return;
        drawing = true;
        long before = Now;
        try
        {
            dirty = false;
            var handle = Handle; // Subscribe to shell completions before the first request.
            var artwork = items.Length == 0 ? new[] { icons.Get("", false) } : items.Select(p => icons.Get(p.Name, p.IsDirectory)).ToArray();
            using var bitmap = DragPreviewRendering.Draw(artwork, caption, count, dpi);
            LayeredDragWindow.Update(handle, origin, bitmap);
            frames++;
            slowestRender = Math.Max(slowestRender, Now - before);
            DragLabMetrics.Active?.Paint(before);
        }
        catch (Exception error)
        {
            renderFailed = true; Hide();
            Logger.Log("Drag preview could not be drawn: " + error.Message);
        }
        finally { drawing = false; }
    }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void Dispose(bool disposing)
    { if (disposing) { icons.Changed -= IconLoaded; icons.Dispose(); } base.Dispose(disposing); }
}

internal static class TransferDropDestination
{
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);

    internal readonly record struct Drop(Point Point, IntPtr Window, IntPtr Child, uint Process, string ClassName, string Caption)
    {
        internal bool Explorer => ClassName is "CabinetWClass" or "ExploreWClass";
    }

    // Mouse-up is the only time we hit-test. Do not do disk or COM work on a
    // mouse hook or a socket reader. Only Explorer's external caption is read.
    internal static Drop Capture(Point point)
    {
        IntPtr child = WindowFromPoint(point);
        IntPtr root = GetAncestor(child, 2); // GA_ROOT
        return Describe(point, root, child);
    }

    private static Drop Describe(Point point, IntPtr root, IntPtr child)
    {
        NativeMethods.GetWindowThreadProcessId(root, out var process);
        var text = new StringBuilder(256);
        NativeMethods.GetClassName(root, text, text.Capacity);
        string kind = text.ToString();
        string caption = "";
        if (process != Environment.ProcessId && kind is ("CabinetWClass" or "ExploreWClass"))
        {
            text.Clear();
            NativeMethods.GetWindowText(root, text, text.Capacity);
            caption = text.ToString();
        }
        return new Drop(point, root, child, process, kind, caption);
    }

    private static bool Unchanged(Drop target) =>
        target.Window != IntPtr.Zero && target.Process != 0 &&
        GetAncestor(target.Child, 2) == target.Window && IsWindowVisible(target.Child) &&
        Describe(target.Point, target.Window, target.Child) == target;

    internal static string Resolve(Drop target)
    {
        if (!MouseWithoutBorders.Core.DragDrop.IsDropping) TransferDragVisual.HideImage();
        string configured = Setting.Values.DefaultReceivingFolder;
        var folder = Choose(target, Unchanged, TransferExplorer.FindDropTarget,
            () => TransferReceivePreferences.PrepareFallback(configured, TransferReceivePreferences.DesktopFolder),
            () =>
            {
                using var picker = new FolderBrowserDialog
                {
                    Description = "The drop location changed or could not be identified. Choose where to save the files.",
                    UseDescriptionForTitle = true,
                    SelectedPath = TransferReceivePreferences.ResolveFolder(configured, TransferReceivePreferences.DesktopFolder),
                };
                return TransferDialogs.Show(owner => picker.ShowDialog(owner)) == DialogResult.OK ? picker.SelectedPath : null;
            });
        if (folder != null && !Directory.Exists(folder)) throw new IOException("The destination folder is unavailable.");
        return folder;
    }

    internal static string Choose(Drop target, Func<Drop, bool> unchanged, Func<IntPtr, string> lookup,
        Func<string> fallback, Func<string> choose)
    {
        if (!unchanged(target)) return choose();
        if (!target.Explorer) return fallback();
        var path = lookup(target.Window);
        return path != null && unchanged(target) ? path : choose();
    }
}
