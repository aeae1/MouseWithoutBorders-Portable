// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal static class TransferFileOpen
{
    // Use the default application only for familiar document and media types.
    // Programs, scripts, shortcuts and unknown formats are selected in Explorer.
    private static readonly HashSet<string> Documents = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".md", ".json", ".pdf", ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".odp",
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic", ".avif",
        ".mp3", ".wav", ".flac", ".aac", ".m4a", ".mp4", ".m4v", ".avi", ".mov", ".mkv", ".webm",
        ".step", ".stp", ".stl", ".3mf", ".zip", ".7z", ".rar",
    };

    // The progress timer calls these predicates. No drive or file access here.
    internal static bool Available(string path)
    {
        if (path is not { Length: > 3 } || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.AsSpan(3).ContainsAny(':', '/', '\0')) return false;
        var parts = path.AsSpan(3);
        foreach (var range in parts.Split('\\'))
        {
            var part = parts[range];
            if (part.IsEmpty || part[^1] is '.' or ' ') return false;
        }
        return true;
    }

    internal static bool SelectOnly(string path) =>
        !Documents.GetAlternateLookup<ReadOnlySpan<char>>().Contains(Path.GetExtension(path.AsSpan()));

    internal static void Open(string path)
    {
        var owner = System.Windows.Forms.Form.ActiveForm as TransferCenter;
        try
        {
            if (owner != null) owner.TopMost = false;
            Show(path, TransferExplorer.Activate, info => Process.Start(info)?.Dispose());
        }
        catch (Exception error)
        {
            Logger.Log("Open transfer file: " + error.Message);
            MessageBox.Show(owner, "Could not open this file. Check that it is still available on this PC.\n\n" + path,
                "Mouse Without Borders", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    internal static void Show(string path, Func<string, string, bool> activate, Action<ProcessStartInfo> launch)
    {
        if (!Available(path) || !LocalSelection.Valid(new[] { path }) || !TransferJournal.ValidName(Path.GetFileName(path)))
            throw new IOException("A local transfer file is required.");

        string folder = Path.GetDirectoryName(path);
        using var parent = DirectoryLease.Open(folder);
        // Pin the entry through dispatch without preventing the editor from writing.
        using var file = SafeTransferFile.CreateFile(path, 0x80, 3, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (file.IsInvalid || (SafeTransferFile.Info(file).Attributes & 0x410) != 0)
            throw new IOException("The file is missing, inaccessible or linked.");

        if (!SelectOnly(path))
        {
            try
            {
                launch(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" });
                return;
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1155) { } // No file association.
        }
        TransferExplorer.Show(new TransferLocation(folder, path), activate, launch);
    }
}
