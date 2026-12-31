// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

// The gallery and desktop use the same artwork. In local coordinates x
// points into the display and y runs along the edge. All contrast comes
// from the artwork itself. No pixels are read from the user's desktop.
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
        if (look == null || scale <= 0 || alpha <= 0 || look.Opacity <= 0 ||
            !float.IsFinite(pressure) || !float.IsFinite(intensity) || !float.IsFinite(phase) ||
            !float.IsFinite(alpha) || !float.IsFinite(scale)) return;
        float half = look.Length * scale / 2f, depth = look.Depth * scale;
        if (half < .5f || depth < .5f) return;

        var state = g.Save();
        try
        {
            g.TranslateTransform(anchor.X, anchor.Y);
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
            float drift = MathF.Sin(t);
            float opacity = Math.Clamp(look.Opacity * .01f * alpha, 0f, 1f);
            float light = .78f + .04f * MathF.Cos(t) + .18f * push;
            float w = depth * (.46f + .54f * p), h = half * (.43f + .57f * p);
            var ink = Color.FromArgb(8, 14, 24);
            var white = Color.White;
            var tint = look.Color;

            // Scale and color a single-channel mask directly in the target
            // graphics context. Keep subpixel positions as the shapes grow.
            var mask = stamp ?? (feather ??= MakeFeather(80));
            using var attributes = new ImageAttributes();
            var matrix = new ColorMatrix();
            var points = new PointF[3];
            void Fog(Color color, float strength, float x, float y, float rx, float ry, float skew = 0)
            {
                if (rx < .5f || ry < .5f || strength <= 0) return;
                matrix.Matrix00 = color.R / 255f;
                matrix.Matrix11 = color.G / 255f;
                matrix.Matrix22 = color.B / 255f;
                matrix.Matrix33 = opacity * Math.Min(1, strength);
                attributes.SetColorMatrix(matrix);
                points[0] = new(x - rx - skew, y - ry);
                points[1] = new(x + rx - skew, y - ry);
                points[2] = new(x - rx + skew, y + ry);
                g.DrawImage(mask, points, new RectangleF(0, 0, mask.Width, mask.Height), GraphicsUnit.Pixel, attributes);
            }

            // For every mist style the pointer is the common center. Even
            // during a pulse, change brightness only. Scaling concentric
            // feathered layers keeps the shadow aligned on all four edges.
            void Centered(Color color, float amount, float width, float height) =>
                Fog(color, amount, 0, 0, w * width, h * height);

            switch (look.Style)
            {
                case EdgeStyle.Mist:
                    // A soft, balanced wash. The outer layer gives enough
                    // contrast for the highlight to read on a light desktop.
                    Centered(ink, .60f, 1, 1);
                    Centered(tint, .93f * light, .81f, .85f);
                    Centered(tint, .40f, .56f, .67f);
                    Centered(white, .67f * light, .35f, .42f);
                    return;
                case EdgeStyle.Haze:
                    // No dark underlayer, even on matching backgrounds.
                    Centered(tint, .74f * light, 1, 1);
                    Centered(white, .51f * light, .84f, .84f);
                    return;
                case EdgeStyle.Frost:
                    // Bright, compact white center inside a cool mist.
                    Centered(ink, .83f, .70f, .91f);
                    Centered(tint, light * .80f, .50f, .65f);
                    Centered(white, .80f * light, .38f, .48f);
                    Centered(white, light, .18f, .23f);
                    return;
                case EdgeStyle.Plume:
                    // Reach inward, with the brightest part at the edge.
                    Centered(ink, .72f, 1, .67f);
                    Centered(tint, light, 1, .41f);
                    Centered(tint, .52f * light, .39f, .55f);
                    Centered(white, .87f * light, .80f, .15f);
                    return;
                case EdgeStyle.Silk:
                    // A narrow feather running along the edge.
                    Centered(ink, .76f, .40f, 1);
                    Centered(tint, light, .26f, 1);
                    Centered(white, .85f * light, .105f, .84f);
                    return;
            }
            if (look.Style == EdgeStyle.Veil)
            {
                // A much thinner brush of light, with two crossing folds.
                Fog(ink, .70f, w * .24f, 0, w * .41f, h, w * .23f);
                Fog(tint, light, w * .10f, 0, w * .48f, h, -w * .24f);
                Fog(white, .88f * light, w * .13f, h * .08f * drift, w * .17f, h * .88f, -w * .23f);
                Fog(white, .56f * light, w * .09f, h * .16f, w * .14f, h * .66f, w * .23f);
                return;
            }

            float size = Math.Min(w, h * 1.8f);
            float stroke = Math.Clamp(size * .042f, .85f, 3f);
            using var brush = new SolidBrush(ink);
            Color Paint(Color c, float amount) => Color.FromArgb((int)MathF.Round(opacity * 255 * amount), c);
            void Disc(Color c, float amount, float x, float y, float radius)
            {
                brush.Color = Paint(c, amount);
                g.FillEllipse(brush, x - radius, y - radius, radius * 2, radius * 2);
            }
            void Spot(float x, float y, float radius)
            {
                Disc(ink, .97f, x, y, radius);
                Disc(white, .98f, x, y, radius * .76f);
                Disc(tint, light, x, y, radius * .49f);
            }

            switch (look.Style)
            {
                case EdgeStyle.Eclipse:
                {
                    float r = size * .42f, x = w * .5f;
                    Fog(tint, .72f * light, x, 0, w * .5f, h);
                    Disc(ink, .94f, x, 0, r * 1.10f);
                    Disc(white, .99f, x, 0, r);
                    Disc(tint, light, x, 0, r * .88f);
                    Disc(ink, .98f, x + r * .24f, 0, r * .83f);
                    break;
                }
                case EdgeStyle.Orbit:
                {
                    // The white stroke remains visible on black. The two
                    // dark rims remain visible on white or matching colors.
                    float r = size * .39f, x = w * .5f;
                    Fog(tint, .38f * light, x, 0, w * .5f, h);
                    using var pen = new Pen(Paint(ink, .98f), stroke * 2.5f);
                    g.DrawEllipse(pen, x - r, -r, r * 2, r * 2);
                    pen.Width = stroke;
                    pen.Color = Paint(white, 1f);
                    g.DrawEllipse(pen, x - r, -r, r * 2, r * 2);
                    break;
                }
                case EdgeStyle.Pearl:
                {
                    float r = size * .23f, x = w * .34f;
                    Fog(tint, .6f * light, x, 0, w * .66f, h);
                    Spot(x, 0, r);
                    Fog(white, .9f, x - r * .27f, -r * .27f, r * .50f, r * .50f);
                    break;
                }
                case EdgeStyle.Comet:
                {
                    float r = size * .16f;
                    Fog(tint, light, w * .26f, 0, w * .73f, h * .48f);
                    for (int i = 0; i < 4; ++i)
                    {
                        float a = i / 3f;
                        float y = h * a * (.22f + .06f * drift);
                        Spot(w * (.20f + a * .70f), y, r * (1f - .67f * a));
                    }
                    break;
                }
                case EdgeStyle.Prism:
                {
                    float x = w * .5f, r = size * .42f;
                    Fog(tint, light * .62f, x, 0, w * .5f, h);
                    PointF[] diamond = [new(x - r, 0), new(x, -r), new(x + r, 0), new(x, r)];
                    brush.Color = Paint(ink, .96f);
                    g.FillPolygon(brush, diamond);
                    r *= .76f;
                    points[0] = new(x - r, 0);
                    points[1] = new(x, -r);
                    points[2] = new(x, r);
                    brush.Color = Paint(white, .99f);
                    g.FillPolygon(brush, points);
                    points[0] = new(x + r, 0);
                    brush.Color = Paint(tint, light);
                    g.FillPolygon(brush, points);
                    break;
                }
                case EdgeStyle.Beacon:
                {
                    float x = w * .25f, r = size * .17f;
                    Fog(tint, .75f * light, x, 0, w * .64f, h);
                    Spot(x, 0, r);
                    for (int i = -1; i <= 1; i += 2)
                        Spot(x, h * i * (.48f + .22f * p), r * .64f);
                    break;
                }
            }
        }
        finally { g.Restore(state); }
    }
}
