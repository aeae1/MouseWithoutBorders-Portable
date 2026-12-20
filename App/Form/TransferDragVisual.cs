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
    private string caption = "files";
    private bool drawing;
    private bool renderFailed;
    internal TransferDragVisual()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        // WinForms forces FocusActiveControl when its TopMost property is true,
        // even with ShowWithoutActivation. Use the native topmost style instead.
        AutoScaleMode = AutoScaleMode.None;
        // Do not set Opacity or TransparencyKey: they conflict with per-pixel alpha.
        ClientSize = new Size(180, 122);
        icons.Changed += IconLoaded;
        DpiChanged += (_, _) => PaintLayer();
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x20 | 0x80 | 0x80000 | 0x8; return p; } }
    internal static void MoveImage()
    {
        if (!MouseWithoutBorders.Core.DragDrop.IsDropping) { HideImage(); return; }
        current ??= new TransferDragVisual();
        current.ShowAt(Cursor.Position);
    }
    internal void ShowAt(Point cursor)
    {
        if (renderFailed) return;
        float scale = DeviceDpi / 96f;
        Location = new Point(cursor.X + (int)(14 * scale), cursor.Y + (int)(18 * scale));
        if (!Visible) { PaintLayer(); if (!renderFailed) Show(); }
    }
    internal static void HideImage()
    {
        if (current == null) return;
        current.Hide(); current.items = Array.Empty<TransferPreviewItem>(); current.caption = "files";
        current.renderFailed = false;
    }
    internal static void SetFiles(TransferPreviewItem[] selection)
    {
        if (!MouseWithoutBorders.Core.DragDrop.IsDropping || selection == null || selection.Length == 0) return;
        if (selection.Length > QueuedFileTransfer.MaxFiles || selection.Any(p => p == null || !TransferJournal.ValidName(p.Name))) return;
        current ??= new TransferDragVisual();
        current.items = DragPreviewSelection.Representatives(selection);
        current.caption = selection.Length == 1 ? selection[0].Name : selection.Length + " items";
        current.PaintLayer();
    }
    private void IconLoaded()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(new Action(() => { if (!IsDisposed && Visible) PaintLayer(); })); }
        catch (InvalidOperationException) { }
    }
    private void PaintLayer()
    {
        if (drawing || IsDisposed || renderFailed) return;
        drawing = true;
        try
        {
            var artwork = items.Length == 0 ? new[] { icons.Get("", false) } : items.Select(p => icons.Get(p.Name, p.IsDirectory)).ToArray();
            using var bitmap = DragPreviewRendering.Draw(artwork, caption, DeviceDpi);
            LayeredDragWindow.Update(Handle, Location, bitmap);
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
