// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.

using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MouseWithoutBorders.UnitTests;

[TestClass, DoNotParallelize]
public sealed class SelectionContentTests
{
    private static DataObject TextData(string text)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, false, text);
        return data;
    }

    [STATestMethod]
    public void BrowserSelectionPreservesUnicodeButDropsOtherFormats()
    {
        const string original = "  Καλημέρα\t🙂\r\n第二行\nA\u0301  ";
        var source = TextData(original);
        source.SetData(DataFormats.Html, false, "<b>other</b>");
        source.SetData(DataFormats.Rtf, false, "other");
        var captured = SelectionContent.TryCapture(source, false);
        Assert.IsNotNull(captured);
        Assert.IsFalse(captured.IsPicture);
        source.SetData(DataFormats.UnicodeText, false, "changed");
        byte[] payload = captured.Encode();
        var received = SelectionContent.Decode(payload);
        Assert.IsNotNull(received);
        payload[0] ^= 1;
        CollectionAssert.AreEqual(captured.Encode(), received.Encode());

        var output = received.CreateDataObject();
        CollectionAssert.AreEqual(new[] { DataFormats.UnicodeText }, output.GetFormats(false));
        Assert.IsTrue(output.TryGetData(DataFormats.UnicodeText, false, out string? actual));
        Assert.AreEqual(original, actual);
        SelectionContent.DisposeDataObject(output);

        using var preview = received.RenderPreview();
        Assert.AreEqual(PixelFormat.Format32bppPArgb, preview.PixelFormat);
        Assert.IsTrue(preview.GetPixel(2, 2).A is > 0 and < 255);
    }

    [STATestMethod]
    public void RejectsFileLinkAndVirtualFileDragsEvenIfTheyAlsoCarryText()
    {
        foreach (string format in new[]
        {
            "FileName", "FileNameW", "FileGroupDescriptor", "FileGroupDescriptorW", "FileContents",
            "UniformResourceLocatorW", "UniformResourceLocator", "text/uri-list",
        })
        {
            var source = TextData("a title");
            source.SetData(format, false, "irrelevant");
            Assert.IsNull(SelectionContent.TryCapture(source, true), format);
        }

        var files = TextData("a title");
        files.SetData(DataFormats.FileDrop, false, new[] { @"C:\sample.png" });
        using var bitmap = new Bitmap(5, 5);
        files.SetData(DataFormats.Bitmap, false, bitmap);
        Assert.IsNull(SelectionContent.TryCapture(files, true));
        var htmlOnly = new DataObject();
        htmlOnly.SetData(DataFormats.Html, false, "<img src='https://example.org/x.png'>");
        Assert.IsNull(SelectionContent.TryCapture(htmlOnly, true));
        Assert.IsNull(SelectionContent.TryCapture(null, true));
    }

    [STATestMethod]
    public void RejectsInvalidTextAndCapsUtf8SizeIncludingTheHeader()
    {
        foreach (string text in new[] { "", " \r\n", "a\0b", "\uD800", "https://example.org/x", "file:///c:/x" })
            Assert.IsNull(SelectionContent.TryCapture(TextData(text), true));

        int limit = SelectionContent.MaxBytes - 16;
        var max = SelectionContent.TryCapture(TextData(new string('x', limit)), false);
        Assert.IsNotNull(max);
        Assert.AreEqual(SelectionContent.MaxBytes, max.Encode().Length);
        Assert.IsNotNull(SelectionContent.Decode(max.Encode()));
        Assert.IsNull(SelectionContent.TryCapture(TextData(new string('x', limit + 1)), false));
        Assert.IsNull(SelectionContent.TryCapture(TextData(new string('漢', limit / 3 + 1)), false));
    }

    [STATestMethod]
    public void DecoderRejectsBadHeadersLengthsUtf8AndNullCharacters()
    {
        var message = SelectionContent.TryCapture(TextData("hello"), false).Encode();
        Assert.IsNull(SelectionContent.Decode(null));
        Assert.IsNull(SelectionContent.Decode(new byte[SelectionContent.MaxBytes + 1]));
        for (int i = 0; i < message.Length; i++) Assert.IsNull(SelectionContent.Decode(message[..i]));

        foreach (int index in new[] { 0, 3, 4, 8, 12, 16 })
        {
            byte[] invalid = (byte[])message.Clone();
            invalid[index] = 0xFF;
            Assert.IsNull(SelectionContent.Decode(invalid));
        }

        message[^1] = 0;
        Assert.IsNull(SelectionContent.Decode(message));
    }

    [STATestMethod]
    public void BitmapCaptureIsOptInAndDetachedFromTheSource()
    {
        var source = TextData("https://example.org/picture.png");
        var original = new Bitmap(300, 150);
        using (var g = Graphics.FromImage(original)) g.Clear(Color.RoyalBlue);
        original.SetPixel(11, 16, Color.Orange);
        source.SetData(DataFormats.Bitmap, false, original);
        Assert.IsNull(SelectionContent.TryCapture(source, false));
        var capture = SelectionContent.TryCapture(source, true);
        Assert.IsNotNull(capture);
        original.SetPixel(11, 16, Color.Red);
        original.Dispose();

        var received = SelectionContent.Decode(capture.Encode());
        Assert.IsNotNull(received);
        Assert.IsTrue(received.IsPicture);
        var output = received.CreateDataObject();
        try
        {
            CollectionAssert.AreEqual(new[] { DataFormats.Bitmap }, output.GetFormats(false));
            Assert.IsTrue(output.TryGetData(DataFormats.Bitmap, false, out Bitmap? image));
            Assert.IsNotNull(image);
            Assert.AreEqual(new Size(300, 150), image.Size);
            Assert.AreEqual(Color.Orange.ToArgb(), image.GetPixel(11, 16).ToArgb());
            Assert.AreEqual(Color.RoyalBlue.ToArgb(), image.GetPixel(16, 11).ToArgb());
        }
        finally
        {
            SelectionContent.DisposeDataObject(output);
        }

        using var preview = received.RenderPreview();
        Assert.AreEqual(PixelFormat.Format32bppPArgb, preview.PixelFormat);
        Assert.AreEqual(new Size(150, 75), preview.Size);
        Assert.IsTrue(preview.GetPixel(50, 50).A is > 0 and < 255);
    }

    [STATestMethod]
    public void AcceptsBoundedInMemoryPngWithoutReadingUrlsOrMovingTheStream()
    {
        using var bitmap = new Bitmap(8, 12);
        using var png = new MemoryStream();
        bitmap.Save(png, ImageFormat.Png);
        png.Position = 3;
        var source = TextData("https://example.org/image.png");
        source.SetData("PNG", false, png);
        var image = SelectionContent.TryCapture(source, true);
        Assert.IsNotNull(image);
        Assert.IsTrue(image.IsPicture);
        Assert.AreEqual(3L, png.Position);

        var mime = new DataObject();
        mime.SetData("image/png", false, png.ToArray());
        Assert.IsNotNull(SelectionContent.TryCapture(mime, true));
        byte[] over = png.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(over.AsSpan(16), int.MaxValue);
        source.SetData("PNG", false, over);
        Assert.IsNull(SelectionContent.TryCapture(source, true));
        source.SetData("PNG", false, new byte[SelectionContent.MaxBytes + 1]);
        Assert.IsNull(SelectionContent.TryCapture(source, true));
        source.SetData("PNG", false, new byte[] { 1, 2, 3 });
        Assert.IsNull(SelectionContent.TryCapture(source, true));
    }

    [STATestMethod]
    public void RejectsOversizedRasterEvenWhenHighlyCompressible()
    {
        var data = new DataObject();
        using var wide = new Bitmap(2049, 1);
        using var large = new Bitmap(2048, 1025);
        foreach (Bitmap image in new[] { wide, large })
        {
            data.SetData(DataFormats.Bitmap, false, image);
            Assert.IsNull(SelectionContent.TryCapture(data, true));
        }
    }

    [STATestMethod]
    public void RejectsMalformedCompressedPicturesAndTrailingBytes()
    {
        using var image = new Bitmap(64, 64);
        var source = new DataObject();
        source.SetData(DataFormats.Bitmap, false, image);
        var encoded = SelectionContent.TryCapture(source, true).Encode();
        Assert.IsNotNull(SelectionContent.Decode(encoded));
        foreach (int width in new[] { int.MinValue, 0, 1, 65, 2049, int.MaxValue })
        {
            var invalid = (byte[])encoded.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(invalid.AsSpan(8), width);
            Assert.IsNull(SelectionContent.Decode(invalid));
        }

        foreach (var invalid in new[] { encoded[..^1], encoded.Append((byte)0).ToArray() })
        {
            BinaryPrimitives.WriteInt32LittleEndian(invalid.AsSpan(4), invalid.Length - 16);
            Assert.IsNull(SelectionContent.Decode(invalid));
        }
    }
}
