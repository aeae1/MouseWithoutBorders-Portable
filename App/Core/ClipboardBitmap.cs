// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

internal static partial class Clipboard
{
    private static class BitmapNative
    {
        internal const uint Bitmap = 2;

        [DllImport("gdi32.dll")]
        internal static extern bool DeleteObject(IntPtr handle);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern uint RegisterClipboardFormat(string name);
    }

    // CF_BITMAP has no reliable alpha channel. Offer a PNG in addition for
    // transparent images. Encode our decoded pixels, never untrusted file data.
    // This runs on the receive worker, before asking the UI to commit.
    internal static ArraySegment<byte> AlphaPng(Bitmap image)
    {
        if (!Image.IsAlphaPixelFormat(image.PixelFormat)) return default;
        var row = new int[image.Width];
        var data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        bool transparent = false;
        try
        {
            for (int y = 0; y < data.Height && !transparent; y++)
            {
                Marshal.Copy(data.Scan0 + checked(y * data.Stride), row, 0, row.Length);
                for (int x = 0; x < row.Length; x++)
                    if (((uint)row[x] >> 24) != 255) { transparent = true; break; }
            }
        }
        finally { image.UnlockBits(data); }
        if (!transparent) return default;
        using var png = new MemoryStream();
        image.Save(png, ImageFormat.Png);
        return png.TryGetBuffer(out var bytes) ? bytes : default;
    }

    // The clipboard takes ownership of each handle only on successful
    // SetClipboardData. Release all untransferred handles, including on a
    // stale sequence or busy clipboard. No WinForms/OLE bitmap intermediary.
    internal static bool TryWriteBitmap(IntPtr owner, Bitmap image, uint expected, out uint written,
        ArraySegment<byte> png = default)
    {
        written = 0;
        if (expected == 0) return false;
        if (owner == IntPtr.Zero || NativeMethods.GetWindowThreadProcessId(owner, out uint pid) == 0 ||
            pid != Environment.ProcessId)
            throw new ArgumentException("A window owned by this process is required.", nameof(owner));
        ArgumentNullException.ThrowIfNull(image);
        IntPtr pixels = image.GetHbitmap();
        if (pixels == IntPtr.Zero) throw new ExternalException("Clipboard bitmap creation failed.");
        IntPtr encoded = IntPtr.Zero;
        uint format = 0;
        try
        {
            if (png.Count > 0)
            {
                format = BitmapNative.RegisterClipboardFormat("PNG");
                if (format == 0) throw new ExternalException("Clipboard PNG format unavailable.");
                encoded = PlainTextNative.GlobalAlloc(PlainTextNative.Moveable | PlainTextNative.ZeroInit, (nuint)png.Count);
                if (encoded == IntPtr.Zero) throw new OutOfMemoryException();
                var target = PlainTextNative.GlobalLock(encoded);
                if (target == IntPtr.Zero) throw new ExternalException("Clipboard PNG allocation failed.");
                try { Marshal.Copy(png.Array, png.Offset, target, png.Count); }
                finally
                {
                    if (PlainTextNative.GlobalUnlock(encoded) || Marshal.GetLastPInvokeError() != 0)
                        throw new ExternalException("Clipboard PNG memory could not be unlocked.");
                }
            }
            if (!OpenClipboard(owner)) throw new ExternalException("Clipboard is busy.");
            try
            {
                if (expected != GetClipboardSequenceNumber()) return false;
                if (!EmptyClipboard()) throw new ExternalException("Clipboard could not be emptied.");
                if (encoded != IntPtr.Zero)
                {
                    if (PlainTextNative.SetClipboardData(format, encoded) == IntPtr.Zero)
                        throw new ExternalException("Clipboard PNG write failed.");
                    encoded = IntPtr.Zero;
                }
                if (PlainTextNative.SetClipboardData(BitmapNative.Bitmap, pixels) == IntPtr.Zero)
                {
                    if (format != 0) _ = EmptyClipboard();
                    throw new ExternalException("Clipboard bitmap write failed.");
                }
                pixels = IntPtr.Zero;
            }
            finally
            {
                if (!CloseClipboard()) throw new ExternalException("Clipboard could not be closed.");
            }
            uint final = GetClipboardSequenceNumber();
            if (final == 0 || GetClipboardOwner() != owner || final != GetClipboardSequenceNumber()) return false;
            written = final;
            return true;
        }
        finally
        {
            if (pixels != IntPtr.Zero) _ = BitmapNative.DeleteObject(pixels);
            if (encoded != IntPtr.Zero) _ = PlainTextNative.GlobalFree(encoded);
        }
    }

    private static async void CommitBitmap(Bitmap image, ArraySegment<byte> png, ReceivedCopy receipt, ClipboardSample sample)
    {
        double start = ProbeHistory.Clock;
        int attempts = 0;
        try
        {
            while (true)
            {
                lock (copyGate)
                {
                    if (!receipt.Current) { receipt.Failed(); return; }
                    if (Common.MainForm is not { IsHandleCreated: true, IsDisposed: false } form)
                    {
                        receipt.Failed(ClipboardIssue.Windows);
                        return;
                    }
                    try
                    {
                        if (!TryWriteBitmap(form.Handle, image, receipt.Stamp.Sequence, out uint sequence, png))
                        {
                            receipt.Failed(ClipboardIssue.BeforeWrite);
                            return;
                        }
                        receipt.Written(sample, start, sequence, attempts);
                        return;
                    }
                    catch (ExternalException)
                    {
                        if (!receipt.Current) { receipt.Failed(ClipboardIssue.DuringWrite); return; }
                        if (attempts == 8) { receipt.Failed(ClipboardIssue.Busy); return; }
                    }
                }
                await Task.Delay(Math.Min(48, 4 << attempts++));
            }
        }
        catch (Exception error)
        {
            receipt.Failed(error is OutOfMemoryException ? ClipboardIssue.Memory : ClipboardIssue.Windows);
            ClipboardActivity.Record(receipt.Route, error.GetType().Name, receipt.Bytes, start);
        }
        finally { image.Dispose(); }
    }
}
