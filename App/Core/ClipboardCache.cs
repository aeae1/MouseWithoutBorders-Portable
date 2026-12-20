// Licensed under the MIT license.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace MouseWithoutBorders.Core;

// Each clipboard receipt gets a fresh folder, so duplicate names remain intact on paste.
// The old Desktop ScreenCaptures directory is never scanned or used for clipboard files.
internal static class ClipboardCache
{
    private static long nextSweep;
    private static string publishedPath;
    internal static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MouseWithoutBorders", "Clipboard");

    internal static string CreateFolder(string root)
    {
        if (!Path.IsPathFullyQualified(root)) throw new IOException("Clipboard storage is unavailable.");
        Directory.CreateDirectory(root);
        using var parent = DirectoryLease.Open(root);
        return Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
    }

    // Record the exact file that MWB committed, including the filesystem change time.
    // If metadata is unavailable or the receipt cannot be written, retain the copy.
    internal static void Track(string path, SafeTransferFile.FileInfoNative created)
    {
        try
        {
            var folder = Path.GetDirectoryName(path);
            using var lease = DirectoryLease.Open(folder);
            using var file = SafeTransferFile.CreateFile(path, 0x80, 1, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
            if (Identity(created) != Identity(SafeTransferFile.Info(file))) return;
            var stamp = Version(file);
            using var marker = new FileStream(folder + ".mwb", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            var text = string.Join("\n", "MWB-CLIP-1", Identity(SafeTransferFile.Info(marker.SafeFileHandle)),
                lease.Identity, Path.GetFileName(path), stamp);
            marker.Write(Encoding.UTF8.GetBytes(text));
        }
        catch (Exception error) { Logger.Log("Retaining temporary copy: " + error.Message); }
    }

    internal static void AfterPublish(string path)
    {
        Volatile.Write(ref publishedPath, path);
        long now = Environment.TickCount64, old = Interlocked.Read(ref nextSweep);
        if (old > now || Interlocked.CompareExchange(ref nextSweep, now + 3600000, old) != old) return;
        _ = Task.Run(() =>
        {
            try { Sweep(Root, DateTime.UtcNow); }
            catch (Exception e) { Logger.Log("Clipboard cache cleanup: " + e.Message); }
        });
    }

    internal static void Sweep(string root, DateTime now)
    {
        using var parent = DirectoryLease.Open(root);
        foreach (var entry in new DirectoryInfo(root).EnumerateFiles("*.mwb"))
        {
            try
            {
                string id = Path.GetFileNameWithoutExtension(entry.Name);
                if (!TransferJournal.ValidId(id) || entry.Length > 4096 || entry.LastWriteTimeUtc >= now.AddDays(-1)) continue;
                using var marker = OpenForCleanup(entry.FullName);
                if (marker.IsInvalid) continue;
                var info = SafeTransferFile.Info(marker);
                if (!Regular(info) || info.SizeHigh != 0 || info.SizeLow > 4096) continue;
                using var receipt = new FileStream(marker, FileAccess.Read);
                var bytes = new byte[info.SizeLow];
                receipt.ReadExactly(bytes);
                var fields = Encoding.UTF8.GetString(bytes).Split('\n');
                if (fields.Length != 5 || fields[0] != "MWB-CLIP-1" || fields[1] != Identity(info) ||
                    !TransferJournal.ValidName(fields[3])) continue;
                string folder = Path.Combine(root, id);
                using (var lease = DirectoryLease.Open(folder))
                {
                    if (lease.Identity != fields[2]) continue;
                    string path = Path.Combine(folder, fields[3]);
                    using var file = OpenForCleanup(path);
                    if (file.IsInvalid || string.Equals(Volatile.Read(ref publishedPath), path, StringComparison.OrdinalIgnoreCase) ||
                        Version(file) != fields[4] || !Delete(file)) continue;
                }
                Delete(marker);
                // Remove only our verified directory and only if still empty.
                var group = new TransferGroup { Folder = folder };
                group.Directories.Add("", fields[2]);
                TransferFolders.CleanupEmptyDirectories(group);
            }
            catch (Exception e) { Logger.LogDebug("Preserving clipboard cache entry: " + e.Message); }
        }
    }

    // Deny write and delete sharing between validation and deletion. Never follow a link.
    private static SafeFileHandle OpenForCleanup(string path) =>
        SafeTransferFile.CreateFile(path, 0x80010000, 1, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);

    private static string Identity(SafeTransferFile.FileInfoNative i) =>
        $"{i.Volume:X8}:{i.IndexHigh:X8}{i.IndexLow:X8}:{i.Creation.dwHighDateTime:X8}{i.Creation.dwLowDateTime:X8}";

    private static bool Regular(SafeTransferFile.FileInfoNative i) => (i.Attributes & 0x410) == 0 && i.Links == 1;

    private static string Version(SafeFileHandle handle)
    {
        var i = SafeTransferFile.Info(handle);
        if (!Regular(i) || !GetFileInformationByHandleEx(handle, 0, out var basic, Marshal.SizeOf<BasicInfo>()) || basic.Change <= 0)
            throw new IOException("Cannot verify the temporary copy.");
        return $"{Identity(i)}:{i.SizeHigh:X8}{i.SizeLow:X8}:{basic.Write:X16}:{basic.Change:X16}";
    }

    private static bool Delete(SafeFileHandle handle)
    {
        int remove = 1;
        return SetFileInformationByHandle(handle, 4, ref remove, sizeof(int));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo { internal long Creation, Access, Write, Change; internal uint Attributes; }

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out BasicInfo info, int size);
    [DllImport("kernel32.dll")]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref int value, int size);
}
