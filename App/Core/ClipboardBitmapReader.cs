// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using WindowsClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders.Core;

internal static partial class Clipboard
{
    private static class BitmapReaderNative
    {
        [DllImport("user32.dll")]
        internal static extern IntPtr GetClipboardData(uint format);
    }

    internal static Bitmap ReadBitmap(uint expected) => ReadBitmap(expected, out _);

    // The helper is a separate process from the native clipboard writer.
    // Ask Windows directly for CF_BITMAP (including synthesized DIBs). The
    // HBITMAP is borrowed only while open. FromHbitmap copies its pixels.
    internal static Bitmap ReadBitmap(uint expected, out int issue, IntPtr reader = default)
    {
        bool Current() => expected != 0 && expected == GetClipboardSequenceNumber();
        issue = ClipboardIssue.Changed;
        if (!Current()) return null;
        // Supply the caller's own window so opening cannot be mistaken
        // for another thread's existing anonymous clipboard open.
        if (!OpenClipboard(reader))
        {
            issue = ClipboardIssue.BitmapBusy;
            return null;
        }
        Bitmap copy = null;
        try
        {
            try
            {
                if (!Current() || ClipboardCaptureRecovery.Files) return null;
                issue = ClipboardIssue.BitmapMissing;
                IntPtr handle = BitmapReaderNative.GetClipboardData(BitmapNative.Bitmap);
                if (handle != IntPtr.Zero && Current())
                {
                    issue = ClipboardIssue.BitmapConvert;
                    try { copy = Image.FromHbitmap(handle); }
                    catch (Exception ex) when (ex is ExternalException or ArgumentException or InvalidOperationException)
                    {
                        // Try the provider's OLE representation after closing.
                    }
                }
            }
            finally { CloseClipboard(); }

            // Keep compatibility with providers that only expose an OLE
            // image. Never let their data object outlive a selection change.
            if (copy == null && Current() && !ClipboardCaptureRecovery.Files)
            {
                try
                {
                    var image = WindowsClipboard.GetImage();
                    copy = image as Bitmap;
                    if (copy == null) image?.Dispose();
                }
                catch (Exception ex) when (ex is ExternalException or ArgumentException or InvalidOperationException
                    or System.Runtime.Serialization.SerializationException or NotSupportedException)
                {
                    // Retry on the helper STA with the original sequence.
                }
            }
            if (!Current())
            {
                issue = ClipboardIssue.Changed;
                return null;
            }
            if (copy == null) return null;
            issue = 0;
            var result = copy;
            copy = null;
            return result;
        }
        finally { copy?.Dispose(); }
    }
}
