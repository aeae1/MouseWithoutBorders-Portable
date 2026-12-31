// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

// <summary>
//     Keyboard/Mouse hook callbacks, pre-process before calling to routines in Common.Event.
// </summary>
// <history>
//     2008 created by Truong Do (ductdo).
//     2009-... modified by Truong Do (TruongDo).
//     2023- Included in PowerToys.
// </history>
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

using Microsoft.PowerToys.Settings.UI.Library;
using MouseWithoutBorders.Core;

[module: SuppressMessage("Microsoft.Design", "CA1031:DoNotCatchGeneralExceptionTypes", Scope = "member", Target = "MouseWithoutBorders.InputHook.#MouseHookProc(System.Int32,System.Int32,System.IntPtr)", Justification = "Dotnet port with style preservation")]
[module: SuppressMessage("Microsoft.Maintainability", "CA1502:AvoidExcessiveComplexity", Scope = "member", Target = "MouseWithoutBorders.InputHook.#ProcessKeyEx(System.Int32,System.Int32)", Justification = "Dotnet port with style preservation")]
[module: SuppressMessage("Microsoft.Globalization", "CA1300:SpecifyMessageBoxOptions", Scope = "member", Target = "MouseWithoutBorders.InputHook.#Start()", Justification = "Dotnet port with style preservation")]

namespace MouseWithoutBorders.Class
{
    internal class InputHook
    {
        internal delegate void MouseEvHandler(MOUSEDATA e, int dx, int dy, bool firstRemoteEvent);

        internal delegate void KeybdEvHandler(KEYBDDATA e);

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseHookStruct
        {
            internal NativeMethods.POINT Pt;
            internal int Hwnd;
            internal int WHitTestCode;
            internal IntPtr DwExtraInfo;
        }

        // http://msdn.microsoft.com/en-us/library/ms644970(VS.85).aspx
        [StructLayout(LayoutKind.Sequential)]
        private struct MouseLLHookStruct
        {
            internal NativeMethods.POINT Pt;
            internal int MouseData;
            internal int Flags;
            internal int Time;
            internal IntPtr DwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KeyboardHookStruct
        {
            internal int VkCode;
            internal int ScanCode;
            internal int Flags;
            internal int Time;
            internal IntPtr DwExtraInfo;
        }

        internal event MouseEvHandler MouseEvent;

        internal event KeybdEvHandler KeyboardEvent;

        private int hMouseHook;
        private int hKeyboardHook;
        private static NativeMethods.HookProc mouseHookProcedure;
        private static NativeMethods.HookProc keyboardHookProcedure;

        private static MOUSEDATA hookCallbackMouseData;

        private static bool winDown;
        private static bool altDown;
        private static readonly EdgeModifierKeys edgeKeys = new();

        // A tag travels with each SendInput event. An injection failure cannot
        // mask the next physical event on either hook.
        internal static readonly IntPtr InjectionTag = new(Random.Shared.Next(1, int.MaxValue));

        internal static bool IsOwnInput(IntPtr extraInfo) => extraInfo == InjectionTag;

        // Both the hook and the display read the same snapshot. A reset on
        // another thread must not be undone by a stale read on the hook.
        internal sealed class EdgeModifierKeys
        {
            // Low pair = left Ctrl/Shift, high pair = right Ctrl/Shift.
            private int sides;
            private static int Fold(int keys) => (keys | (keys >> 2)) & 3;
            internal int Mask => Fold(Volatile.Read(ref sides));

            // Report only a change to the effective mask. Key repeats and
            // releasing just one of two held keys need no display update.
            internal bool Set(VK key, bool down)
            {
                int bit = key switch
                {
                    VK.LCONTROL => 1,
                    VK.LSHIFT => 2,
                    VK.RCONTROL => 4,
                    VK.RSHIFT => 8,
                    _ => 0,
                };
                if (bit == 0) return false;
                int before = down ? Interlocked.Or(ref sides, bit) : Interlocked.And(ref sides, ~bit);
                return Fold(before) != Fold(down ? before | bit : before & ~bit);
            }

            internal bool Reset(bool controlOnly = false)
            {
                int clear = controlOnly ? 0b0101 : 0b1111;
                return (Interlocked.And(ref sides, ~clear) & clear) != 0;
            }
        }

        internal static int EdgeModifiers => edgeKeys.Mask;
        internal static bool CtrlDown => (EdgeModifiers & 1) != 0;
        private static bool ShiftDown => (EdgeModifiers & 2) != 0;

        internal InputHook()
        {
            Start();
        }

        ~InputHook()
        {
            Stop();
        }

        internal void Start()
        {
            int le;
            bool er = false;

            // Install Mouse Hook
            mouseHookProcedure = new NativeMethods.HookProc(MouseHookProc);
            hMouseHook = NativeMethods.SetWindowsHookEx(
                WM.WH_MOUSE_LL,
                mouseHookProcedure,
#if PORTABLE_SINGLE_FILE
                NativeMethods.GetModuleHandle(null),
#else
                Marshal.GetHINSTANCE(
                    Assembly.GetExecutingAssembly().GetModules()[0]),
#endif
                0);

            if (hMouseHook == 0)
            {
                le = Marshal.GetLastWin32Error();
                Logger.Log("Error installing Mouse hook: " + le.ToString(CultureInfo.CurrentCulture));
                er = true;
                Stop();
            }

            // Install Keyboard Hook
            keyboardHookProcedure = new NativeMethods.HookProc(KeyboardHookProc);
            hKeyboardHook = NativeMethods.SetWindowsHookEx(
                WM.WH_KEYBOARD_LL,
                keyboardHookProcedure,
#if PORTABLE_SINGLE_FILE
                NativeMethods.GetModuleHandle(null),
#else
                Marshal.GetHINSTANCE(
                    Assembly.GetExecutingAssembly().GetModules()[0]),
#endif
                0);
            if (hKeyboardHook == 0)
            {
                le = Marshal.GetLastWin32Error();
                Logger.Log("Error installing keyboard hook: " + le.ToString(CultureInfo.CurrentCulture));
                er = true;
                Stop();
            }

            if (er)
            {
                if (!Common.RunOnLogonDesktop && !Common.RunOnScrSaverDesktop)
                {
                    _ = MessageBox.Show(
                        "Error installing keyboard/Mouse hook!",
                        Application.ProductName,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
            }
            else
            {
                Common.InitLastInputEventCount();
            }
        }

        internal void Stop()
        {
            if (hMouseHook != 0)
            {
                int retMouse = NativeMethods.UnhookWindowsHookEx(hMouseHook);
                hMouseHook = 0;
                if (retMouse == 0)
                {
                    int errorCode = Marshal.GetLastWin32Error();

                    // throw new Win32Exception(errorCode);
                    Logger.Log("Exception uninstalling Mouse hook, error code: " + errorCode.ToString(CultureInfo.CurrentCulture));
                }
            }

            if (hKeyboardHook != 0)
            {
                int retKeyboard = NativeMethods.UnhookWindowsHookEx(hKeyboardHook);
                hKeyboardHook = 0;
                if (retKeyboard == 0)
                {
                    int errorCode = Marshal.GetLastWin32Error();

                    // throw new Win32Exception(errorCode);
                    Logger.Log("Exception uninstalling keyboard hook, error code: " + errorCode.ToString(CultureInfo.CurrentCulture));
                }
                // Do not let a finalized older hook clear its replacement.
                if (ReferenceEquals(Common.Hook, this)) ResetLastSwitchKeys();
            }
        }

        // Better performance, compared to Marshal.PtrToStructure.
        private static MouseLLHookStruct LParamToMouseLLHookStruct(IntPtr lParam)
        {
            unsafe
            {
                return *(MouseLLHookStruct*)lParam;
            }
        }

        private static KeyboardHookStruct LParamToKeyboardHookStruct(IntPtr lParam)
        {
            unsafe
            {
                return *(KeyboardHookStruct*)lParam;
            }
        }

        private int MouseHookProc(int nCode, int wParam, IntPtr lParam)
        {
            if (nCode < 0) return NativeMethods.CallNextHookEx(hMouseHook, nCode, wParam, lParam);
            int rv = 1, dx = 0, dy = 0;
            bool local = false, firstRemoteEvent = false;
            Event.InputEventCount++;

            try
            {
                var mouseHookStruct = LParamToMouseLLHookStruct(lParam);
                if (IsOwnInput(mouseHookStruct.DwExtraInfo))
                    return NativeMethods.CallNextHookEx(hMouseHook, nCode, wParam, lParam);
                {
                    Event.RealInputEventCount++;
                    if (wParam == WM.WM_MOUSEMOVE) DragLabMetrics.Active?.Hook();

                    if (MachineStuff.NewDesMachineID == Common.MachineID || MachineStuff.NewDesMachineID == ID.ALL)
                    {
                        local = true;
                        if (Common.MainFormVisible && !DragDrop.IsDropping)
                        {
                            Helper.PostMainFormDot();
                        }
                    }

                    if (nCode >= 0 && MouseEvent != null)
                    {
                        // A cancel click must not reach Explorer or the remote mouse stream.
                        if (DragDrop.HandleCancelMouse(wParam))
                        {
                            // A swallowed cancellation never reaches MouseEvent.
                            Event.CancelEdgePush();
                            return 1;
                        }

                        hookCallbackMouseData.dwFlags = wParam;

                        // Use WheelDelta to store XBUTTON1/XBUTTON2 data.
                        hookCallbackMouseData.WheelDelta = (short)((mouseHookStruct.MouseData >> 16) & 0xffff);

                        if (local)
                        {
                            hookCallbackMouseData.X = mouseHookStruct.Pt.x;
                            hookCallbackMouseData.Y = mouseHookStruct.Pt.y;

                            if (Setting.Values.DrawMouse && Common.MouseCursorForm != null)
                            {
                                CustomCursor.ShowFakeMouseCursor(int.MinValue, int.MinValue);
                            }
                        }
                        else
                        {
                            if (MachineStuff.SwitchLocation.Count > 0 && MachineStuff.NewDesMachineID != Common.MachineID && MachineStuff.NewDesMachineID != ID.ALL)
                            {
                                firstRemoteEvent = true;
                                MachineStuff.SwitchLocation.Count--;

                                if (MachineStuff.SwitchLocation.X > Event.XY_BY_PIXEL - 100000 || MachineStuff.SwitchLocation.Y > Event.XY_BY_PIXEL - 100000)
                                {
                                    hookCallbackMouseData.X = MachineStuff.SwitchLocation.X - Event.XY_BY_PIXEL;
                                    hookCallbackMouseData.Y = MachineStuff.SwitchLocation.Y - Event.XY_BY_PIXEL;
                                }
                                else
                                {
                                    hookCallbackMouseData.X = (MachineStuff.SwitchLocation.X * Common.ScreenWidth / 65535) + MachineStuff.PrimaryScreenBounds.Left;
                                    hookCallbackMouseData.Y = (MachineStuff.SwitchLocation.Y * Common.ScreenHeight / 65535) + MachineStuff.PrimaryScreenBounds.Top;
                                }

                                Common.HideMouseCursor(false);
                            }
                            else
                            {
                                dx = mouseHookStruct.Pt.x - Common.LastPos.X;
                                dy = mouseHookStruct.Pt.y - Common.LastPos.Y;

                                hookCallbackMouseData.X += dx;
                                hookCallbackMouseData.Y += dy;

                                if (hookCallbackMouseData.X < MachineStuff.PrimaryScreenBounds.Left)
                                {
                                    hookCallbackMouseData.X = MachineStuff.PrimaryScreenBounds.Left - 1;
                                }
                                else if (hookCallbackMouseData.X > MachineStuff.PrimaryScreenBounds.Right)
                                {
                                    hookCallbackMouseData.X = MachineStuff.PrimaryScreenBounds.Right + 1;
                                }

                                if (hookCallbackMouseData.Y < MachineStuff.PrimaryScreenBounds.Top)
                                {
                                    hookCallbackMouseData.Y = MachineStuff.PrimaryScreenBounds.Top - 1;
                                }
                                else if (hookCallbackMouseData.Y > MachineStuff.PrimaryScreenBounds.Bottom)
                                {
                                    hookCallbackMouseData.Y = MachineStuff.PrimaryScreenBounds.Bottom + 1;
                                }

                                dx += dx < 0 ? -Event.MOVE_MOUSE_RELATIVE : Event.MOVE_MOUSE_RELATIVE;
                                dy += dy < 0 ? -Event.MOVE_MOUSE_RELATIVE : Event.MOVE_MOUSE_RELATIVE;
                            }
                        }

                        MouseEvent(hookCallbackMouseData, dx, dy, firstRemoteEvent);

                        DragDrop.DragDropStep01(wParam);
                        DragDrop.DragDropStep09(wParam, new System.Drawing.Point(mouseHookStruct.Pt.x, mouseHookStruct.Pt.y));
                    }

                    if (local)
                    {
                        rv = NativeMethods.CallNextHookEx(hMouseHook, nCode, wParam, lParam);
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Log(e);
                rv = NativeMethods.CallNextHookEx(hMouseHook, nCode, wParam, lParam);
            }

            return rv;
        }

        private readonly ReturnShortcut returnShortcut = new();
        private readonly ShortcutLatch shortcuts = new();

        private int KeyboardHookProc(int nCode, int wParam, IntPtr lParam)
        {
            if (nCode < 0) return NativeMethods.CallNextHookEx(hKeyboardHook, nCode, wParam, lParam);
            Event.InputEventCount++;
            var keyboardHookStruct = LParamToKeyboardHookStruct(lParam);
            if (IsOwnInput(keyboardHookStruct.DwExtraInfo))
                return NativeMethods.CallNextHookEx(hKeyboardHook, nCode, wParam, lParam);
            // A handled trigger belongs to this hook through its physical up,
            // even if the destination or shortcut preference has changed.
            if (shortcuts.Consume(keyboardHookStruct.VkCode, (keyboardHookStruct.Flags & (int)WM.LLKHF.UP) != 0))
                return 1;
            // The recovery chord is deliberately independent of the optional
            // shortcut menu. Ignore injected input and consume repeats through up.
            if (keyboardHookStruct.VkCode == (int)VK.HOME &&
                (keyboardHookStruct.Flags & (int)WM.LLKHF.INJECTED) == 0 &&
                returnShortcut.Consume((keyboardHookStruct.Flags & (int)WM.LLKHF.UP) != 0,
                    CtrlDown && altDown && !ShiftDown && !winDown, Setting.Values.EmergencyReturnEnabled,
                    EmergencyReturn.Remote, EmergencyReturn.Now))
            {
                ResetLastSwitchKeys();
                return 1;
            }
            Event.RealInputEventCount++;
            KEYBDDATA hookCallbackKeybdData;
            hookCallbackKeybdData.dwFlags = keyboardHookStruct.Flags;
            hookCallbackKeybdData.wVk = (short)keyboardHookStruct.VkCode;

            if (nCode >= 0 && KeyboardEvent != null)
            {
                if (!ProcessKeyEx(keyboardHookStruct.VkCode, keyboardHookStruct.Flags, hookCallbackKeybdData))
                {
                    shortcuts.Capture(keyboardHookStruct.VkCode);
                    return 1;
                }

                KeyboardEvent(hookCallbackKeybdData);
            }

            if (Common.DesMachineID == ID.NONE || Common.DesMachineID == ID.ALL || Common.DesMachineID == Common.MachineID)
            {
                return NativeMethods.CallNextHookEx(hKeyboardHook, nCode, wParam, lParam);
            }
            else
            {
                return 1;
            }
        }

        private bool ProcessKeyEx(int vkCode, int flags, KEYBDDATA hookCallbackKeybdData)
        {
            bool released = (flags & (int)WM.LLKHF.UP) != 0;
            if ((VK)vkCode is VK.LCONTROL or VK.RCONTROL or VK.LSHIFT or VK.RSHIFT)
            {
                if (edgeKeys.Set((VK)vkCode, !released))
                {
                    // Both physical hooks run on the input thread. Even a
                    // release and re-press between mouse reports ends a push.
                    if (released && !EdgeAccess.Allows(Setting.Values.EasyMouse, EdgeModifiers))
                        Event.CancelEdgePush("Modifier released");
                    EdgeMotion.Recheck(ID.NONE);
                }
                return true;
            }

            if (released)
            {
                switch ((VK)vkCode)
                {
                    case VK.LWIN:
                    case VK.RWIN:
                        winDown = false;
                        break;

                    case VK.LMENU:
                    case VK.RMENU:
                        altDown = false;
                        break;

                    default:
                        break;
                }
            }
            else
            {

                switch ((VK)vkCode)
                {
                    case VK.LWIN:
                    case VK.RWIN:
                        winDown = true;
                        break;

                    case VK.LMENU:
                    case VK.RMENU:
                        altDown = true;
                        break;

                    case VK.DELETE:
                        if (CtrlDown && altDown)
                        {
                            altDown = false;
                            if (edgeKeys.Reset(controlOnly: true)) EdgeMotion.Recheck(ID.NONE);
                            KeyboardEvent(hookCallbackKeybdData);

                            if (Common.DesMachineID != ID.ALL)
                            {
                                MachineStuff.SwitchToMachine(Common.MachineName.Trim());
                            }

                            /*
#if CUSTOMIZE_LOGON_SCREEN
                           Common.DoSomethingInUIThread(delegate()
                           {
                               Common.MainForm.LoadNewLogonBackground();
                           });
#endif
* */
                        }

                        break;

                    case VK.ESCAPE:
                        if (Common.IsTopMostMessageNotNull())
                        {
                            Common.HideTopMostMessage();
                        }

                        break;

                    default:
                        Logger.LogDebug("X");
                        return ProcessHotKeys(vkCode, hookCallbackKeybdData);
                }
            }

            return true;
        }

        private static long lastHotKeyLockMachine;

        // A held letter must not toggle All PCs repeatedly or act as
        // the second tap of the lock shortcut. Only hook callbacks use this.
        internal sealed class ShortcutLatch
        {
            private readonly HashSet<int> captured = new();
            internal void Capture(int key) => captured.Add(key);
            internal bool Consume(int key, bool up) => up ? captured.Remove(key) : captured.Contains(key);
        }

        // Older receivers only recognize sided modifier codes. Send the
        // trigger last and release in reverse order while still broadcasting.
        internal static IEnumerable<KEYBDDATA> LockChord(HotkeySettings hotkey)
        {
            var keys = new List<int>(5);
            if (hotkey.Ctrl) keys.Add((int)VK.LCONTROL);
            if (hotkey.Alt) keys.Add((int)VK.LMENU);
            if (hotkey.Shift) keys.Add((int)VK.LSHIFT);
            if (hotkey.Win) keys.Add((int)VK.LWIN);
            keys.Add(hotkey.Code);
            foreach (int code in keys)
                yield return new KEYBDDATA { wVk = code };
            for (int i = keys.Count - 1; i >= 0; --i)
                yield return new KEYBDDATA { wVk = keys[i], dwFlags = (int)WM.LLKHF.UP };
        }

        private bool ProcessHotKeys(int vkCode, KEYBDDATA hookCallbackKeybdData)
        {
            if (!Setting.Values.KeyboardShortcutsEnabled)
            {
                return true;
            }

            if (Common.HotkeyMatched(vkCode, winDown, CtrlDown, altDown, ShiftDown, Setting.Values.HotKeySwitch2AllPC))
            {
                ResetLastSwitchKeys();
                MachineStuff.SwitchToMultipleMode(Common.DesMachineID != ID.ALL, true);
                return false;
            }

            if (Common.HotkeyMatched(vkCode, winDown, CtrlDown, altDown, ShiftDown, Setting.Values.HotKeyLockMachine))
            {
                if (!Common.RunOnLogonDesktop
                    && !Common.RunOnScrSaverDesktop)
                {
                    long now = Common.GetTick();
                    if (lastHotKeyLockMachine != 0 && now - lastHotKeyLockMachine < 500)
                    {
                        lastHotKeyLockMachine = 0;
                        MachineStuff.SwitchToMultipleMode(true, true);
                        foreach (var key in LockChord(Setting.Values.HotKeyLockMachine))
                            KeyboardEvent(key);
                        MachineStuff.SwitchToMultipleMode(false, true);
                        _ = NativeMethods.LockWorkStation();
                    }
                    else
                    {
                        // Preserve the single-tap action for the current peer.
                        // Its matching physical key-up will be consumed locally.
                        lastHotKeyLockMachine = now;
                        KeyboardEvent(hookCallbackKeybdData);
                        hookCallbackKeybdData.dwFlags |= (int)WM.LLKHF.UP;
                        KeyboardEvent(hookCallbackKeybdData);
                    }

                    return false;
                }
            }
            else if (Common.HotkeyMatched(vkCode, winDown, CtrlDown, altDown, ShiftDown, Setting.Values.HotKeyReconnect))
            {
                Common.ShowToolTip("Reconnecting...", 2000);
                Common.LastReconnectByHotKeyTime = Common.GetTick();
                InitAndCleanup.PleaseReopenSocket = InitAndCleanup.REOPEN_WHEN_HOTKEY;
                return false;
            }

            if (CtrlDown && altDown)
            {
                if (ShiftDown && vkCode == Setting.Values.HotKeyExitMM &&
                    (Common.DesMachineID == Common.MachineID || Common.DesMachineID == ID.ALL))
                {
                    // Quit may stay open if preferences or recovery records cannot be saved.
                    // Keep the tray accessible until shutdown has actually been accepted.
                    Common.DoSomethingInUIThread(() => Common.MainForm.Quit(false, false));
                }
                else if (ShiftDown || winDown)
                {
                    // The following else cases should work if control and alt modifiers are pressed. The hotkeys should still be captured.
                    // But if any of the other 2 modifiers (shift or win) are pressed, they hotkeys should not be activated.
                    // Issue #26597
                    return true;
                }
                int first = Setting.Values.HotKeySwitchMachine;
                if (first != 0 && vkCode >= first && vkCode < first + MachineStuff.MAX_MACHINE &&
                    Switch2(vkCode - first))
                    return false;
            }

            return true;
        }

        private static bool Switch2(int index)
        {
            var matrix = MachineStuff.MachineMatrix;
            if (matrix == null || index < 0 || index >= matrix.Length) return false;
            string name = matrix[index]?.Trim();
            if (string.IsNullOrEmpty(name)) return false;

            ID previous = Common.DesMachineID;
            bool selected = MachineStuff.SwitchToMachine(name, byShortcut: true);
            if (!Common.RunOnLogonDesktop && !Common.RunOnScrSaverDesktop)
            {
                string message = selected
                    ? (previous == Common.DesMachineID ? $"Already controlling {name}." : $"Switched to {name}.")
                    : (EmergencyReturn.CanSwitch ? $"Cannot switch to {name}. The PC is not connected."
                        : "Just returned to this PC. Try switching again in a moment.");
                Common.ShowToolTip(message, 3000);
            }

            // Consume even an unavailable PC's shortcut. Passing it to
            // the current application may trigger a different action there.
            return true;
        }

        internal void ResetLastSwitchKeys()
        {
            winDown = altDown = false;
            if (edgeKeys.Reset()) EdgeMotion.Recheck(ID.NONE);
        }
    }
}
