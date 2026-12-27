// Licensed under the MIT license.
using System;
using System.Runtime.InteropServices;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

internal static partial class Clipboard
{
    private static class PlainTextNative
    {
        internal const uint Moveable = 0x0002, ZeroInit = 0x0040, UnicodeText = 13;

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern IntPtr GlobalAlloc(uint flags, nuint bytes);
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern IntPtr GlobalLock(IntPtr memory);
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GlobalUnlock(IntPtr memory);
        [DllImport("kernel32.dll")]
        internal static extern IntPtr GlobalFree(IntPtr memory);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr SetClipboardData(uint format, IntPtr memory);
    }

    // The caller serializes our own offers. Opening once covers the final
    // sequence check, replacement and receipt against writers in other apps.
    internal static bool TryWritePlain(IntPtr owner, string text, uint expected, out uint written)
    {
        written = 0;
        if (expected == 0) return false;
        if (owner == IntPtr.Zero || NativeMethods.GetWindowThreadProcessId(owner, out uint pid) == 0 ||
            pid != Environment.ProcessId)
            throw new ArgumentException("A window owned by this process is required.", nameof(owner));
        ArgumentNullException.ThrowIfNull(text);
        if (text.Contains('\0')) throw new ArgumentException("Clipboard text cannot contain a null character.", nameof(text));

        // Prepare the complete null-terminated UTF-16 payload before opening
        // or emptying the clipboard. Bound the extra managed copy for large text.
        int bytes = checked((text.Length + 1) * sizeof(char));
        IntPtr memory = PlainTextNative.GlobalAlloc(PlainTextNative.Moveable | PlainTextNative.ZeroInit, (nuint)bytes);
        if (memory == IntPtr.Zero) throw new ExternalException("Clipboard allocation failed.");
        try
        {
            IntPtr target = PlainTextNative.GlobalLock(memory);
            if (target == IntPtr.Zero) throw new ExternalException("Clipboard memory could not be locked.");
            try
            {
                char[] buffer = new char[Math.Min(text.Length, 8192)];
                for (int offset = 0; offset < text.Length; offset += buffer.Length)
                {
                    int count = Math.Min(buffer.Length, text.Length - offset);
                    text.CopyTo(offset, buffer, 0, count);
                    Marshal.Copy(buffer, 0, target + offset * sizeof(char), count);
                }
                Marshal.WriteInt16(target, bytes - sizeof(char), 0);
            }
            finally
            {
                // A zero return with no error means the last lock was released.
                if (PlainTextNative.GlobalUnlock(memory) || Marshal.GetLastPInvokeError() != 0)
                    throw new ExternalException("Clipboard memory could not be unlocked.");
            }

            if (!OpenClipboard(owner)) throw new ExternalException("Clipboard is busy.");
            try
            {
                if (expected != GetClipboardSequenceNumber()) return false;
                if (!EmptyClipboard()) throw new ExternalException("Clipboard could not be emptied.");
                if (PlainTextNative.SetClipboardData(PlainTextNative.UnicodeText, memory) == IntPtr.Zero)
                    throw new ExternalException("Clipboard text could not be set.");
                memory = IntPtr.Zero; // Windows owns the HGLOBAL from here on.
            }
            finally
            {
                if (!CloseClipboard()) throw new ExternalException("Clipboard could not be closed.");
            }
            // Closing a Unicode selection can add synthesized Windows text
            // formats. A number captured before CloseClipboard can be stale.
            // Only accept the final number if this exact window still owns
            // the selection across a stable observation.
            uint final = GetClipboardSequenceNumber();
            if (final == 0 || GetClipboardOwner() != owner || final != GetClipboardSequenceNumber()) return false;
            written = final;
            return true;
        }
        finally
        {
            if (memory != IntPtr.Zero) _ = PlainTextNative.GlobalFree(memory);
        }
    }
}
