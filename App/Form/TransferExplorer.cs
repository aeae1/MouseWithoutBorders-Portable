// Licensed under the MIT license.
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal static class TransferExplorer
{
    [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);

    // Session only. No recent paths are added to preferences or sent to peers.
    internal static string LastFolder { get; private set; }

    internal static void ForgetLastFolder() => LastFolder = null;
    internal static void RestoreLastFolder(string folder) => LastFolder ??= folder;

    internal static void Received(TransferLocation location, Control owner)
    {
        if (!location.Available || location.Sending) return;
        LastFolder = location.Folder;
        if (!Setting.Values.OpenReceivedFolder || owner.IsDisposed || !owner.IsHandleCreated) return;
        owner.BeginInvoke(new Action(() =>
        {
            if (owner.IsDisposed || !Setting.Values.OpenReceivedFolder) return;
            if (owner is TransferCenter center) center.OpenReceivedFolder(location);
            else Open(location, owner, automatic: true);
        }));
    }

    internal static string FindDropTarget(IntPtr target)
    {
        if (target == IntPtr.Zero) return null;
        // Explorer may expose several tabs with the same top-level HWND.
        // Never choose the first of multiple different locations by accident.
        string match = null;
        bool ambiguous = false;
        FindWindow((handle, path, _) =>
        {
            if (handle != target) return false;
            if (match != null && !string.Equals(path, match, StringComparison.OrdinalIgnoreCase)) ambiguous = true;
            match = path;
            return ambiguous;
        });
        return ambiguous ? null : match;
    }

    private static void Release(object value)
    {
        if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    // Use the same Explorer lookup for drop detection and opening an existing folder.
    internal static string FindWindow(Func<IntPtr, string, object, bool> match)
    {
        object shell = null, windows = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            windows = ((dynamic)shell).Windows();
            foreach (object window in (dynamic)windows)
            {
                try
                {
                    string url = (string)((dynamic)window).LocationURL;
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsFile) continue;
                    var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(uri.LocalPath));
                    var handle = new IntPtr((long)((dynamic)window).HWND);
                    if (match(handle, path, window)) return path;
                }
                catch (Exception error) { Logger.LogDebug("Explorer window lookup: " + error.Message); }
                finally { Release(window); }
            }
        }
        catch (Exception error) { Logger.LogDebug("Explorer lookup: " + error.Message); }
        finally { Release(windows); Release(shell); }
        return null;
    }

    internal static bool Activate(string folder, string file)
    {
        return FindWindow((handle, path, window) =>
        {
            if (!string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)) return false;
            if (IsIconic(handle)) ShowWindowAsync(handle, 9); // SW_RESTORE
            // Windows may refuse foreground activation. The folder is still open.
            NativeMethods.SetForegroundWindow(handle);
            if (file != null)
            {
                object document = null, directory = null, item = null;
                try
                {
                    document = ((dynamic)window).Document;
                    directory = ((dynamic)document).Folder;
                    item = ((dynamic)directory).ParseName(Path.GetFileName(file));
                    if (item != null) ((dynamic)document).SelectItem(item, 1 | 4 | 8 | 16);
                }
                catch (Exception error) { Logger.LogDebug("Explorer selection: " + error.Message); }
                finally { Release(item); Release(directory); Release(document); }
            }
            return true;
        }) != null;
    }

    internal static void Open(TransferLocation location, Control owner, bool automatic = false)
    {
        try
        {
            // Fast copies can finish during the initial two seconds on top.
            // Let Explorer come in front even then.
            if (owner.FindForm() is TransferCenter) owner.FindForm().TopMost = false;
            Show(location, Activate, info => Process.Start(info)?.Dispose());
        }
        catch (Exception error)
        {
            Logger.Log("Open transfer folder: " + error.Message);
            string message = "Could not open this folder. Check that it is still available.\n\n" + location.Folder;
            if (automatic) TransferCenter.ReportFailure(message, transferError: false);
            else MessageBox.Show(owner, message, "Mouse Without Borders", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    internal static void Show(TransferLocation location, Func<string, string, bool> activate, Action<ProcessStartInfo> launch)
    {
        // Only pass verified local transfer paths to Explorer, never execute a received file.
        if (!location.Available || !Directory.Exists(location.Folder)) throw new DirectoryNotFoundException();
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location.Folder));
        string file = location.Selection;
        if (!File.Exists(file) || !string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)), folder, StringComparison.OrdinalIgnoreCase))
            file = null;
        if (activate(folder, file)) return;
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        { UseShellExecute = false };
        if (file != null) info.Arguments = "/select,\"" + file + "\"";
        else info.ArgumentList.Add(folder);
        launch(info);
    }
}
