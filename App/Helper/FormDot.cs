// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Drawing;
using System.Runtime.InteropServices;
using MouseCursor = System.Windows.Forms.Cursor;
using System.Windows.Forms;

#if PORTABLE_SINGLE_FILE
using NativeMethods = MouseWithoutBorders.HelperHost.NativeMethods;
using Program = MouseWithoutBorders.HelperHost.Program;
#endif

namespace MouseWithoutBorders
{
    internal sealed partial class FormDot : System.Windows.Forms.Form
    {
        private MouseCursor blank;
        private System.Windows.Forms.Timer expiry;
        private bool preparing;
        private long released;
        protected override bool ShowWithoutActivation => preparing;
        internal bool Prepared => expiry?.Enabled == true;

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr CreateCursor(IntPtr instance, int x, int y, int width, int height, byte[] andMask, byte[] xorMask);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool DestroyCursor(IntPtr cursor);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr WindowFromPoint(Point point);

        internal FormDot()
        {
            InitializeComponent();

            // A monochrome AND bit of 1 and XOR bit of 0 preserve every
            // background pixel. Cursor bitmap scan lines are WORD-aligned.
            Size size = SystemInformation.CursorSize;
            int bytes = ((size.Width + 15) / 16) * 2 * size.Height;
            byte[] mask = new byte[bytes];
            Array.Fill(mask, (byte)0xff);
            IntPtr handle = CreateCursor(Class.NativeMethods.GetModuleHandle(null), 0, 0, size.Width, size.Height, mask, new byte[bytes]);
            if (handle != IntPtr.Zero)
            {
                blank = new MouseCursor(handle);
                Cursor = blank;
            }
        }

        internal void SetPosition(Point center)
        {
            // Position before the first Show and on repeated handoffs, even
            // when the form is already visible and Shown will not fire again.
            SetBounds(center.X - 2, center.Y - 2, 4, 4);
        }

        // The optional early message may only change the appearance of
        // our existing four-pixel window. Never take focus on a hint, wait
        // for a mouse event, or move the actual pointer from this thread.
        internal void Prepare(Point center, long sent)
        {
            if (blank == null || Visible || !Core.CursorTrial.Fresh(sent, released, Environment.TickCount64)) return;
            if (expiry == null)
            {
                expiry = new System.Windows.Forms.Timer { Interval = 80 };
                expiry.Tick += (_, _) => { if (Prepared) ReleaseCover(); };
            }
            preparing = true;
            try
            {
                expiry.Start();
                ShowCover(center);
            }
            finally { preparing = false; }
        }

        internal void ReleaseCover()
        {
            released = Environment.TickCount64;
            expiry?.Stop();
            Hide();
        }

        internal void ShowAt(Point center)
        {
            // Ordinary IPC is authoritative. The safety timer must never
            // take the confirmed cover away from a remote session.
            expiry?.Stop();
            ShowCover(center);
        }

        private void ShowCover(Point center)
        {
            SetPosition(center);
            TopMost = true;
            Show();

            // The pointer may already be stationary here. Don't wait for the
            // next WM_SETCURSOR, or change the pointer over another window.
            if (blank != null && Visible && WindowFromPoint(MouseCursor.Position) == Handle)
            {
                MouseCursor.Current = blank;
            }
        }

        private void RestoreCursor()
        {
            if (blank != null && MouseCursor.Current?.Handle == blank.Handle)
            {
                MouseCursor.Current = Cursors.Default;
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            if (!Visible) RestoreCursor();
            base.OnVisibleChanged(e);
        }

        private void DisposeCursor()
        {
            expiry?.Dispose();
            expiry = null;
            if (blank == null) return;
            RestoreCursor();
            Cursor = null;
            // Cursor(IntPtr) wraps the handle without taking ownership.
            IntPtr handle = blank.Handle;
            blank.Dispose();
            blank = null;
            _ = DestroyCursor(handle);
        }

        private void FormDot_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
            }
        }

        private void FormDot_Click(object sender, EventArgs e)
        {
            IntPtr foreGroundWindow = NativeMethods.GetForegroundWindow();
            Program.FormHelper.SendLog($"{nameof(FormDot_Click)}.Foreground window ({foreGroundWindow}) is " + (foreGroundWindow == Handle ? string.Empty : "not ") + $"the dot form: {Program.DotForm.Handle}.");
        }
    }
}
