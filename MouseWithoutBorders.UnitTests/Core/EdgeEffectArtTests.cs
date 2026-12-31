// Licensed under the MIT license.
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class EdgeEffectArtTests
{
    private static readonly string[] Sides = ["Left", "Right", "Top", "Bottom"];
    private static readonly Color Lime = Color.FromArgb(153, 222, 36);
    private static readonly Color[] Tints = [EdgeLook.Default.Color, Lime, Color.FromArgb(43, 166, 255), Color.White, Color.Black];

    [TestMethod]
    public void DisabledGlowPaintsNoPixels()
    {
        foreach (var side in Sides)
        foreach (bool approach in new[] { true, false })
        {
            using var frame = Frame(EdgeLook.Default, side, 1f, approach: approach);
            Assert.IsTrue(Pixels(frame).All(b => b == 0));
        }
    }

    private static byte[] Pixels(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try
        {
            var bytes = new byte[bitmap.Width * bitmap.Height * 4];
            for (int y = 0; y < bitmap.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), bytes, y * bitmap.Width * 4, bitmap.Width * 4);
            return bytes;
        }
        finally { bitmap.UnlockBits(data); }
    }

    private static Bitmap Frame(EdgeLook look, string side, float progress, float intensity = .7f,
        bool approach = false, float phase = .45f)
    {
        bool vertical = side is "Left" or "Right";
        int depth = look.Depth + 12, length = look.Length + 12;
        var frame = new Bitmap(vertical ? depth : length, vertical ? length : depth, PixelFormat.Format32bppPArgb);
        var anchor = new PointF(side switch { "Left" => 0, "Right" => frame.Width - 1, _ => frame.Width / 2 },
            side switch { "Top" => 0, "Bottom" => frame.Height - 1, _ => frame.Height / 2 });
        using var g = Graphics.FromImage(frame);
        if (approach) EdgeEffectArt.DrawApproach(g, anchor, side, look, progress, phase, 1f);
        else EdgeEffectArt.Draw(g, anchor, side, look, progress, intensity, phase, 1f);
        return frame;
    }

    [TestMethod]
    public void GlowsGrowThroughApproachAndPressureWithASeamlessContactFrame()
    {
        static int LitPixels(Bitmap image)
        {
            var pixels = Pixels(image);
            int count = 0;
            for (int i = 3; i < pixels.Length; i += 4)
                if (pixels[i] > 8) count++;
            return count;
        }

        foreach (var color in Tints)
        foreach (var side in Sides)
        {
            var look = EdgeLook.Default with { Enabled = true, Color = color };
            using var far = Frame(look, side, 0, approach: true);
            using var approaching = Frame(look, side, .6f, approach: true);
            using var touching = Frame(look, side, 1f, approach: true);
            using var contact = Frame(look, side, 0, 0);
            using var middle = Frame(look, side, .5f, 0);
            using var full = Frame(look, side, 1f, 0);
            string message = $"{color} on the {side} edge.";
            Assert.AreEqual(0, LitPixels(far), message);
            Assert.IsTrue(Pixels(touching).AsSpan().SequenceEqual(Pixels(contact)), message);
            Assert.IsTrue(LitPixels(approaching) > 0, message);
            int last = 0;
            foreach (var sample in new[] { approaching, contact, middle, full })
            {
                int area = LitPixels(sample);
                Assert.IsTrue(area > last, message);
                last = area;
            }
        }
    }

    [TestMethod]
    public void MistLightAndShadowStayCenteredAtEveryEdge()
    {
        // Check the actual rendered pixels on matching jade and lime. The red
        // channel catches white highlights and green reveals shadows.
        // Measuring them separately prevents opposite offsets cancelling.
        foreach (int length in new[] { 244, 245, 246 })
        foreach (var color in new[] { EdgeLook.Default.Color, Lime })
        foreach (var side in Sides)
        foreach (var phase in new[] { 0f, .25f, .5f, .75f })
        foreach (var pressure in new[] { 0f, .56f, 1f })
        {
            var look = EdgeLook.Default with { Enabled = true, Color = color, Length = length };
            using var image = Frame(look, side, pressure, phase: phase);
            var pixels = Pixels(image);
            bool vertical = side is "Left" or "Right";
            int center = (vertical ? image.Height : image.Width) / 2;
            long opacity = 0, light = 0, shadow = 0;
            long opacityMoment = 0, lightMoment = 0, shadowMoment = 0;
            for (int y = 0; y < image.Height; ++y)
            for (int x = 0; x < image.Width; ++x)
            {
                int i = (y * image.Width + x) * 4;
                int a = pixels[i + 3];
                if (a == 0) continue;
                int offset = (vertical ? y : x) - center;
                // Frames are premultiplied BGRA. Ignore low-level rounding noise.
                int bright = Math.Max(0, pixels[i + 2] - (a * look.Color.R + 127) / 255 - 3);
                int dark = Math.Max(0, (a * look.Color.G + 127) / 255 - pixels[i + 1] - 3);
                opacity += a;
                opacityMoment += offset * a;
                light += bright;
                lightMoment += offset * bright;
                shadow += dark;
                shadowMoment += offset * dark;
            }
            void Check(string layer, long amount, long moment)
            {
                string sample = $"{color} {layer} on {side}, length {length}, pressure {pressure}, phase {phase}";
                Assert.IsTrue(amount > 0, $"Missing {sample}");
                // GDI+ samples at pixel centers and may round the bounds of a stamp.
                Assert.AreEqual(0d, moment / (double)amount, 1.5d, sample);
            }
            Check("alpha", opacity, opacityMoment);
            Check("light", light, lightMoment);
            Check("shadow", shadow, shadowMoment);
        }
    }

    [TestMethod]
    public void PushAccentCanBeSwitchedOffIndependentlyOfProgress()
    {
        foreach (var color in Tints)
        {
            var look = EdgeLook.Default with { Enabled = true, Color = color, Pulse = true };
            using var soft = Frame(look, "Right", .5f, 0);
            using var hard = Frame(look, "Right", .5f, 1);
            Assert.IsFalse(Pixels(soft).AsSpan().SequenceEqual(Pixels(hard)), $"{color} ignored the push accent.");
            look = look with { Pulse = false };
            using var steady = Frame(look, "Right", .5f, 0);
            using var steadyHard = Frame(look, "Right", .5f, 1);
            Assert.IsTrue(Pixels(steady).AsSpan().SequenceEqual(Pixels(steadyHard)), $"{color} ignored the disabled accent.");
        }
    }

    [TestMethod]
    public void EachEdgeShowsContactPartialAndFullPressureEvenAtFixedIntensityAndPhase()
    {
        foreach (var color in Tints)
        foreach (string side in Sides)
        {
            var look = EdgeLook.Default with { Enabled = true, Color = color };
            var frames = new List<byte[]>();
            foreach (float progress in new[] { 0f, .5f, 1f })
            {
                using var image = Frame(look, side, progress);
                var bytes = Pixels(image);
                bool ink = false, transparent = false;
                for (int i = 3; i < bytes.Length; i += 4)
                {
                    ink |= bytes[i] > 0;
                    transparent |= bytes[i] == 0;
                }
                string sample = $"{color} {side} at {progress:P0}";
                Assert.IsTrue(ink && transparent, "Missing art or opaque overlay rectangle in " + sample);
                foreach (var previous in frames)
                    Assert.IsFalse(bytes.AsSpan().SequenceEqual(previous), "Pressure had no effect on " + sample);
                frames.Add(bytes);
            }
        }
    }

    [TestMethod]
    public void VisibleAgainstMatchingLightAndDarkBackgrounds()
    {
        foreach (var color in Tints)
        {
            var look = EdgeLook.Default with { Enabled = true, Color = color };
            foreach (var bg in new[] { look.Color, Color.White, Color.FromArgb(19, 35, 47), Color.Gray })
            {
                using var effect = Frame(look, "Left", .56f);
                using var composed = new Bitmap(effect.Width, effect.Height);
                using (var g = Graphics.FromImage(composed))
                {
                    g.Clear(bg);
                    g.DrawImageUnscaled(effect, 0, 0);
                }
                var bytes = Pixels(composed);
                int visible = 0;
                for (int i = 0; i < bytes.Length; i += 4)
                {
                    int difference = Math.Max(Math.Abs(bytes[i] - bg.B),
                        Math.Max(Math.Abs(bytes[i + 1] - bg.G), Math.Abs(bytes[i + 2] - bg.R)));
                    if (difference >= 24) visible++;
                }
                Assert.IsTrue(visible >= 12, $"No contrasting core for {color} on {bg}.");
            }
        }
    }
}
