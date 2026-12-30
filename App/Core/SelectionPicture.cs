// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MouseWithoutBorders;

// Only compressed BGRA pixels cross the network. The peer never hands a
// sender-supplied image file, metadata, or object graph to a native decoder.
internal sealed class SelectionPicture
{
    private const int MaxSide = 2048;
    private const int MaxPixels = 2 * 1024 * 1024;
    private readonly byte[] pixels;

    private SelectionPicture(int width, int height)
    {
        Width = width;
        Height = height;
        pixels = new byte[width * height * 4];
    }

    internal int Width { get; }
    internal int Height { get; }

    private static bool ValidSize(int width, int height) =>
        width is > 0 and <= MaxSide && height is > 0 and <= MaxSide && width * height <= MaxPixels;

    internal static SelectionPicture TryCapture(IDataObject data)
    {
        // The source owns its bitmap or stream. Do not retain, seek or dispose it.
        if (data.GetDataPresent(DataFormats.Bitmap, false) &&
            data.TryGetData(DataFormats.Bitmap, false, out Bitmap bitmap) && bitmap != null)
        {
            return FromImage(bitmap);
        }

        foreach (string format in new[] { "PNG", "image/png" })
        {
            if (!data.GetDataPresent(format, false)) continue;
            if (data.TryGetData(format, false, out MemoryStream stream) &&
                stream != null && stream.Length <= SelectionContent.MaxBytes)
            {
                return FromPng(stream.ToArray());
            }

            if (data.TryGetData(format, false, out byte[] bytes) &&
                bytes != null && bytes.Length <= SelectionContent.MaxBytes)
            {
                return FromPng((byte[])bytes.Clone());
            }
        }

        return null;
    }

    private static SelectionPicture FromPng(byte[] bytes)
    {
        // Validate dimensions before decoding even the local drag source.
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (bytes.Length < 45 || !bytes.AsSpan(0, 8).SequenceEqual(signature) ||
            BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(8)) != 13 ||
            !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8)) return null;

        int width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16));
        int height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20));
        if (!ValidSize(width, height)) return null;

        // Keep a single raster only, skipping optional chunks such as profiles
        // and compressed text. Reject duplicate headers and malformed lengths.
        using var png = new MemoryStream(bytes.Length);
        png.Write(bytes, 0, 33);
        for (int offset = 33; offset <= bytes.Length - 12;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(offset));
            if (length < 0 || length > bytes.Length - offset - 12) return null;
            var kind = bytes.AsSpan(offset + 4, 4);
            bool end = kind.SequenceEqual("IEND"u8);
            if (kind.SequenceEqual("PLTE"u8) || kind.SequenceEqual("tRNS"u8) || kind.SequenceEqual("IDAT"u8) || end)
            {
                png.Write(bytes, offset, length + 12);
            }
            else if ((kind[0] & 0x20) == 0) return null;

            offset += length + 12;
            if (!end) continue;
            if (length != 0) return null;
            png.Position = 0;
            using var image = Image.FromStream(png, false, true);
            return image.Width == width && image.Height == height ? FromImage(image) : null;
        }

        return null;
    }

    private static SelectionPicture FromImage(Image image)
    {
        int width = image.Width, height = image.Height;
        if (!ValidSize(width, height)) return null;
        using var raster = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(raster))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(image, new Rectangle(0, 0, width, height), 0, 0, width, height, GraphicsUnit.Pixel);
        }

        var result = new SelectionPicture(width, height);
        result.CopyPixels(raster, ImageLockMode.ReadOnly);
        return result;
    }

    internal bool TryEncode(Span<byte> target, out int length) =>
        BrotliEncoder.TryCompress(pixels, target, out length, quality: 2, window: 20);

    internal static SelectionPicture Decode(ReadOnlySpan<byte> bytes, int width, int height)
    {
        if (!ValidSize(width, height)) return null;
        var result = new SelectionPicture(width, height);
        using var decoder = new BrotliDecoder();
        var status = decoder.Decompress(bytes, result.pixels, out int consumed, out int written);
        return status == OperationStatus.Done && consumed == bytes.Length && written == result.pixels.Length ? result : null;
    }

    // Always lock a bitmap we allocated ourselves, never one owned by a drag source.
    private void CopyPixels(Bitmap bitmap, ImageLockMode mode)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, Width, Height), mode, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < Height; y++)
            {
                IntPtr row = data.Scan0 + y * data.Stride;
                if (mode == ImageLockMode.ReadOnly) Marshal.Copy(row, pixels, y * Width * 4, Width * 4);
                else Marshal.Copy(pixels, y * Width * 4, row, Width * 4);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    internal Bitmap CreateBitmap()
    {
        var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        CopyPixels(bitmap, ImageLockMode.WriteOnly);
        return bitmap;
    }

    internal Bitmap RenderPreview()
    {
        float ratio = Math.Min(1f, Math.Min(150f / Width, 100f / Height));
        int width = Math.Max(1, (int)Math.Round(Width * ratio));
        int height = Math.Max(1, (int)Math.Round(Height * ratio));
        using var image = CreateBitmap();
        var result = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(result);
        g.Clear(Color.Transparent);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var attributes = new ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY);
        attributes.SetColorMatrix(new ColorMatrix { Matrix33 = 0.72f });
        g.DrawImage(image, new Rectangle(0, 0, width, height), 0, 0, Width, Height, GraphicsUnit.Pixel, attributes);
        return result;
    }
}
