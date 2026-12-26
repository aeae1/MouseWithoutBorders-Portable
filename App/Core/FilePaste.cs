// Licensed under the MIT license.
using System;
using System.Runtime.InteropServices;
using System.Text;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// Test only an explicit file paste. Other applications, Explorer search,
// rename and address fields keep their own clipboard and keyboard behavior.
internal static class FilePaste
{
    // Decide on the first physical key-down only. If the application saw it,
    // it must also see every repeat and the key-up, even if a paste becomes
    // available, a modifier changes, or the user switches windows meanwhile.
    internal struct TriggerLatch
    {
        private int held, captured;
        private static int Bit(int key) => key switch { 'V' => 1, (int)VK.INSERT => 2, _ => 0 };

        internal bool Consume(int key, int flags, out bool first)
        {
            first = false;
            int bit = Bit(key);
            if (bit == 0 || (flags & (int)WM.LLKHF.INJECTED) != 0) return false;
            bool handled = (captured & bit) != 0;
            if ((flags & (int)WM.LLKHF.UP) != 0)
            {
                held &= ~bit;
                captured &= ~bit;
            }
            else
            {
                first = (held & bit) == 0;
                held |= bit;
            }
            return handled;
        }

        internal void Capture(int key) => captured |= Bit(key);
    }

    internal static bool Chord(KEYBDDATA key, bool ctrl, bool shift, bool alt, bool win) =>
        !alt && !win && (key.dwFlags & (int)(WM.LLKHF.UP | WM.LLKHF.INJECTED | WM.LLKHF.ALTDOWN)) == 0 &&
        ((key.wVk == 'V' && ctrl && !shift) || (key.wVk == (int)VK.INSERT && shift && !ctrl));

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        internal int Size, Flags;
        internal IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal NativeMethods.RECT CaretRect;
    }

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    internal static bool FileView(string window, string focus) =>
        window is "CabinetWClass" or "ExploreWClass" or "Progman" or "WorkerW" &&
        focus is "DirectUIHWND" or "SysListView32" or "SHELLDLL_DefView";

    // Executed only for a paste chord with a live offer. Avoid sending
    // messages, opening the clipboard or doing Explorer COM on the hook.
    internal static bool InFileView()
    {
        GuiThreadInfo info = new() { Size = Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref info) || info.Active == IntPtr.Zero || info.Focus == IntPtr.Zero ||
            info.Caret != IntPtr.Zero || info.MenuOwner != IntPtr.Zero || info.Capture != IntPtr.Zero ||
            info.MoveSize != IntPtr.Zero) return false;
        var buffer = new StringBuilder(128);
        string ClassName(IntPtr handle)
        {
            buffer.Clear();
            return NativeMethods.GetClassName(handle, buffer, buffer.Capacity) > 0 ? buffer.ToString() : "";
        }
        return FileView(ClassName(info.Active), ClassName(info.Focus));
    }
}
