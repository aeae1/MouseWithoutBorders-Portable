// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// The desktop timer owns launch and shutdown. Other threads may send messages
// to the child, but never wait under the process lock for a window to respond.
internal static class PortableClipboardProcess
{
    private static readonly object Sync = new();
    private static Process child;
    private static long nextLaunch;
    private static long started;
    private static int failures;

    internal const string ParentVariable = "MWB_CLIPBOARD_PARENT";

    internal static ProcessStartInfo StartInfo(string executable)
    {
        using var parent = Process.GetCurrentProcess();
        var info = new ProcessStartInfo(executable, PortableApplication.ClipboardHelperArgument)
        {
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        info.Environment[ParentVariable] = Identity(parent);
        return info;
    }

    internal static string Identity(Process process) =>
        FormattableString.Invariant($"{process.Id}:{process.StartTime.ToUniversalTime().Ticks}");

    // Only the helper watches its launcher. A crash can otherwise leave an idle
    // clipboard listener behind until its next RPC. Never signal or stop a PID.
    internal static Process WatchParent(string identity, Action onExit)
    {
        if (identity?.Split(':') is not [var pid, _] || !int.TryParse(pid, out int id)
            || id <= 0 || id == Environment.ProcessId) return null;

        Process parent = null;
        try
        {
            parent = Process.GetProcessById(id);
            // Hold the process handle and check creation time in case the
            // launcher exited and Windows reused its PID during startup.
            parent.EnableRaisingEvents = true;
            if (!parent.HasExited && Identity(parent) == identity)
            {
                parent.Exited += (_, _) => onExit();
                if (!parent.HasExited) return parent;
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The launcher may already be gone by the time the helper starts.
        }

        parent?.Dispose();
        return null;
    }

    internal static int RetrySeconds(int attempts) => 1 << Math.Clamp(attempts - 1, 0, 5);

    internal static bool NeedsLaunch
    {
        get { lock (Sync) return (child == null || child.HasExited) && Environment.TickCount64 >= nextLaunch; }
    }

    internal static bool StartIfNeeded()
    {
        lock (Sync)
        {
            long now = Environment.TickCount64;
            if (child != null)
            {
                if (!child.HasExited) return false;
                child.Dispose();
                child = null;
                if (now - started >= 30000) failures = 0;
                nextLaunch = now + RetrySeconds(++failures) * 1000;
                Logger.Log("Clipboard helper exited. Retrying shortly.");
            }

            if (now < nextLaunch) return false;
            try
            {
                // Keep the process returned by CreateProcess. A later PID lookup
                // could refer to an unrelated application after an unexpected exit.
                child = Process.Start(StartInfo(PortableApplication.CurrentExecutablePath))
                    ?? throw new InvalidOperationException("The clipboard helper could not start.");
                started = now;
                return true;
            }
            catch
            {
                nextLaunch = now + RetrySeconds(++failures) * 1000;
                throw;
            }
        }
    }

    internal static IntPtr Window
    {
        get { lock (Sync) return FindWindowForChild(child); }
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    internal static IntPtr FindWindowForChild(Process process)
    {
        if (process == null || process.HasExited) return IntPtr.Zero;
        int id = process.Id;
        IntPtr found = IntPtr.Zero;
        // Another copy or an old helper can have the same title. Check ownership
        // before reading any captions, including hidden top-level windows.
        const string expected = Helper.HELPER_FORM_TEXT;
        var title = new StringBuilder(expected.Length + 2);
        EnumWindows((hwnd, parameter) =>
        {
            if (NativeMethods.GetWindowThreadProcessId(hwnd, out uint owner) == 0 || owner != id) return true;
            if (NativeMethods.GetWindowText(hwnd, title, title.Capacity) != expected.Length
                || title.ToString() != expected) return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);

        return found != IntPtr.Zero && NativeMethods.GetWindowThreadProcessId(found, out uint current) != 0
            && current == id && !process.HasExited ? found : IntPtr.Zero;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int message, IntPtr wparam, IntPtr lparam,
        uint flags, uint timeoutMilliseconds, out IntPtr result);

    internal static int Send(int message, IntPtr wparam, IntPtr lparam, bool wait)
    {
        var hwnd = Window;
        if (hwnd == IntPtr.Zero) return -1;
        if (!wait) return NativeMethods.PostMessage(hwnd, message, wparam, lparam) ? 1 : 0;
        return SendBounded(hwnd, message, wparam, lparam);
    }

    internal static int SendBounded(IntPtr hwnd, int message, IntPtr wparam, IntPtr lparam)
    {
        const uint abortIfHung = 0x0002, errorOnExit = 0x0020;
        return SendMessageTimeout(hwnd, message, wparam, lparam, abortIfHung | errorOnExit, 250, out var result) == IntPtr.Zero
            ? -1 : unchecked((int)result.ToInt64());
    }

    internal static void Stop()
    {
        lock (Sync)
        {
            using var process = child;
            if (process == null) return;
            var hwnd = Window;
            child = null;
            nextLaunch = 0;
            failures = 0;
            if (process.HasExited) return;
            if (hwnd != IntPtr.Zero) NativeMethods.PostMessage(hwnd, SharedConst.QUIT_CMD, IntPtr.Zero, IntPtr.Zero);
            if (!process.WaitForExit(1500))
            {
                process.Kill();
                process.WaitForExit(500);
            }
        }
    }

    internal static string Resources()
    {
        lock (Sync)
        {
            if (child == null || child.HasExited) return "Clipboard helper unavailable";
            try
            {
                child.Refresh();
                return $"Clipboard helper: {child.PrivateMemorySize64 / 1024 / 1024:N0} MB private, {child.HandleCount} handles, CPU {child.TotalProcessorTime}";
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return "Clipboard helper statistics unavailable";
            }
        }
    }
}
#endif
