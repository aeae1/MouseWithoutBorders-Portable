// Licensed under the MIT license.
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using MouseWithoutBorders.Core;
using Window = System.Windows.Forms.Form;

namespace MouseWithoutBorders;

// Only the main UI thread owns these dialogs. The dispatch window is normally
// hidden, so use it for marshaling only, never for modal ownership.
internal static class TransferDialogs
{
    [ThreadStatic] private static int depth;
    internal static bool Active => depth != 0;

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr window);

    // A native modal box disables its owner without setting Control.Enabled.
    internal static bool Usable(Window window) =>
        window is { IsHandleCreated: true, IsDisposed: false, Disposing: false } && !window.InvokeRequired &&
        window.Visible && window.Enabled && window.WindowState != FormWindowState.Minimized && IsWindowEnabled(window.Handle);

    internal static DialogResult Show(Func<Window, DialogResult> display)
    {
        var active = Window.ActiveForm;
        var transfers = TransferCenter.InstanceForDialog;
        Window owner = Usable(active) && active.Modal ? active :
            Usable(transfers) ? transfers : Usable(Common.MatrixForm) ? Common.MatrixForm :
            Usable(active) && active.ShowInTaskbar ? active : null;
        depth++;
        try
        {
            if (owner is TransferCenter center) center.PrepareForModal();
            else owner?.Activate();
            return display(owner);
        }
        finally { depth--; }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW", ExactSpelling = true)]
    private static extern int Message(IntPtr owner, string text, string caption, uint flags);

    internal static DialogResult Ask(string text, MessageBoxIcon icon, MessageBoxDefaultButton initial) =>
        MessageDialog(text, "Mouse Without Borders", MessageBoxButtons.YesNo, icon, initial);

    internal static void Alert(string text, string title, MessageBoxIcon icon = MessageBoxIcon.Error) =>
        MessageDialog(text, title, MessageBoxButtons.OK, icon, MessageBoxDefaultButton.Button1);

    private static DialogResult MessageDialog(string text, string title, MessageBoxButtons buttons,
        MessageBoxIcon icon, MessageBoxDefaultButton initial) =>
        Show(owner =>
        {
            if (owner != null)
                return MessageBox.Show(owner, text, title, buttons, icon, initial);

            // Tray-only or startup. WinForms would infer an owner, which can be
            // the hidden cursor window. Make just this native question visible.
            const uint foreground = 0x10000, topmost = 0x40000;
            return (DialogResult)Message(IntPtr.Zero, text, title,
                foreground | topmost | (uint)buttons | (uint)icon | (uint)initial);
        });

    // Consent can arrive on a socket or input thread, including while another
    // prompt pumps window messages. Recheck the reservation on the UI thread.
    internal static async Task DispatchAsync(Control ui, Func<bool> current, Action prompt)
    {
        while (ui is { IsHandleCreated: true, IsDisposed: false, Disposing: false } && current())
        {
            bool done = await ui.InvokeAsync(() =>
            {
                if (ui.IsDisposed || ui.Disposing || !current()) return true;
                if (Active || TransferCenter.ConfirmationActive || Window.ActiveForm?.Modal == true ||
                    (Common.MatrixForm is { Visible: true, IsHandleCreated: true } settings && !IsWindowEnabled(settings.Handle)))
                    return false;
                prompt();
                return true;
            }).ConfigureAwait(false);
            if (done) return;
            await Task.Delay(125).ConfigureAwait(false);
        }
    }
}
