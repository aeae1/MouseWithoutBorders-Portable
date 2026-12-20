// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders;

internal sealed partial class TransferCenter
{
    // ShowDialog runs a nested message loop. Timers, tray clicks, new clipboard
    // batches and previously posted Explorer requests can all run inside it.
    [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
    private bool deferredPresentation;
    private readonly Dictionary<string, TransferLocation> deferredFolders = new(StringComparer.OrdinalIgnoreCase);
    internal static bool ConfirmationActive => current is { confirming: true, IsDisposed: false };
    internal static TransferCenter InstanceForDialog =>
        current is { Visible: true, IsDisposed: false, Disposing: false, WindowState: not FormWindowState.Minimized } ? current : null;

    private bool ModalBusy => confirming || TransferDialogs.Active ||
        (IsHandleCreated && Visible && !IsWindowEnabled(Handle));

    internal void PrepareForModal()
    {
        // Unpin BEFORE creating the native dialog. A managed dialog can start
        // behind a topmost owner, and changing the owner later can take focus.
        TopMost = false;
        countdown.KeepOpen();
    }

    internal static void ActivateConfirmation()
    {
        if (!ConfirmationActive || !current.IsHandleCreated) return;
        var handle = current.Handle;
        var popup = GetLastActivePopup(handle);
        if (popup != IntPtr.Zero && popup != handle && IsWindowEnabled(popup))
            _ = NativeMethods.SetForegroundWindow(popup);
    }

    internal void OpenReceivedFolder(TransferLocation target)
    {
        if (!ModalBusy)
        {
            TransferExplorer.Open(target, this);
            return;
        }
        deferredFolders[target.Folder] = target;
        timer.Start();
    }

    private bool ResumePresentation()
    {
        if (deferredPresentation)
        {
            deferredPresentation = false;
            // New transfers may update the list without taking focus back
            // from the user's next action. Show a hidden window normally.
            Present(false, !Visible || WindowState == FormWindowState.Minimized);
        }
        if (deferredFolders.Count > 0)
        {
            var folders = deferredFolders.Values.ToArray();
            deferredFolders.Clear();
            foreach (var folder in folders)
                if (!IsDisposed && Setting.Values.OpenReceivedFolder) OpenReceivedFolder(folder);
        }
        if (Visible) return false;
        timer.Stop();
        return true;
    }
}
