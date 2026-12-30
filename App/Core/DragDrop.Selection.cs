// Licensed under the MIT license.
using System;
using System.Threading;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

internal static partial class DragDrop
{
    // Window properties carry only opaque press IDs. No text or image data
    // ever travels in a window message or the helper caption.
    private const string SelectionProperty = "MWB.Portable.SelectionTrial1";
    internal static int SelectionTicket(IntPtr window) => GetProp(window, SelectionProperty).ToInt32();
    internal static void SetSelectionTicket(IntPtr window, int token)
    {
        RemoveProp(window, SelectionProperty);
        if (token != 0) SetProp(window, SelectionProperty, (IntPtr)token);
    }

    internal static void StopSelectionProbe() => Interlocked.Exchange(ref dragDropStep05ExCalledByIpc, 1);
    internal static void HideSelectionTarget(IntPtr window, int token) =>
        NativeMethods.PostMessage(window, SharedConst.END_REMOTE_DRAG, IntPtr.Zero, (IntPtr)token);
}
