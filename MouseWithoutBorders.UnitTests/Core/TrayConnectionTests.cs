// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class TrayConnectionTests
{
    [TestMethod]
    public void OnlyTheFinalDisconnectHasAVisualGracePeriod()
    {
        var tray = new TrayConnection();
        Assert.IsFalse(tray.Update(false, 0));
        Assert.IsTrue(tray.Update(true, 1));
        Assert.IsTrue(tray.Update(false, 100));
        Assert.IsTrue(tray.Update(false, 3099));
        Assert.IsTrue(tray.Update(true, 3100));
        Assert.IsTrue(tray.Update(false, 3200));
        Assert.IsTrue(tray.Update(false, 6199));
        Assert.IsFalse(tray.Update(false, 6200));
        Assert.IsTrue(tray.Update(true, 6201));
    }

    [TestMethod]
    public void HoverCountsEachOtherPcOnceAndFitsTheShellLimit()
    {
        string text = TrayConnection.Describe("PC", ["pc", "OFFICE", "Laptop", "", "office"], ["LAPTOP", "PC"]);
        StringAssert.Contains(text, "1 of 2 PCs connected");
        StringAssert.Contains(text, "✓ Laptop\n○ OFFICE");
        StringAssert.Contains(TrayConnection.Describe("PC", ["PC", null!], []), "No other PCs configured");
        var names = Enumerable.Range(1, 3).Select(n => n + new string('W', 80)).ToArray();
        string all = TrayConnection.Describe("PC", names, names);
        Assert.IsTrue(all.Length <= 127);
        StringAssert.Contains(all, "✓ 3");
    }

    [TestMethod]
    public void BothStatesKeepTheSameFootprintOnBothTaskbars()
    {
        foreach (int size in new[] { 16, 20, 24, 28, 32 })
        foreach (bool dark in new[] { false, true })
        {
            using var idle = TrayConnection.Draw(size, false, dark);
            using var active = TrayConnection.Draw(size, true, dark);
            var previews = Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS");
            if (!string.IsNullOrEmpty(previews))
            {
                Directory.CreateDirectory(previews);
                string theme = dark ? "dark" : "light";
                idle.Save(Path.Combine(previews, $"tray-{theme}-{size}-idle.png"), System.Drawing.Imaging.ImageFormat.Png);
                active.Save(Path.Combine(previews, $"tray-{theme}-{size}-live.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            int lime = 0;
            for (int y = 0; y < size; ++y)
            for (int x = 0; x < size; ++x)
            {
                var solid = idle.GetPixel(x, y);
                var filled = active.GetPixel(x, y);
                Assert.IsTrue(Math.Abs(solid.A - filled.A) < 12, $"Outline shifted at {size}px ({x}, {y})");
                if (filled.A > 200 && filled.R > 130 && filled.G > 210 && filled.B < 95 && solid.R < 85)
                    lime++;
            }
            Assert.IsTrue(lime > size, $"Lime fill lost at {size}px");
            using var icon = TrayConnection.CreateIcon(size, true, dark);
            Assert.AreEqual(size, icon.Width);
        }
    }

    [TestMethod]
    public void SilenceIsImmediateAndOptInSuppressesBurstsAndRepeatedMessages()
    {
        var gate = new NotificationGate();
        Assert.IsFalse(gate.Allow(false, "offline", 0));
        Assert.IsFalse(gate.Allow(true, " ", 0));
        Assert.IsTrue(gate.Allow(true, "offline", 0));
        Assert.IsFalse(gate.Allow(true, "online", 4999));
        Assert.IsTrue(gate.Allow(true, "online", 5000));
        Assert.IsFalse(gate.Allow(true, "offline", 59999));
        Assert.IsFalse(gate.Allow(false, "offline", 60000));
        Assert.IsTrue(gate.Allow(true, "offline", 60000));
    }
}
