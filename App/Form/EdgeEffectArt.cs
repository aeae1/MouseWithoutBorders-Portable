// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

// In local coordinates x points into the display and y runs along the edge.
// All contrast comes from the artwork. No desktop pixels are read.
internal static class EdgeEffectArt
{
    // A small white Gaussian stamp with a feathered tail. Its alpha and
    // slope both reach zero before the border. Reuse the mask at every
    // size and tint, so moving the pointer never creates new bitmaps.
    [ThreadStatic] private static Bitmap feather;

    // This is only the smooth source gradient. The output is drawn at
    // full resolution. A smaller source cuts per-layer GDI+ tinting work.
    internal static Bitmap MakeFeather(int size)
    {
        var pixels = new int[size * size];
        for (int row = 0; row < size; ++row)
        for (int col = 0; col < size; ++col)
        {
            float x = (2 * col + 1 - size) / (float)size;
            float y = (2 * row + 1 - size) / (float)size;
            float d = x * x + y * y;
            if (d >= 1) continue;
            float falloff = MathF.Exp(-2.2f * d) * (1 - d) * (1 - d);
            int alpha = (int)MathF.Round(255 * falloff);
            pixels[row * size + col] = (alpha << 24) | 0xffffff;
        }
        var mask = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        var data = mask.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, mask.PixelFormat);
        try { Marshal.Copy(pixels, 0, data.Scan0, pixels.Length); }
        finally { mask.UnlockBits(data); }
        return mask;
    }

    // Grow toward the exact first-contact frame. Proximity contributes
    // no pressure, even when the pointer is one pixel from crossing.
    internal static void DrawApproach(Graphics g, PointF anchor, string side, EdgeLook look, float proximity,
        float phase, float alpha, float scale = 1f)
    {
        if (!float.IsFinite(proximity) || proximity <= 0) return;
        float near = Math.Min(1f, proximity);
        float ramp = near * near * (3f - 2f * near);
        Draw(g, anchor, side, look, 0, 0, phase, alpha * ramp, scale * (.55f + .45f * ramp));
    }

    internal static void Draw(Graphics g, PointF anchor, string side, EdgeLook look, float pressure,
        float intensity, float phase, float alpha, float scale = 1f, Bitmap stamp = null)
    {
        if (look == null || !look.Enabled || scale <= 0 || alpha <= 0 || look.Opacity <= 0 ||
            !float.IsFinite(pressure) || !float.IsFinite(intensity) || !float.IsFinite(phase) ||
            !float.IsFinite(alpha) || !float.IsFinite(scale)) return;
        float half = look.Length * scale / 2f, depth = look.Depth * scale;
        if (half < .5f || depth < .5f) return;

        var state = g.Save();
        try
        {
            // The pointer names a pixel. DrawImage's half-pixel sampling
            // maps pixel centers to the source centers, even when scaling
            // the same 80px mask by different amounts for each layer.
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.TranslateTransform(anchor.X + .5f, anchor.Y + .5f);
            switch (side)
            {
                case "Left": break;
                case "Right": g.ScaleTransform(-1, 1); break;
                case "Top": g.RotateTransform(90); break;
                case "Bottom": g.RotateTransform(-90); g.ScaleTransform(1, -1); break;
                default: return;
            }
            g.SetClip(new RectangleF(-.5f, -half, depth, half * 2), CombineMode.Intersect);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.CompositingMode = CompositingMode.SourceOver;

            float p = Math.Clamp(pressure, 0f, 1f);
            float push = look.Pulse ? Math.Clamp(intensity, 0f, 1f) : 0f;
            float t = look.Speed == 0 ? 0f : MathF.Tau * (phase - MathF.Floor(phase));
            float opacity = Math.Clamp(look.Opacity * .01f * alpha, 0f, 1f);
            float light = .78f + .04f * MathF.Cos(t) + .18f * push;
            float w = depth * (.46f + .54f * p), h = half * (.43f + .57f * p);
            var ink = Color.FromArgb(8, 14, 24);
            var white = Color.White;
            var tint = look.Color;

            // Scale and color a single-channel mask directly in the target
            // graphics context. Center every stamp on the same pixel.
            var mask = stamp ?? (feather ??= MakeFeather(80));
            using var attributes = new ImageAttributes();
            var matrix = new ColorMatrix();
            var points = new PointF[3];
            void Centered(Color color, float strength, float width, float height)
            {
                float rx = w * width, ry = h * height;
                if (rx < .5f || ry < .5f || strength <= 0) return;
                // Odd spans produce integer image bounds on both sides of
                // the shared center. Rounding each endpoint independently
                // can otherwise shift the shadow relative to the highlight.
                rx = MathF.Floor(rx) + .5f;
                ry = MathF.Floor(ry) + .5f;
                matrix.Matrix00 = color.R / 255f;
                matrix.Matrix11 = color.G / 255f;
                matrix.Matrix22 = color.B / 255f;
                matrix.Matrix33 = opacity * Math.Min(1, strength);
                attributes.SetColorMatrix(matrix);
                points[0] = new(-rx, -ry);
                points[1] = new(rx, -ry);
                points[2] = new(-rx, ry);
                g.DrawImage(mask, points, new RectangleF(0, 0, mask.Width, mask.Height), GraphicsUnit.Pixel, attributes);
            }

            // Scale all layers around the same point. Stronger pushes
            // brighten the center without shifting it away from its shadow.
            Centered(ink, .60f, 1, 1);
            Centered(tint, .93f * light, .81f, .85f);
            Centered(tint, .40f, .56f, .67f);
            Centered(white, .67f * light, .35f, .42f);
        }
        finally { g.Restore(state); }
    }
}
