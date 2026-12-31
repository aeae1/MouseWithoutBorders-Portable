// Licensed under the MIT license.
using System.Drawing;
using System.Drawing.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class TrayCardTests
{
    private static readonly TrayDesk Desk = new("NET", ["lenovo", "net", "laptop", "studio"], false, ["LENOVO", "laptop"]);
    private static readonly TransferLine Send = new("Sending to lenovo", "", "2.4 GB left", "82 MB/s", "ETA ~30s", 70, true, false, false);
    private static readonly TransferLine Receive = new("Receiving from laptop", "", "1.0 GB left", "64 MB/s", "ETA ~16s", 50, false, false, false);
    private static readonly TransferLine Failure = new("Transfer from laptop failed", "", "", "", "", 0, false, false, true);

    private static void Preview(Bitmap frame, string sample, bool dark, int dpi)
    {
        string? folder = Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS");
        if (string.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        frame.Save(Path.Combine(folder, $"tray-card-{(dark ? "dark" : "light")}-{dpi}-{sample}.png"), ImageFormat.Png);
    }

    [TestMethod]
    public void TransferAndFailureDetailsKeepExactlyTheSameDeskBelow()
    {
        foreach (int dpi in new[] { 96, 120, 144, 192 })
        foreach (bool dark in new[] { false, true })
        {
            using var idle = TrayCard.Draw(Desk, TransferActivitySnapshot.Empty, dark, dpi);
            Assert.AreEqual(352 * dpi / 96, idle.Width);
            Assert.AreEqual(PixelFormat.Format32bppRgb, idle.PixelFormat);
            Preview(idle, "idle", dark, dpi);
            var cases = new (string Name, TransferActivitySnapshot Activity)[]
            {
                ("sending", new(TransferSignal.Active, "", [Send])),
                ("both", new(TransferSignal.Active, "", [Send, Receive])),
                ("failed", new(TransferSignal.Failed, "", [Failure])),
                ("mixed", new(TransferSignal.Failed, "", [Failure, Send])),
            };
            foreach (var sample in cases)
            {
                using var frame = TrayCard.Draw(Desk, sample.Activity, dark, dpi);
                Assert.AreEqual(idle.Width, frame.Width);
                int offset = frame.Height - idle.Height;
                Assert.IsTrue(offset > 0);
                // Compare the body below the divider, including text and layout, at native scale.
                for (int y = 8; y < idle.Height - 3; y += 4)
                for (int x = 4; x < idle.Width - 4; x += 4)
                {
                    Assert.AreEqual(idle.GetPixel(x, y).ToArgb(), frame.GetPixel(x, y + offset).ToArgb());
                }
                if (dpi == 96) Preview(frame, sample.Name, dark, dpi);
            }
        }
    }

    [TestMethod]
    public void LongNamesGapsDuplicatesAndInterruptedTransfersFitBothRows()
    {
        var desk = new TrayDesk("net", ["DESKTOP-AB12345", null!, "net", "DESKTOP-AB12346"], true, ["NET", "deskTop-AB12345", "EXTRA"]);
        var waiting = Send with { Title = "Sending to DESKTOP-AB12345", Status = "Waiting for connection", Muted = true, Queued = 3 };
        var checking = Receive with { Title = "Receiving from DESKTOP-AB12346", Status = "Verifying…", Percent = 100, Remaining = "2 GB transferred" };
        var activity = new TransferActivitySnapshot(TransferSignal.Active, "", [waiting, checking], 2);
        foreach (bool dark in new[] { false, true })
        {
            using var two = TrayCard.Draw(desk, activity, dark, 96);
            using var one = TrayCard.Draw(desk with { TwoRows = false }, activity, dark, 96);
            using var duplicate = TrayCard.Draw(desk with { Slots = ["DESKTOP-AB12345", "desktop-ab12345", "net", "DESKTOP-AB12346"],
                Online = ["DESKTOP-AB12345"] }, activity, dark, 96);
            Assert.AreEqual(one.Height + 53, two.Height);
            for (int y = 3; y < two.Height; y += 4)
            for (int x = 3; x < two.Width; x += 4)
                Assert.AreEqual(two.GetPixel(x, y).ToArgb(), duplicate.GetPixel(x, y).ToArgb());
            Preview(two, "waiting", dark, 96);
            Preview(one, "gap", dark, 96);
            using var solo = TrayCard.Draw(new TrayDesk("net", [], false, []), TransferActivitySnapshot.Empty, dark, 96);
            Assert.AreEqual(98, solo.Height);
            Preview(solo, "solo", dark, 96);
        }
    }

    [TestMethod]
    public void LightTextBlendsWithItsActualBackground()
    {
        if (System.Windows.Forms.SystemInformation.HighContrast) return;
        using var frame = TrayCard.Draw(Desk, TransferActivitySnapshot.Empty, false, 96);
        int ink = 0;
        for (int y = 8; y < 34; ++y)
        for (int x = 12; x < 168; ++x)
        {
            var pixel = frame.GetPixel(x, y);
            if (pixel.R < 150) ink++;
            Assert.IsTrue(pixel.R >= 20 && pixel.G >= 33 && pixel.B >= 41,
                $"Unexpected dark fringe at ({x},{y}) {pixel}");
        }
        Assert.IsTrue(ink > 40);
    }

    [TestMethod]
    public void ProgressBarStartsAtZeroAndClampsAtBothEnds()
    {
        Bitmap Render(int percent) => TrayCard.Draw(Desk, new(TransferSignal.Active, "", [Send with { Percent = percent }]), true, 96);
        using var empty = Render(-5);
        using var partial = Render(50);
        using var full = Render(120);
        int X(int x, Bitmap bitmap) => bitmap.GetPixel(x, 38).ToArgb();
        Assert.AreNotEqual(X(90, empty), X(90, full));
        Assert.AreEqual(X(90, full), X(90, partial));
        Assert.AreEqual(X(270, empty), X(270, partial));
    }
}
