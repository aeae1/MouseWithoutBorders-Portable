// Licensed under the MIT license.
using System.Drawing;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class TrayHoverTests
{
    [TestMethod]
    public void StartupAndLateExplorerEventsCannotArmOverTheDesktop()
    {
        foreach (string host in new[] { "Progman", "WorkerW", "CabinetWClass", "", "Other" })
            Assert.IsFalse(TrayHover.IsTrayHost(host));
        foreach (string host in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland" })
            Assert.IsTrue(TrayHover.IsTrayHost(host));
        var p = new Point(-100, -800);
        uint pos = unchecked((uint)((p.Y << 16) | (p.X & 0xffff)));
        Assert.IsTrue(TrayHover.FreshMove(p, pos, int.MaxValue - 3, int.MinValue + 2));
        Assert.IsFalse(TrayHover.FreshMove(p, pos, 100, 1100));
        Assert.IsFalse(TrayHover.FreshMove(new Point(630, 370), pos, 1, 2));
        Assert.AreEqual(192, TrayHover.CardDpi(new Size(1280, 720), 192));
        Assert.AreEqual(144, TrayHover.CardDpi(new Size(2560, 1530), 144));
        Assert.AreEqual(96, TrayHover.CardDpi(new Size(1920, 1040), 96));
    }

    [TestMethod]
    public void OnlyDeliberateHoversShowAndLeavingClickingOrClosingTheTrayDisarms()
    {
        using var hover = new TrayHover();
        var icon = new Point(-700, 510);
        var moved = new Point(-699, 510);
        var hwnd = new IntPtr(2);
        Assert.IsFalse(hover.Ready(hwnd, icon, 1000, false));
        hover.Observe(hwnd, icon, 1001);
        hover.Observe(hwnd, moved, 1200);
        Assert.IsFalse(hover.Ready(hwnd, moved, 1300, false));
        Assert.IsTrue(hover.Ready(hwnd, moved, 1400, false));
        Assert.IsTrue(hover.Ready(hwnd, moved, 30000, false));
        Assert.IsFalse(hover.Ready(hwnd, icon, 30001, false));
        Assert.IsFalse(hover.Armed);
        hover.Observe(hwnd, icon, 31000);
        Assert.IsFalse(hover.Ready(hwnd, icon, 32000, true));
        Assert.IsFalse(hover.Armed);
        hover.Observe(hwnd, icon, 33000);
        Assert.IsFalse(hover.Ready(IntPtr.Zero, icon, 34000, false));
        Assert.IsFalse(hover.Armed);
    }

    [TestMethod]
    public void TaskbarOnAnySideAndOverflowStayInTheCorrectWorkArea()
    {
        foreach (var area in new[] { new Rectangle(-1920, -160, 1870, 1020), new Rectangle(0, -1080, 1920, 1032) })
        foreach (int dpi in new[] { 96, 120, 144, 192 })
        foreach (var at in new[] {
            new Point(area.Right - 30, area.Bottom + 20), new Point(area.Left + 20, area.Top - 20),
            new Point(area.Left - 20, area.Bottom - 26), new Point(area.Right + 20, area.Top + 40),
            new Point(area.Right - 115, area.Bottom - 160), new Point(area.Right - 220, area.Top + 480) })
        {
            var size = new Size(352 * dpi / 96, 342 * dpi / 96);
            var card = new Rectangle(TrayHover.Place(area, at, size, dpi), size);
            Assert.IsTrue(area.Contains(card));
            Assert.IsFalse(card.Contains(at));
        }
    }

    [STATestMethod]
    public void PopupCanRefreshWithoutActivatingOrTakingOverTheTaskbar()
    {
        using var popup = new TrayPopup();
        var active = System.Windows.Forms.Form.ActiveForm;
        var start = Screen.PrimaryScreen!.WorkingArea.Location;
        foreach (var h in new[] { 98, 172, 172, 225, 98 })
        {
            popup.Present(new Bitmap(352, h), start, 96);
            Application.DoEvents();
            Assert.IsTrue(popup.Visible);
            Assert.IsFalse(popup.ShowInTaskbar);
            Assert.AreEqual(new Size(352, h), popup.ClientSize);
            Assert.AreSame(active, System.Windows.Forms.Form.ActiveForm);
        }
    }

    [TestMethod]
    public void BadgesStayDistinctAndKeepTheConnectionArrows()
    {
        foreach (bool dark in new[] { false, true })
        foreach (bool online in new[] { false, true })
        foreach (int size in new[] { 16, 20, 24, 32 })
        {
            using var idle = TrayConnection.Draw(size, online, dark);
            using var active = TrayConnection.Draw(size, online, dark, TransferSignal.Active);
            using var error = TrayConnection.Draw(size, online, dark, TransferSignal.Failed);
            int blue = 0, red = 0;
            for (int y = 0; y < size; ++y)
            for (int x = 0; x < size; ++x)
            {
                var a = active.GetPixel(x, y);
                var b = error.GetPixel(x, y);
                if (a.A > 200 && a.B - a.R > 80) blue++;
                if (b.A > 200 && b.R - b.B > 80) red++;
                if (x < size / 4) Assert.AreEqual(idle.GetPixel(x, y), a);
            }
            Assert.IsTrue(blue > 5 && red > 5);
        }
    }
}
