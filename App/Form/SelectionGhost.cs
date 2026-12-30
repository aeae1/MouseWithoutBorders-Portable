// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Windows.Forms;

namespace MouseWithoutBorders;

// The OLE source is hidden unless the receiver enabled a preview. Keep the
// same per-pixel, click-through window styles as the file drag preview.
internal sealed class SelectionGhost : System.Windows.Forms.Form
{
    internal SelectionGhost()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            // NOACTIVATE | TRANSPARENT | TOOLWINDOW | LAYERED | TOPMOST
            p.ExStyle |= 0x08000000 | 0x20 | 0x80 | 0x80000 | 0x8;
            return p;
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    internal void ShowPreview(SelectionContent content)
    {
        try
        {
            using var bitmap = content.RenderPreview();
            if (bitmap == null) return;
            ClientSize = bitmap.Size;
            Follow(System.Windows.Forms.Cursor.Position);
            LayeredDragWindow.Update(Handle, Location, bitmap);
            Show();
        }
        catch (Exception)
        {
            // A preview failure must not prevent ordinary native dragging.
            Hide();
        }
    }

    private Rectangle bounds;
    internal void Follow(Point cursor)
    {
        if (!bounds.Contains(cursor)) bounds = Screen.FromPoint(cursor).Bounds;
        Location = Place(cursor, bounds, Size, 16 * DeviceDpi / 96);
    }

    // Moving left onto another PC puts the pointer at its right edge.
    // Keep the preview visible in both directions, including negative origins.
    internal static Point Place(Point cursor, Rectangle screen, Size size, int gap)
    {
        int x = cursor.X + gap, y = cursor.Y + gap;
        if (x + size.Width > screen.Right) x = cursor.X - gap - size.Width;
        if (y + size.Height > screen.Bottom) y = cursor.Y - gap - size.Height;
        return new Point(Math.Max(screen.Left, x), Math.Max(screen.Top, y));
    }
}
