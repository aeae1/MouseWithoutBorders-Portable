// Licensed under the MIT license.
using System.Drawing;
using System.Drawing.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using WindowsClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class ClipboardPictureTests
{
    private static readonly ClipboardSample Flat = new(0x1234ABCD, 640 * 360, 3);
    private static readonly ClipboardSample Detail = new(int.MaxValue, 1280 * 720, 4);

    private static void CheckPng(Bitmap bitmap, ClipboardSample sample)
    {
        using var buffer = new MemoryStream();
        bitmap.Save(buffer, ImageFormat.Png);
        if (sample.Pattern == 3)
            Assert.IsTrue(buffer.Length <= 3072, $"Flat PNG was {buffer.Length} bytes.");
        else
            Assert.IsTrue(buffer.Length > 1024 * 1024 && buffer.Length < 8 * 1024 * 1024,
                $"Detailed PNG was {buffer.Length} bytes.");
        buffer.Position = 0;
        using var decoded = new Bitmap(buffer);
        Assert.IsTrue(ClipboardPicture.TrySample(decoded, out var parsed));
        Assert.AreEqual(sample, parsed);
        Assert.IsTrue(ClipboardPicture.Matches(decoded, sample));
    }

    [TestMethod]
    public void GeneratedPngsExerciseBothRoutesAndVerifyEveryPixel()
    {
        foreach (var sample in new[] { Flat, Detail })
        {
            using var image = ClipboardPicture.Generate(sample);
            Assert.AreEqual(sample.Pattern == 3 ? new Size(640, 360) : new Size(1280, 720), image.Size);
            CheckPng(image, sample);
            Color last = image.GetPixel(image.Width - 1, image.Height - 1);
            image.SetPixel(image.Width - 1, image.Height - 1, Color.FromArgb(64, last));
            Assert.IsTrue(ClipboardPicture.Matches(image, sample), "Changing only alpha must be harmless.");
            image.SetPixel(image.Width - 1, image.Height - 1, Color.FromArgb(last.R ^ 1, last.G, last.B));
            Assert.IsTrue(ClipboardPicture.TrySample(image, out var parsed));
            Assert.AreEqual(sample, parsed);
            Assert.IsFalse(ClipboardPicture.Matches(image, sample));
        }
    }

    [TestMethod]
    public void RejectsNonSamplesWrongDimensionsAndCorruptMarkers()
    {
        foreach (var invalid in new[]
        {
            Flat with { Token = 0 }, Detail with { Token = -1 }, Flat with { Pattern = 2 },
            Detail with { Pattern = 5 }, Flat with { Characters = Flat.Characters - 1 },
            Detail with { Characters = Flat.Characters },
        })
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => ClipboardPicture.Generate(invalid));

        Assert.IsFalse(ClipboardPicture.TrySample(null!, out _));
        using var blank = new Bitmap(640, 360);
        Assert.IsFalse(ClipboardPicture.TrySample(blank, out _));
        using var genuine = ClipboardPicture.Generate(Flat with { Token = 1 });
        using var cropped = genuine.Clone(new Rectangle(0, 0, 640, 359), PixelFormat.Format32bppArgb);
        Assert.IsFalse(ClipboardPicture.TrySample(cropped, out _));
        Assert.IsFalse(ClipboardPicture.Matches(genuine, Flat));
        foreach (int x in new[] { 0, 32, 64 })
        {
            var original = genuine.GetPixel(x, 0);
            genuine.SetPixel(x, 0, original.R < 128 ? Color.White : Color.Black);
            Assert.IsFalse(ClipboardPicture.TrySample(genuine, out _));
            genuine.SetPixel(x, 0, original);
        }
        genuine.SetPixel(32, 0, Color.Black);
        genuine.SetPixel(64, 0, Color.White);
        Assert.IsFalse(ClipboardPicture.TrySample(genuine, out _), "Token zero is invalid even with its complement.");
    }

    [TestMethod]
    public Task WindowsClipboardPreservesBothSamplesThroughPngEncoding() => ClipboardTestDesktop.Run(WindowsClipboardPreservesBothSamplesThroughPngEncodingCore);

    private static void WindowsClipboardPreservesBothSamplesThroughPngEncodingCore()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            System.Diagnostics.Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");
        try
        {
            foreach (var sample in new[] { Flat, Detail })
            {
                using var source = ClipboardPicture.Generate(sample);
                WindowsClipboard.SetImage(source);
                using var received = WindowsClipboard.GetImage() as Bitmap;
                Assert.IsNotNull(received);
                Assert.IsTrue(ClipboardPicture.Matches(received, sample));
                CheckPng(received, sample);
            }
        }
        finally { WindowsClipboard.Clear(); }
    }
}
