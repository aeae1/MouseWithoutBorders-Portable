// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MouseWithoutBorders.Core;

// Synthetic clipboard tests. No screen capture, user files or machine-specific fonts.
internal static class ClipboardPicture
{
    private const int Opaque = unchecked((int)0xFF000000);
    private const uint Magic = 0x4D574210; // MWB, version 1, low nibble is the pattern.

    internal static Bitmap Generate(ClipboardSample sample)
    {
        if (sample.Token <= 0 || sample.Pattern is < 3 or > 6 ||
            sample.Characters != ClipboardBattery.Picture(sample.Pattern).Characters)
            throw new ArgumentOutOfRangeException(nameof(sample));
        int width = sample.Pattern switch { 3 => 640, 4 => 1280, 5 => 800, _ => 1920 };
        var image = new Bitmap(width, sample.Characters / width, PixelFormat.Format32bppArgb);
        try
        {
            Render(image, sample, verify: false);
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    // The first 96 pixels encode a version, a positive token and its complement.
    // Read only RGB, since the Windows bitmap clipboard can replace alpha.
    internal static bool TrySample(Bitmap image, out ClipboardSample sample)
    {
        sample = default;
        if (image == null) return false;
        int pattern = (image.Width, image.Height) switch { (640, 360) => 3, (1280, 720) => 4, (800, 450) => 5, (1920, 1080) => 6, _ => 0 };
        if (pattern == 0) return false;
        uint ReadWord(int start)
        {
            uint word = 0;
            for (int i = 0; i < 32; ++i)
            {
                Color pixel = image.GetPixel(start + i, 0);
                if (pixel.R + pixel.G + pixel.B >= 384) word |= 1u << i;
            }
            return word;
        }
        if (ReadWord(0) != (Magic | (uint)pattern)) return false;
        uint token = ReadWord(32);
        if (token is 0 or > int.MaxValue || ReadWord(64) != ~token) return false;
        sample = new ClipboardSample((int)token, image.Width * image.Height, pattern);
        return true;
    }

    internal static bool Matches(Bitmap image, ClipboardSample sample) =>
        TrySample(image, out var parsed) && parsed == sample && Render(image, sample, verify: true);

    // Verify one scanline at a time without allocating a second full bitmap.
    private static bool Render(Bitmap image, ClipboardSample sample, bool verify)
    {
        int width = image.Width, height = image.Height;
        int[] row = new int[width];
        int[] actual = verify ? new int[width] : null;
        uint state = (uint)sample.Token;
        var pixels = image.LockBits(new Rectangle(0, 0, width, height),
            verify ? ImageLockMode.ReadOnly : ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < height; y++)
            {
                if (sample.Pattern == 3) Dashboard(row, y);
                else Landscape(row, y * 720 / height, ref state);
                if (y == 0)
                {
                    WriteWord(row, 0, Magic | (uint)sample.Pattern);
                    WriteWord(row, 32, (uint)sample.Token);
                    WriteWord(row, 64, ~(uint)sample.Token);
                }
                IntPtr address = pixels.Scan0 + y * pixels.Stride;
                if (!verify) Marshal.Copy(row, 0, address, width);
                else
                {
                    Marshal.Copy(address, actual, 0, width);
                    for (int x = 0; x < width; x++)
                        if (((actual[x] ^ row[x]) & 0xFFFFFF) != 0) return false;
                }
            }
            return true;
        }
        finally { image.UnlockBits(pixels); }
    }

    private static void WriteWord(Span<int> row, int start, uint value)
    {
        for (int i = 0; i < 32; ++i)
            row[start + i] = Opaque | ((value & (1u << i)) == 0 ? 0x163052 : 0xE4EEF1);
    }

    private static void Dashboard(Span<int> row, int y)
    {
        const int navy = Opaque | 0x163052, teal = Opaque | 0x24BAA2, blue = Opaque | 0x4A84CC;
        row.Fill(y < 44 ? navy : -1);
        if (y is >= 18 and < 26)
        {
            row.Slice(32, 24).Fill(teal);
            row.Slice(72, 118).Fill(-1);
        }
        if (y is >= 72 and < 82) row.Slice(32, 220).Fill(navy);
        if (y is >= 114 and < 306 && (y - 114) % 48 < 17)
        {
            int bar = (y - 114) / 48;
            int width = bar switch { 0 => 422, 1 => 302, 2 => 507, _ => 244 };
            row.Slice(32, 576).Fill(Opaque | 0xE4EEF1);
            row.Slice(32, width).Fill(bar % 2 == 0 ? teal : blue);
        }
    }

    // Integer gradients and seeded grain keep the sunset reproducible on both
    // x64 and ARM64 while exercising the larger PNG transfer path.
    private static void Landscape(Span<int> row, int y, ref uint state)
    {
        static int Rgb(int r, int g, int b) => (r << 16) | (g << 8) | b;
        for (int x = 0; x < row.Length; x++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            int dx = x - 843, dy = y - 208;
            int ridge = 268 + Math.Abs((x + 89) % 460 - 230) / 2 + Math.Abs(x % 81 - 40) / 2;
            int shore = 448 - Math.Abs(x - 782) / 6 + Math.Abs(x % 129 - 64) / 4;
            int color;
            if (y >= 470)
            {
                int depth = y - 470;
                int glow = Math.Max(0, 130 - Math.Abs(dx + (y * 37 % 73) - 36)) * (250 - depth) / 250;
                color = Rgb(89 - depth / 4 + glow, 111 - depth / 4 + glow / 2, 145 - depth / 5);
            }
            else if (y >= shore) color = 0x182A42;
            else if (y >= ridge) color = 0x594E70;
            else if (dx * dx + dy * dy <= 76 * 76) color = 0xDFCE85;
            else color = Rgb(44 + y * 180 / 410, 77 + y / 4, 156 - y / 9);
            row[x] = Opaque | (color + (int)(state & 0x1F1F1F));
        }
    }
}
