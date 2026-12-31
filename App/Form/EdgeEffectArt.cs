// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

// The real desktop and the gallery use this same renderer. In local coordinates
// x points into the screen and y runs along its edge. Only pressure moves the
// threshold markers. Phase and the strength of the push decorate that reading.
internal static class EdgeEffectArt
{
    // Grow towards the *start* of a push. Never fill a meter, even if
    // the pointer spends a long time one pixel away from the edge.
    internal static void DrawApproach(Graphics g, PointF anchor, string side, EdgeLook look, float proximity,
        float phase, float alpha, float scale = 1f)
    {
        if (!float.IsFinite(proximity) || proximity <= 0) return;
        float near = Math.Min(1f, proximity);
        float ramp = near * near * (3f - 2f * near);
        DrawCore(g, anchor, side, look, 0, 0, phase, alpha * ramp, scale * (.45f + .55f * ramp), true);
    }

    internal static void Draw(Graphics g, PointF anchor, string side, EdgeLook look, float pressure,
        float intensity, float phase, float alpha, float scale = 1f) =>
        DrawCore(g, anchor, side, look, pressure, intensity, phase, alpha, scale, false);

    private static void DrawCore(Graphics g, PointF anchor, string side, EdgeLook look, float pressure,
        float intensity, float phase, float alpha, float scale, bool approaching)
    {
        if (look == null || scale <= 0 || alpha <= 0 || look.Opacity <= 0 ||
            !float.IsFinite(pressure) || !float.IsFinite(intensity) || !float.IsFinite(phase) ||
            !float.IsFinite(alpha) || !float.IsFinite(scale)) return;
        float h = look.Length * scale / 2f, depth = look.Depth * scale;
        if (h < .5f || depth < .5f) return;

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
            // Leave the cursor-side pixel lit even when the anchor is right
            // on the last physical pixel of the monitor.
            g.SetClip(new RectangleF(-.5f, -h, depth, h * 2), CombineMode.Intersect);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.CompositingMode = CompositingMode.SourceOver;
            float p = Math.Clamp(pressure, 0f, 1f);
            float push = look.Pulse ? Math.Clamp(intensity, 0f, 1f) : 0f;
            float t = look.Speed == 0 ? 0f : phase - MathF.Floor(phase);
            float opacity = Math.Clamp(look.Opacity * .01f * alpha, 0f, 1f);
            float weight = Math.Clamp(Math.Min(depth, h) * .06f, 1.25f, 6f);
            float beat = .5f - .5f * MathF.Cos(MathF.Tau * t);
            float light = .7f + .12f * beat + .18f * push;
            var shade = Color.FromArgb(9, 18, 30);
            var tint = look.Color;
            var shine = Color.FromArgb(152 + tint.R * 103 / 255, 152 + tint.G * 103 / 255, 152 + tint.B * 103 / 255);

            Color Ink(Color color, float amount) =>
                Color.FromArgb((int)MathF.Round(255 * opacity * Math.Clamp(amount, 0f, 1f)), color);
            void Mist(float x, float y, float rx, float ry, float amount, Color? highlight = null)
            {
                if (rx < .75f || ry < .75f) return;
                var color = highlight ?? tint;
                using var path = new GraphicsPath();
                path.AddEllipse(x - rx, y - ry, rx * 2, ry * 2);
                using var wash = new PathGradientBrush(path)
                {
                    CenterColor = Ink(color, amount),
                    SurroundColors = [Color.FromArgb(0, color)],
                };
                g.FillPath(wash, path);
            }

            // Pure light. The envelope grows with earned pressure only.
            // At contact, both paths draw the exact same zero-pressure frame.
            float glowDepth = depth * (.34f + .66f * p), glowSpan = h * (.36f + .64f * p);
            switch (look.Style)
            {
                case EdgeStyle.Mist:
                    // Wide, diffuse wash in the chosen color.
                    Mist(0, 0, glowDepth, glowSpan, light * .82f);
                    Mist(0, 0, glowDepth * .72f, glowSpan * .84f, light * .32f);
                    return;
                case EdgeStyle.Bloom:
                    // A bright, soft core just inside the screen.
                    Mist(0, 0, glowDepth, glowSpan, light);
                    Mist(glowDepth * .12f, 0, glowDepth * .66f, glowSpan * .88f, .88f);
                    Mist(glowDepth * .12f, 0, glowDepth * .40f, glowSpan * .58f, light * .8f, shine);
                    return;
                case EdgeStyle.Beam:
                    // A tapered plume reaching inward from the edge.
                    Mist(0, 0, glowDepth * .32f, glowSpan, light * .78f);
                    Mist(0, 0, glowDepth, glowSpan * .42f, light);
                    Mist(0, 0, glowDepth * .82f, glowSpan * .24f, light * .62f, shine);
                    return;
                case EdgeStyle.Aura:
                    // Two soft wings spreading along the edge.
                    Mist(0, 0, glowDepth, glowSpan, light * .6f);
                    Mist(0, -glowSpan * .46f, glowDepth * .64f, glowSpan * .54f, light);
                    Mist(0, glowSpan * .46f, glowDepth * .64f, glowSpan * .54f, light);
                    return;
            }
            if (approaching || look.Style == EdgeStyle.Glow)
            {
                // Share Glow's soft base with all non-glow approaches.
                Mist(0, 0, glowDepth, glowSpan, light);
                Mist(0, 0, depth * (.12f + .24f * p), h * (.14f + .86f * p), .48f + .35f * push);
                if (approaching) return;
            }

            // Reuse the two drawing tools even on particle and segment frames.
            using var pen = new Pen(shade) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var brush = new SolidBrush(tint);
            Pen Stroke(Color color, float amount, float size)
            {
                pen.Color = Ink(color, amount);
                pen.Width = Math.Max(.65f, size);
                return pen;
            }
            void Dot(float x, float y, float radius, Color color, float amount)
            {
                brush.Color = Ink(color, amount);
                g.FillEllipse(brush, x - radius, y - radius, 2 * radius, 2 * radius);
            }
            void Spine(float x, float reach, float size)
            {
                g.DrawLine(Stroke(shade, .64f, size + 1.8f), x, -reach, x, reach);
                g.DrawLine(Stroke(tint, .98f, size), x, -reach, x, reach);
                g.DrawLine(Stroke(shine, light, size * .33f), x, -reach, x, reach);
            }
            float full = Math.Max(.25f, h - weight);
            float extent = full * (.06f + .94f * p);
            switch (look.Style)
            {
                case EdgeStyle.Glow:
                {
                    // A luminous seam and two advancing tips over the glow.
                    Spine(weight * .6f, extent, weight * 1.45f);
                    Dot(weight * .65f, extent, weight * .74f, Color.White, light);
                    Dot(weight * .65f, -extent, weight * .74f, Color.White, light);
                    break;
                }
                case EdgeStyle.Chevron:
                {
                    // Three nested tips point out of the current display.
                    Mist(0, 0, depth, h * (.3f + .7f * p), .48f * light);
                    float arm = h * (.21f + .77f * p);
                    float step = depth * .27f;
                    float size = Math.Min(weight * 1.42f, step * .57f);
                    for (int i = 0; i < 3; i++)
                    {
                        float x = depth * .055f + (2 - i) * step;
                        float gleam = .5f + .5f * MathF.Cos(MathF.Tau * (t - i / 3f));
                        float strength = Math.Clamp(p * 3 - i, 0f, 1f);
                        float span = arm * (.6f + .2f * i);
                        float wing = x + depth * .35f;
                        for (int sign = -1; sign <= 1; sign += 2)
                        {
                            g.DrawLine(Stroke(shade, .54f, size + 1.6f), x, 0, wing, span * sign);
                            g.DrawLine(Stroke(tint, .38f + .6f * strength, size), x, 0, wing, span * sign);
                            g.DrawLine(Stroke(shine, (.17f + .75f * gleam) * light, size * .39f), x, 0, wing, span * sign);
                        }
                    }
                    break;
                }
                case EdgeStyle.Ripple:
                {
                    // A firm outer wavefront marks the actual pressure. Fainter
                    // rings always travel inside it, even just before crossing.
                    float radius = .18f + .82f * p;
                    float rx = Math.Max(.4f, depth - weight) * radius;
                    float ry = full * radius;
                    Mist(0, 0, rx, ry, .65f * light);
                    g.DrawArc(Stroke(shade, .65f, weight + 1.8f), -rx, -ry, 2 * rx, 2 * ry, -90, 180);
                    g.DrawArc(Stroke(tint, 1, weight), -rx, -ry, 2 * rx, 2 * ry, -90, 180);
                    for (int i = 0; i < 3; i++)
                    {
                        float a = (t + i) / 3;
                        if (a * rx < .5f) continue;
                        float brightness = MathF.Sin(MathF.PI * a) * light;
                        g.DrawArc(Stroke(tint, brightness, weight * .85f), -rx * a, -ry * a, 2 * rx * a, 2 * ry * a, -90, 180);
                    }
                    Dot(.5f, 0, weight * 1.7f, tint, .95f);
                    Dot(.5f, 0, weight, shine, light);
                    break;
                }
                case EdgeStyle.Rail:
                {
                    float x = depth * .32f, size = weight * 2.6f;
                    float track = Math.Max(.25f, h - size * .64f);
                    float end = p * track;
                    g.DrawLine(Stroke(shade, .82f, size + 2), x, -track, x, track);
                    g.DrawLine(Stroke(shine, .22f, size), x, -track, x, track);
                    if (end > 0) g.DrawLine(Stroke(tint, 1, size), x, -end, x, end);
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        // The indicator caps remain pinned at the exact fill.
                        Dot(x, sign * end, size * .52f, tint, 1);
                        Dot(x, sign * end, size * .32f, Color.White, .92f);
                        if (end > size)
                            g.DrawLine(Stroke(shine, light * MathF.Sin(MathF.PI * t), size * .42f),
                                x, sign * end * t, x, sign * Math.Max(0, end * t - size * 1.5f));
                    }
                    break;
                }
                case EdgeStyle.Halo:
                {
                    float r = Math.Min(h, depth * .5f) * .8f;
                    float x = depth * .5f;
                    float stroke = Math.Max(1, r * .22f);
                    Mist(x, 0, depth * .5f, h, .18f + .55f * p * light);
                    g.DrawEllipse(Stroke(shade, .76f, stroke + 2), x - r, -r, 2 * r, 2 * r);
                    g.DrawEllipse(Stroke(shine, .3f, stroke), x - r, -r, 2 * r, 2 * r);
                    if (p > 0) g.DrawArc(Stroke(tint, 1, stroke), x - r, -r, 2 * r, 2 * r, 180, 360 * p);
                    float angle = MathF.Tau * p;
                    Dot(x - r * MathF.Cos(angle), -r * MathF.Sin(angle), stroke * .48f, Color.White, .98f);
                    Dot(x, 0, r * (.27f + .4f * p), shade, .76f);
                    Dot(x, 0, r * (.21f + .4f * p), tint, .8f + .2f * push);
                    Dot(x, 0, r * (.1f + .21f * beat), shine, light);
                    break;
                }
                case EdgeStyle.Sparks:
                {
                    // Fixed lanes avoid random jumps between frames. A burst
                    // widens with progress, and particles stream into its core.
                    Mist(0, 0, depth * .84f, h * (.2f + .8f * p), light * .77f);
                    float fan = h * (.15f + .85f * p);
                    for (int i = 0; i < 22; i++)
                    {
                        float a = t + i * .618034f;
                        a -= MathF.Floor(a);
                        float lane = ((i * 17) % 23 - 11) / 11f;
                        float x = depth * (1 - a);
                        float y = lane * fan * (1 - .7f * a);
                        float power = MathF.Sin(a * MathF.PI) * light;
                        float r = weight * (.27f + (i % 3) * .09f);
                        g.DrawLine(Stroke(tint, power, r * 1.4f), x, y, x + depth * .16f, y + lane * fan * .11f);
                        Dot(x, y, r, shine, power);
                    }
                    Spine(weight * .6f, extent, weight);
                    break;
                }
                case EdgeStyle.Gate:
                {
                    // Open brackets close on the cursor, meeting at 100%.
                    float x = weight;
                    float tip = depth - weight;
                    float gap = (1 - p) * full * .78f;
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        float y = gap * sign;
                        Mist(depth * .38f, y, depth * .62f, h * .22f, light * .75f);
                        for (int layer = 0; layer < 2; layer++)
                        {
                            var line = layer == 0 ? Stroke(shade, .77f, weight + 2) : Stroke(tint, 1, weight);
                            g.DrawLine(line, x, full * sign, x, y);
                            g.DrawLine(line, x, y, tip, y);
                        }
                        Dot(tip, y, weight * .7f, Color.White, light);
                    }
                    Dot(x, 0, weight * 1.2f, shade, .75f);
                    Dot(x, 0, weight * .86f, shine, light);
                    break;
                }
                case EdgeStyle.Gauge:
                {
                    // Fill from bottom to top on vertical edges and from left
                    // to right on horizontal ones. Retain a fractional segment.
                    int count = Math.Clamp((int)(h / 4), 4, 20);
                    float pitch = 2 * h / count;
                    float width = depth * .73f;
                    float size = pitch * .72f;
                    float x = depth * .12f;
                    brush.Color = Ink(shade, .78f);
                    g.FillRectangle(brush, x - 1, -h, width + 2, 2 * h);
                    brush.Color = Ink(shine, .23f);
                    for (int i = 0; i < count; i++)
                        g.FillRectangle(brush, x, h - (i + 1) * pitch + pitch * .14f, width, size);
                    float units = count * p;
                    for (int i = 0; i < units; i++)
                    {
                        float fill = Math.Min(1, units - i);
                        float y = h - (i + 1) * pitch + pitch * .14f;
                        brush.Color = Ink(tint, 1);
                        g.FillRectangle(brush, x, y + (1 - fill) * size, width, size * fill);
                        float gleam = Math.Max(0, 1 - Math.Abs(t * count - i) * .35f);
                        brush.Color = Ink(shine, gleam * light * .72f);
                        g.FillRectangle(brush, x, y + (1 - fill) * size, width, size * fill);
                    }
                    Dot(x + width * .5f, 0, weight * .85f, Color.White, light);
                    break;
                }
            }
        }
        finally { g.Restore(state); }
    }
}
