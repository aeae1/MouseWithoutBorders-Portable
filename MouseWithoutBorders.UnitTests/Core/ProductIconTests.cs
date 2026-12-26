// Licensed under the MIT license.
using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class ProductIconTests
{
    [TestMethod]
    public void ProductIconUsesFlatWindowAndDimensionalDesktopArtwork()
    {
        using var window = StandaloneBranding.CreateProductIcon();
        Assert.AreEqual(new Size(32, 32), window.Size);
        foreach (int size in new[] { 16, 20, 24, 32, 40, 48, 64, 128 })
        {
            using var image = StandaloneBranding.CreateProductIconBitmap(new Size(size, size));
            CheckFrame(image, size);
        }
    }

    [TestMethod]
    public void ExplorerGetsFullResolutionTransparentArtwork()
    {
        // The ICO directory encodes 256 as zero. System.Drawing.Icon can
        // select 128 instead, so decode the actual shell frame directly.
        using var source = typeof(StandaloneBranding).Assembly.GetManifestResourceStream("MouseWithoutBorders.PineLime.ico");
        Assert.IsNotNull(source);
        using var reader = new BinaryReader(source);
        source.Position = 4;
        int count = reader.ReadUInt16();
        Assert.AreEqual(9, count);
        int offset = Enumerable.Range(0, count).Select(i => 6 + i * 16).Single(pos =>
        {
            source.Position = pos;
            return reader.ReadUInt16() == 0;
        });
        source.Position = offset + 8;
        int length = reader.ReadInt32();
        source.Position = reader.ReadUInt32();
        using var frame = new MemoryStream(reader.ReadBytes(length));
        using var image = new Bitmap(frame);
        CheckFrame(image, 256);
    }

    private static void CheckFrame(Bitmap image, int size)
    {
        Assert.AreEqual(new Size(size, size), image.Size);
        Assert.AreEqual(0, (int)image.GetPixel(0, 0).A);
        var pine = image.GetPixel(size / 4, size / 2);
        var lime = image.GetPixel(size * 3 / 4, size / 2);
        Assert.IsTrue(pine.A > 230 && pine.G > pine.B && pine.B > pine.R, $"Pine arrow at {size}px");
        Assert.IsTrue(lime.A > 230 && lime.G > lime.R && lime.R > 100 && lime.B < 60, $"Lime arrow at {size}px");
        Assert.AreEqual(size <= 40, lime.R > 140, $"Wrong variant at {size}px");
    }
}
