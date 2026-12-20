// Licensed under the MIT license.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

// The same-user pipe ACL is the first check. Verify the Windows session and
// executable as well before attaching an RPC dispatcher.
internal static class LocalSelection
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    internal static void VerifyClient(NamedPipeServerStream stream, bool helper)
    {
        if (!GetNamedPipeClientProcessId(stream.SafePipeHandle, out uint pid)) throw new UnauthorizedAccessException();
        VerifyProcess(pid, helper);
    }

    internal static void VerifyServer(NamedPipeClientStream stream)
    {
        if (!GetNamedPipeServerProcessId(stream.SafePipeHandle, out uint pid)) throw new UnauthorizedAccessException();
        VerifyProcess(pid, true);
    }

    private static void VerifyProcess(uint pid, bool helper)
    {
        using var remote = Process.GetProcessById(checked((int)pid));
        using var self = Process.GetCurrentProcess();
        if (remote.SessionId != self.SessionId) throw new UnauthorizedAccessException("Different Windows session.");
        string path = remote.MainModule?.FileName;
        if (path != null && string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return;
        // Installation can request shutdown from another copy of the same beta.
        if (!helper && path != null && Environment.ProcessPath != null &&
            string.Equals(Path.GetFileName(path), Path.GetFileName(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase))
        {
            using var a = File.OpenRead(path);
            using var b = File.OpenRead(Environment.ProcessPath);
            if (System.Security.Cryptography.SHA256.HashData(a).SequenceEqual(System.Security.Cryptography.SHA256.HashData(b))) return;
        }
        throw new UnauthorizedAccessException("Unexpected local application.");
    }

    internal static string RejectionReason(string[] paths) =>
        paths?.Length > QueuedFileTransfer.MaxFiles
            ? $"Select up to {QueuedFileTransfer.MaxFiles} files or folders at once. You can also select their parent folder (up to {TransferFolders.MaxEntries:N0} entries including subfolders)."
            : "Select files or folders on a local drive. Mapped network drives and network paths are not supported.";

    internal static bool Valid(string[] paths)
    {
        if (paths == null || paths.Length is < 1 or > QueuedFileTransfer.MaxFiles) return false;
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) ||
                path[1] != ':' || path[2] != '\\' || path.AsSpan(2).Contains(':') || path.Contains('\0')) return false;
            try
            {
                string root = path[..3];
                if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)) return false;
                string absolute = Path.GetFullPath(path);
                if (!absolute.Equals(path, StringComparison.OrdinalIgnoreCase)) return false;
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
        }
        return true;
    }
}
