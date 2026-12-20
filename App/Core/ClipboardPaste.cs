// Licensed under the MIT license.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

internal static partial class Clipboard
{
    // A manual Copy again is an explicit new selection, but even then don't
    // replace anything copied while we were waiting for the clipboard to open.
    internal static bool CopySavedFile(string savedPath) => CopySavedFile(savedPath, GetClipboardSequenceNumber());

    private static bool CopySavedFile(string path, uint expected)
    {
        try
        {
            var form = Common.MainForm;
            if (form == null || !form.IsHandleCreated || form.IsDisposed || !File.Exists(path)) return false;
            bool background = form.InvokeRequired;
            var owner = background
                ? form.InvokeAsync<IntPtr>(() => form.Handle).WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult()
                : form.Handle;
            using var lease = DirectoryLease.Open(Path.GetDirectoryName(path));
            using var file = SafeTransferFile.CreateFile(path, 0x80, 1, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
            if (file.IsInvalid || (SafeTransferFile.Info(file).Attributes & 0x410) != 0) return false;
            if (!PublishFile(owner, path, expected, background)) return false;
            ClipboardCache.AfterPublish(path);
            ClearOldOffer();
            return true;
        }
        catch (Exception error) { Logger.Log("Clipboard publication failed: " + error.Message); return false; }
    }

    internal static bool PublishFile(IntPtr owner, string path, uint expected, bool background)
    {
        if (owner == IntPtr.Zero || !Path.IsPathFullyQualified(path) || !File.Exists(path)) return false;
        IntPtr data = IntPtr.Zero;
        try
        {
            // CF_HDROP (15). A 20-byte DROPFILES header followed by a double-
            // terminated Unicode file list. Windows owns the block after success.
            byte[] names = Encoding.Unicode.GetBytes(path + "\0\0");
            data = GlobalAlloc(0x42, (nuint)(20 + names.Length));
            if (data == IntPtr.Zero) return false;
            var pointer = GlobalLock(data);
            if (pointer == IntPtr.Zero) return false;
            try
            {
                Marshal.WriteInt32(pointer, 20);
                Marshal.WriteInt32(pointer, 16, 1);
                Marshal.Copy(names, 0, pointer + 20, names.Length);
            }
            finally { GlobalUnlock(data); }

            // The comparison must run *inside* the Windows clipboard lock.
            // WinForms' built-in retries cannot recheck the generation.
            for (int i = 0; i <= (background ? 10 : 0); i++)
            {
                if (!Setting.Values.ShareClipboard || !Setting.Values.TransferFile) return false;
                if (!OpenClipboard(owner)) { if (background) Thread.Sleep(100); continue; }
                try
                {
                    if (!PublishIfCurrent(expected, GetClipboardSequenceNumber(), () =>
                        EmptyClipboard() && SetFileData(15, data) != IntPtr.Zero)) return false;
                    data = IntPtr.Zero;
                    RecordWrite();
                }
                finally { CloseClipboard(); }
                return true;
            }
        }
        finally { if (data != IntPtr.Zero) GlobalFree(data); }
        return false;
    }

    internal static bool PublishIfCurrent(uint expected, uint actual, Func<bool> publish) =>
        expected == actual && publish();

    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll", EntryPoint = "SetClipboardData")]
    private static extern IntPtr SetFileData(uint format, IntPtr data);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr handle);
}
