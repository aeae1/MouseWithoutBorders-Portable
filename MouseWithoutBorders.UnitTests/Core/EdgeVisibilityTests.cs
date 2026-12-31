// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using NativeMethods = MouseWithoutBorders.Class.NativeMethods;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class EdgeVisibilityTests
{
    private const int ExStyle = -20, Topmost = 0x8, NoActivate = 0x08000000, Transparent = 0x20;
    private const uint KeepFocus = 0x10, KeepOwnerOrder = 0x200;
    private static readonly EdgeLook Look = EdgeLook.Default with { Enabled = true };
    private static readonly EdgeCue Rest = new(CueKind.Push, "Right", 32768, 0, 0, 0, 150) { ApproachPx = 30 };

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true)]
    private static extern int GetStyle(IntPtr window, int index);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr process, uint flags);

    private static Rectangle Bounds(IntPtr window)
    {
        Assert.IsTrue(NativeMethods.GetWindowRect(window, out var rect));
        return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    private static void AssertShown(EdgeOverlay overlay, Rectangle expected)
    {
        Assert.IsTrue(overlay.IsHandleCreated && overlay.Visible);
        var window = overlay.Handle;
        Assert.IsTrue(IsWindowVisible(window));
        Assert.IsFalse(IsIconic(window));
        const int required = Topmost | NoActivate | Transparent;
        Assert.AreEqual(required, GetStyle(window, ExStyle) & required);
        Assert.AreEqual(expected, Bounds(window));
        // Only inspect this test thread. A shared desktop can change foreground apps.
        Assert.AreNotEqual(window, GetActiveWindow());
    }

    private static void Demote(IntPtr window)
    {
        Assert.IsTrue(NativeMethods.SetWindowPos(window, new IntPtr(-2), 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | KeepFocus | KeepOwnerOrder));
        Assert.AreEqual(0, GetStyle(window, ExStyle) & Topmost);
    }

    // Change only the HWND. The pointer, pressure, color and layout remain
    // identical across the interruption, including the first recovery tick.
    private static void Exercise(Action<IntPtr> interrupt, int repetitions = 1, Action<IntPtr>? afterRepair = null)
    {
        using var overlay = new EdgeOverlay();
        var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        var expected = EdgeOverlay.RegionFor(screen, Rest.Anchor(screen), Rest.Side, Look);
        bool Render(long t) => overlay.Render(Rest with { At = t }, Look, t, screen, resting: true);
        Assert.IsTrue(Render(100));
        AssertShown(overlay, expected);
        Assert.IsFalse(Render(115));
        bool activated = false;
        overlay.Activated += (_, _) => activated = true;
        for (int i = 0; i < repetitions; ++i)
        {
            interrupt(overlay.Handle);
            long now = 615L + i * 515L; // 500 ms after the previous frozen tick.
            Render(now);
            AssertShown(overlay, expected);
            afterRepair?.Invoke(overlay.Handle);
            Assert.IsFalse(activated, "Recovering the glow activated its window.");
            Assert.IsFalse(Render(now + 15), "A repaired, stationary glow should freeze again.");
        }
    }

    [STATestMethod]
    public void RestingGlowRecoversAfterLosingTopmost() => Exercise(Demote);

    private sealed class Cover : System.Windows.Forms.Form
    {
        protected override bool ShowWithoutActivation => true;
    }

    // Compare the two test windows directly. Other desktop windows may
    // exist between them and neither window needs to be the foreground app.
    private static bool Above(IntPtr upper, IntPtr lower)
    {
        for (int i = 0; i < 512 && lower != IntPtr.Zero; ++i)
        {
            lower = GetWindow(lower, 3); // GW_HWNDPREV
            if (lower == upper) return true;
        }
        return false;
    }

    private static void CoverGlow(bool topmost)
    {
        using var cover = new Cover
        {
            FormBorderStyle = System.Windows.Forms.FormBorderStyle.None,
            StartPosition = System.Windows.Forms.FormStartPosition.Manual,
            ShowInTaskbar = false,
            TopMost = topmost,
        };
        Exercise(window =>
        {
            var region = Bounds(window);
            if (!topmost) Demote(window);
            cover.Bounds = region;
            cover.Show();
            Assert.IsTrue(NativeMethods.SetWindowPos(cover.Handle, topmost ? NativeMethods.HWND_TOPMOST : IntPtr.Zero,
                region.Left, region.Top, region.Width, region.Height, KeepFocus | KeepOwnerOrder));
            Assert.IsTrue(IsWindowVisible(cover.Handle));
            Assert.AreEqual(region, Bounds(cover.Handle));
            Assert.AreEqual(topmost, (GetStyle(cover.Handle, ExStyle) & Topmost) != 0);
            Assert.AreEqual(topmost, (GetStyle(window, ExStyle) & Topmost) != 0);
            Assert.IsTrue(Above(cover.Handle, window), "The test cover must start above the glow.");
        }, afterRepair: window =>
        {
            Assert.IsTrue(IsWindowVisible(cover.Handle));
            Assert.IsTrue(Above(window, cover.Handle), "The glow is still behind the covering window.");
        });
    }

    [STATestMethod]
    public void RestingGlowRecoversAboveAnOrdinaryWindow() => CoverGlow(false);

    [STATestMethod]
    public void RestingGlowRecoversAboveAnotherTopmostWindowEvenWithTopmostStyleIntact() => CoverGlow(true);

    [STATestMethod]
    public void RestingGlowRecoversAfterNativeHide() => Exercise(window =>
    {
        NativeMethods.ShowWindow(window, 0); // SW_HIDE
        Assert.IsFalse(IsWindowVisible(window));
    });

    [STATestMethod]
    public void RestingGlowRecoversAfterNativeMinimize() => Exercise(window =>
    {
        NativeMethods.ShowWindow(window, 7); // SW_SHOWMINNOACTIVE
        Assert.IsTrue(IsIconic(window));
    });

    [STATestMethod]
    public void RestingGlowRecoversAfterNativeDisplacement() => Exercise(window =>
    {
        var original = Bounds(window);
        Assert.IsTrue(NativeMethods.SetWindowPos(window, IntPtr.Zero, original.Left - 30, original.Top + 10, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | KeepFocus | KeepOwnerOrder));
        Assert.AreNotEqual(original, Bounds(window));
    });

    [STATestMethod]
    public void RepeatedNativeRecoveryKeepsWindowAndGdiResourcesBounded()
    {
        using var process = Process.GetCurrentProcess();
        (uint Gdi, uint User) Count() => (GetGuiResources(process.Handle, 0), GetGuiResources(process.Handle, 1));
        Exercise(Demote, 3); // Warm the UI and drawing caches.
        var before = Count();
        Assert.IsTrue(before.Gdi > 0 && before.User > 0);
        Exercise(Demote, 48);
        var after = Count();
        Assert.IsTrue(after.Gdi <= before.Gdi + 6 && after.User <= before.User + 4,
            $"48 repairs, GDI {before.Gdi} to {after.Gdi}, USER {before.User} to {after.User}.");
    }
}
