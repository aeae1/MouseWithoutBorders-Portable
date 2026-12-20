// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

// <summary>
//     Create a customed cursor.
// </summary>
// <history>
//     2008 created by Truong Do (ductdo).
//     2009-... modified by Truong Do (TruongDo).
//     2023- Included in PowerToys.
// </history>
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

using MouseWithoutBorders.Core;

// Disable the warning to preserve original code
#pragma warning disable CA1716
namespace MouseWithoutBorders.Class
#pragma warning restore CA1716
{
    internal struct IconInfo
    {
        // Suppress warning to match COM names
        #pragma warning disable SA1307
        internal bool fIcon;
        internal int xHotspot;
        internal int yHotspot;
        internal IntPtr hbmMask;
        internal IntPtr hbmColor;
        #pragma warning restore SA1307
    }

    internal class CustomCursor
    {
        private CustomCursor()
        {
        }

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr handle);

        internal static Cursor CreateCursor(Bitmap bmp, int xHotSpot, int yHotSpot)
        {
            IconInfo tmp = default;
            tmp.xHotspot = xHotSpot;
            tmp.yHotspot = yHotSpot;
            tmp.fIcon = false;

            try
            {
                tmp.hbmColor = bmp.GetHbitmap();
                tmp.hbmMask = bmp.GetHbitmap();
                return new Cursor(NativeMethods.CreateIconIndirect(ref tmp));
            }
            finally
            {
                if (tmp.hbmMask != IntPtr.Zero) DeleteObject(tmp.hbmMask);
                if (tmp.hbmColor != IntPtr.Zero) DeleteObject(tmp.hbmColor);
            }
        }

        internal static Cursor CreateDotCursor()
        {
            using Bitmap bitmap = new(32, 32, PixelFormat.Format24bppRgb);
            bitmap.MakeTransparent(Color.Black);
            using Graphics g = Graphics.FromImage(bitmap);
            g.DrawLine(Pens.Gray, 0, 0, 1, 1);
            return CreateCursor(bitmap, 0, 0);
        }

        private static readonly object Gate = new();
        private static FrmInputCallback pending;
        private static Point last;
        private static bool draw;
        private static int hiding;

        internal static void ShowFakeMouseCursor(int x, int y)
        {
            var owner = Common.InputCallbackForm;
            if (owner == null || owner.IsDisposed) return;
            bool fallback = Setting.Values.DrawMouse;
            if (fallback)
            {
                var info = new NativeMethods.CURSORINFO { cbSize = Marshal.SizeOf<NativeMethods.CURSORINFO>() };
                fallback = NativeMethods.GetCursorInfo(ref info) && info.flags != 1;
            }
            lock (Gate)
            {
                if (fallback && (x == int.MinValue || y == int.MinValue)) hiding = 3;
                draw = fallback && hiding == 0;
                if (fallback && hiding > 0) hiding--;
                last = new Point(x, y);
                if (pending == owner || (!draw && pending == null && Common.MouseCursorForm == null)) return;
                pending = owner;
            }
            try
            {
                // One callback per burst. Only the visual overlay is coalesced.
                owner.BeginInvoke(new Action(() => PaintLatest(owner)));
            }
            catch (InvalidOperationException)
            {
                lock (Gate) { if (pending == owner) pending = null; }
            }
        }

        private static void PaintLatest(FrmInputCallback owner)
        {
            Point point;
            bool visible;
            lock (Gate)
            {
                if (pending != owner) return;
                pending = null;
                if (owner != Common.InputCallbackForm || owner.IsDisposed) return;
                point = last;
                visible = draw;
                // Publish the form under the gate so a concurrent hide can
                // never get lost between dequeuing and creating the overlay.
                if (visible && (Common.MouseCursorForm == null || Common.MouseCursorForm.IsDisposed))
                    Common.MouseCursorForm = new FrmMouseCursor { Text = string.Empty, TopMost = true };
            }
            var cursor = Common.MouseCursorForm;
            if (cursor == null) return;
            if (!visible)
            {
                Common.MouseCursorForm = null;
                cursor.Dispose();
                return;
            }
            cursor.SetBounds(point.X + 1, point.Y + 1, 32, 32);
            if (!cursor.Visible) cursor.Show();
        }
    }
}
