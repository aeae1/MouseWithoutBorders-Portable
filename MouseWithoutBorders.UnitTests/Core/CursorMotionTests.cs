// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using NativeMethods = MouseWithoutBorders.Class.NativeMethods;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class CursorMotionTests
{
    // The disposable active console can exercise a real low-level callback.
    // Only our own tagged, synthetic movement is intercepted. No buttons,
    // keyboard events, external devices or background listeners are needed.
    [STATestMethod]
    public void ConsumedEdgeMovePreservesTheAnchorAndBothDirectionsOfMotion()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires the disposable Windows runner's active console.");

        Point original = Cursor.Position;
        var bounds = Screen.PrimaryScreen!.Bounds;
        var tag = new IntPtr(Random.Shared.Next(1, int.MaxValue));
        int handle = 0, samples = 0, proposed = 0;
        CursorPass? pass = null;
        Exception? error = null;
        NativeMethods.HookProc observe = (code, message, data) =>
        {
            // In the x64 MSLLHOOKSTRUCT the pointer-sized extra info starts at byte 24.
            if (code < 0 || message != WM.WM_MOUSEMOVE || Marshal.ReadIntPtr(data, 24) != tag)
                return NativeMethods.CallNextHookEx(handle, code, message, data);
            try
            {
                proposed = Marshal.ReadInt32(data);
                if (samples++ == 0)
                    pass!.Park(new Point(proposed, Marshal.ReadInt32(data, 4)));
            }
            catch (Exception ex) { error = ex; }
            return 1;
        };

        void Move(int dx)
        {
            int prior = samples;
            NativeMethods.INPUT64 input = default;
            input.mi.dwFlags = (int)NativeMethods.MOUSEEVENTF.MOVE;
            input.mi.dx = dx;
            input.mi.dwExtraInfo = tag;
            Assert.AreEqual(1u, NativeMethods.SendInput64(1, ref input, Marshal.SizeOf<NativeMethods.INPUT64>()));
            Assert.IsTrue(SpinWait.SpinUntil(() => { Application.DoEvents(); return samples > prior; }, 1000));
            if (error != null) throw error;
        }

        try
        {
            handle = NativeMethods.SetWindowsHookEx(WM.WH_MOUSE_LL, observe, NativeMethods.GetModuleHandle(null), 0);
            Assert.AreNotEqual(0, handle);
            foreach (var mode in new[] { CursorMode.Edge4, CursorMode.Edge16, CursorMode.Freeze, CursorMode.Hybrid })
            foreach (int sign in new[] { -1, 1 })
            {
                var edge = new Point(sign < 0 ? bounds.Left : bounds.Right - 1, bounds.Top + bounds.Height / 2);
                var before = CursorEdge.Inset(bounds, edge, 1);
                Cursor.Position = before;
                Application.DoEvents();
                pass = new CursorPass(mode, (ID)2);
                samples = 0;
                Move(50 * sign);
                var expected = mode == CursorMode.Freeze ? before :
                    CursorEdge.Inset(bounds, edge, mode == CursorMode.Edge16 ? 16 : 4);
                Assert.AreEqual(expected, pass.Anchor, $"Wrong origin for {mode} on side {sign}");
                Assert.AreEqual(expected, Cursor.Position, $"Crossing overwrote {mode}");
                // Keep just the synthetic displacements in the runner's UI
                // diagnostics. Clipping can preserve direction but slow motion.
                var deltas = new List<int>();
                foreach (int direction in new[] { sign, sign, -sign, sign, -sign })
                {
                    Move(12 * direction);
                    deltas.Add(proposed - expected.X);
                    Assert.IsTrue((proposed - expected.X) * direction > 0, $"Lost direction for {mode} at {expected.X} with sample {proposed}.");
                    Assert.AreEqual(expected, Cursor.Position, $"Movement overwrote {mode}");
                }
                if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is string temp)
                    File.AppendAllText(Path.Combine(temp, "mwb-settings-stage-cursor.txt"),
                        $"{mode} side {sign}, inset {Math.Abs(edge.X - expected.X)}, deltas {string.Join(", ", deltas)}{Environment.NewLine}");
            }
        }
        finally
        {
            if (handle != 0) NativeMethods.UnhookWindowsHookEx(handle);
            GC.KeepAlive(observe);
            Cursor.Position = original;
        }
    }
}
