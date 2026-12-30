// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.

using System;
using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text;
using System.Windows.Forms;

namespace MouseWithoutBorders;

// An immutable, detached copy of one selection. No reference to the source
// application's OLE object, file paths, URLs or the Windows clipboard.
internal sealed class SelectionContent
{
    internal const int MaxBytes = 256 * 1024;

    // Four-byte versioned type, payload byte count, width and height (LE).
    private const int HeaderSize = 16;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly byte[] encoded;
    private readonly string text;
    private readonly SelectionPicture picture;

    private SelectionContent(byte[] encoded, string text, SelectionPicture picture)
    {
        this.encoded = encoded;
        this.text = text;
        this.picture = picture;
    }

    internal bool IsPicture => picture != null;

    internal static SelectionContent TryCapture(IDataObject data, bool pictures)
    {
        if (data == null) return null;

        try
        {
            bool Has(string format) => data.GetDataPresent(format, false);
            // Explorer can offer a text representation or a thumbnail as well.
            // Leave all physical file drops to the normal file transfer path.
            if (Has(DataFormats.FileDrop) || Has("FileNameW") || Has("FileName")) return null;

            if (Has(DataFormats.Bitmap) || Has("PNG") || Has("image/png"))
            {
                if (!pictures) return null;
                var image = SelectionPicture.TryCapture(data);
                if (image == null) return null;
                byte[] buffer = new byte[MaxBytes];
                if (!image.TryEncode(buffer.AsSpan(HeaderSize), out int count)) return null;
                Array.Resize(ref buffer, HeaderSize + count);
                "IMG1"u8.CopyTo(buffer);
                WriteHeader(buffer, image.Width, image.Height);
                return new SelectionContent(buffer, null, image);
            }

            // Never turn a virtual file or browser link into a drag of its
            // title or URL. No FileContents requests or HTML interpretation.
            if (Has("FileGroupDescriptorW") || Has("FileGroupDescriptor") || Has("FileContents") ||
                Has("UniformResourceLocatorW") || Has("UniformResourceLocator") || Has("text/uri-list") ||
                Has(DataFormats.Dib) || Has("DeviceIndependentBitmapV5") ||
                !Has(DataFormats.UnicodeText) ||
                !data.TryGetData(DataFormats.UnicodeText, false, out string value) || !ValidText(value)) return null;

            int size = Utf8.GetByteCount(value);
            if (size > MaxBytes - HeaderSize) return null;
            byte[] bytes = new byte[HeaderSize + size];
            "TXT1"u8.CopyTo(bytes);
            WriteHeader(bytes, 0, 0);
            Utf8.GetBytes(value.AsSpan(), bytes.AsSpan(HeaderSize));
            return new SelectionContent(bytes, value, null);
        }
        catch (Exception)
        {
            // Drag sources can disappear or fail delayed rendering mid-read.
            // Never throw back into OLE or fall back to another representation.
            return null;
        }
    }

    private static bool ValidText(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxBytes - HeaderSize || value.Contains('\0')) return false;
        string trimmed = value.Trim();
        return !Uri.TryCreate(trimmed, UriKind.Absolute, out Uri uri) ||
               !(uri.IsFile || uri.Scheme is "http" or "https" or "ftp" or "data" or "mailto");
    }

    private static void WriteHeader(byte[] bytes, int width, int height)
    {
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - HeaderSize);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), width);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), height);
    }

    internal byte[] Encode() => (byte[])encoded.Clone();

    internal static SelectionContent Decode(byte[] bytes)
    {
        if (bytes == null || bytes.Length <= HeaderSize || bytes.Length > MaxBytes ||
            BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)) != bytes.Length - HeaderSize) return null;

        int width = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8));
        int height = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12));
        var kind = bytes.AsSpan(0, 4);
        var body = bytes.AsSpan(HeaderSize);
        if (kind.SequenceEqual("IMG1"u8))
        {
            var image = SelectionPicture.Decode(body, width, height);
            return image == null ? null : new SelectionContent((byte[])bytes.Clone(), null, image);
        }

        if (!kind.SequenceEqual("TXT1"u8) || width != 0 || height != 0) return null;
        try
        {
            string value = Utf8.GetString(body);
            return ValidText(value) ? new SelectionContent((byte[])bytes.Clone(), value, null) : null;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    // Only the reconstructed native drop format is advertised. The caller
    // owns this object and releases its bitmap when DoDragDrop has returned.
    internal DataObject CreateDataObject()
    {
        var data = new DataObject();
        if (IsPicture) data.SetData(DataFormats.Bitmap, false, picture.CreateBitmap());
        else data.SetData(DataFormats.UnicodeText, false, text);
        return data;
    }

    internal static void DisposeDataObject(DataObject data)
    {
        if (data != null && data.TryGetData(DataFormats.Bitmap, false, out Bitmap image)) image?.Dispose();
    }

    internal Bitmap RenderPreview()
    {
        if (IsPicture) return picture.RenderPreview();

        int count = Math.Min(text.Length, 120);
        if (char.IsHighSurrogate(text[count - 1])) count--;
        string sample = text[..count].ReplaceLineEndings(" ").Replace('\t', ' ');
        if (count < text.Length) sample += "…";

        var result = new Bitmap(194, 30, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(result);
        g.Clear(Color.FromArgb(140, 253, 253, 253));
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font(SystemFonts.MessageBoxFont.FontFamily, 13, FontStyle.Regular, GraphicsUnit.Pixel);
        using var format = new StringFormat
        {
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter,
            LineAlignment = StringAlignment.Center,
        };
        using var border = new Pen(Color.FromArgb(108, 84, 111, 125));
        g.DrawRectangle(border, 0, 0, result.Width - 1, result.Height - 1);
        using var ink = new SolidBrush(Color.FromArgb(185, 12, 19, 22));
        g.DrawString(sample, font, ink, new RectangleF(7, 0, result.Width - 14, result.Height), format);
        return result;
    }
}
