// Licensed under the MIT license.
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class EdgeEffectsWindowTests
{
    private static readonly string[] Sides = ["Left", "Right", "Top", "Bottom"];
    private static readonly EdgeStyle[] Mists =
        [EdgeStyle.Mist, EdgeStyle.Haze, EdgeStyle.Frost, EdgeStyle.Plume, EdgeStyle.Silk];

    private static T Find<T>(Control form, string name) where T : Control =>
        (T)form.Controls.Find("effects" + name, true).Single();

    [STATestMethod]
    public void GalleryAppliesEditsImmediatelyAndRetainsThemUntilReset()
    {
        var original = EdgeLook.Current;
        var profile = EdgeLab.Current;
        try
        {
            EdgeLook.Current = EdgeLook.Default;
            using var window = new EdgeEffectsWindow();
            window.Show();
            Application.DoEvents();
            var styles = Enum.GetValues<EdgeStyle>();
            Assert.AreEqual(12, styles.Length);
            CollectionAssert.AreEqual(Mists, styles.Take(Mists.Length).ToArray());
            Assert.AreEqual("Left", Find<ComboBox>(window, "Side").Text);
            Assert.IsFalse(Find<CheckBox>(window, "Auto").Checked);
            Assert.AreEqual(56, Find<TrackBar>(window, "Pressure").Value);
            Assert.AreEqual("Dark background", Find<ComboBox>(window, "Background").Text);
            Assert.AreEqual(new EdgeLook(EdgeStyle.Mist, Color.FromArgb(153, 222, 36),
                191, 120, 100, 100, 139, true, true, true, false, 268), EdgeLook.Current);
            Assert.IsFalse(Find<CheckBox>(window, "Exit").Checked);
            Assert.IsTrue(Find<Button>(window, "Color5").AccessibleName!.Contains("selected"));
            foreach (var style in styles)
            {
                var swatch = Find<Button>(window, "Style" + style);
                Assert.IsTrue(swatch.Enabled && swatch.Visible);
                swatch.PerformClick();
                Assert.AreEqual(style, EdgeLook.Current.Style);
            }
            var colors = new HashSet<int>();
            for (int i = 0; i < 7; i++)
            {
                Find<Button>(window, "Color" + i).PerformClick();
                Assert.IsTrue(colors.Add(EdgeLook.Current.Color.ToArgb()), $"Duplicate color at swatch {i}.");
            }
            // Only check availability. Never open a modal picker or write to the clipboard.
            Assert.IsTrue(Find<Button>(window, "Custom").Enabled && Find<Button>(window, "Copy").Enabled);
            void Range(string name, int min, int max, Func<EdgeLook, int> read)
            {
                var track = Find<TrackBar>(window, name);
                var number = Find<NumericUpDown>(window, name + "Value");
                Assert.AreEqual(min, track.Minimum, name);
                Assert.AreEqual(max, track.Maximum, name);
                track.Value = max;
                Assert.AreEqual(max, read(EdgeLook.Current), name);
                Assert.AreEqual(max, (int)number.Value, name);
                number.Value = min;
                Assert.AreEqual(min, read(EdgeLook.Current), name);
                Assert.AreEqual(min, track.Value, name);
            }
            Range("Length", 60, 480, p => p.Length);
            Range("Depth", 12, 120, p => p.Depth);
            Range("Opacity", 10, 100, p => p.Opacity);
            Range("Speed", 0, 200, p => p.Speed);
            Range("Fade", 50, 1000, p => p.Fade);
            var preview = Find<TrackBar>(window, "Pressure");
            Find<CheckBox>(window, "Auto").Checked = true;
            // Ensure the manual scrub changes the value even if the timer
            // happened to stop on this exact approach sample.
            preview.Value = preview.Value == -20 ? -19 : -20;
            Assert.IsFalse(Find<CheckBox>(window, "Auto").Checked);
            Range("Approach", 0, 500, p => p.Approach);
            Assert.AreEqual(0, preview.Minimum);
            Assert.AreEqual(0, preview.Value);
            Find<CheckBox>(window, "Exit").Checked = true;
            Assert.IsTrue(EdgeLook.Current.ShowExit);
            foreach (string option in new[] { "Pulse", "Exit", "Arrival", "Enabled" })
                Find<CheckBox>(window, option).Checked = false;
            var edited = EdgeLook.Current;
            Assert.IsFalse(edited.Pulse || edited.ShowExit || edited.ShowArrival || edited.Enabled);
            Find<Button>(window, "Close").PerformClick();
            Assert.IsFalse(window.Visible);

            using var reopened = new EdgeEffectsWindow();
            reopened.Show();
            Application.DoEvents();
            Assert.AreEqual(edited, EdgeLook.Current);
            Assert.IsFalse(Find<CheckBox>(reopened, "Enabled").Checked);
            Assert.AreEqual(edited.Length, (int)Find<NumericUpDown>(reopened, "LengthValue").Value);
            Find<Button>(reopened, "Reset").PerformClick();
            Assert.AreEqual(EdgeLook.Default, EdgeLook.Current);
            Assert.AreEqual(191, Find<TrackBar>(reopened, "Length").Value);
            Assert.AreEqual(120, Find<TrackBar>(reopened, "Depth").Value);
            Assert.AreEqual(268, Find<TrackBar>(reopened, "Approach").Value);
            Assert.IsTrue(Find<TrackBar>(reopened, "Pressure").Minimum < 0);
            Assert.AreEqual(profile, EdgeLab.Current, "Visual edits must leave resistance tuning alone.");
        }
        finally { EdgeLook.Current = original; }
    }

    [STATestMethod]
    [DataRow(100)]
    [DataRow(125)]
    [DataRow(150)]
    public void SwatchesAndManualPreviewFitTheGallery(int percent)
    {
        var original = EdgeLook.Current;
        try
        {
            EdgeLook.Current = EdgeLook.Default;
            float scale = percent / 100f;
            var basis = SystemFonts.MessageBoxFont!;
            using var font = new Font(basis.FontFamily, basis.SizeInPoints * scale);
            using var window = new EdgeEffectsWindow();
            window.Scale(new SizeF(scale, scale));
            window.Font = font;
            window.Show();
            Application.DoEvents();
            var canvas = Find<Panel>(window, "Preview");
            var body = canvas.Parent!;
            var ms = body.Controls.OfType<Label>().Single(c => c.Text == "ms");
            Assert.IsTrue(ms.Width >= TextRenderer.MeasureText(ms.Text, ms.Font).Width,
                $"Fade units wrap at {percent}%.");
            var controls = body.Controls.Cast<Control>().Where(c => c.Visible &&
                (c == canvas || c is Button or CheckBox or ComboBox or NumericUpDown or TrackBar)).ToArray();
            for (int i = 0; i < controls.Length; i++)
            {
                var c = controls[i];
                Assert.IsTrue(c.Width > 0 && c.Height > 0 && body.ClientRectangle.Contains(c.Bounds),
                    $"{c.Name} clipped at {percent}%: {c.Bounds} within {body.ClientRectangle}.");
                for (int j = 0; j < i; j++)
                    Assert.IsFalse(c.Bounds.IntersectsWith(controls[j].Bounds),
                        $"{c.Name} overlaps {controls[j].Name} at {percent}%.");
            }

            // With the animation clock stopped, scrubbing pressure alone should change the sample.
            Find<TrackBar>(window, "Speed").Value = 0;
            Find<CheckBox>(window, "Auto").Checked = false;
            var pressure = Find<TrackBar>(window, "Pressure");
            Assert.IsTrue(pressure.Enabled && canvas.Visible);
            var look = EdgeLook.Current;
            foreach (var side in Sides)
            {
                Find<ComboBox>(window, "Side").SelectedItem = side;
                Assert.AreEqual(side, Find<ComboBox>(window, "Side").Text);
                pressure.Value = -20;
                using var near = Capture(canvas);
                pressure.Value = 0;
                using var empty = Capture(canvas);
                pressure.Value = 100;
                using var full = Capture(canvas);
                Assert.IsFalse(Pixels(near).AsSpan().SequenceEqual(Pixels(empty)), $"No approach preview on {side}.");
                Assert.IsFalse(Pixels(empty).AsSpan().SequenceEqual(Pixels(full)), $"Static {side} preview.");
            }
            var backdrop = Find<ComboBox>(window, "Background");
            Assert.AreEqual(5, backdrop.Items.Count);
            var backgrounds = new HashSet<int>();
            for (int i = 0; i < backdrop.Items.Count; i++)
            {
                backdrop.SelectedIndex = i;
                using var panel = Capture(canvas);
                Assert.IsTrue(backgrounds.Add(panel.GetPixel(1, 1).ToArgb()), $"Repeated preview background #{i}.");
            }
            backdrop.SelectedIndex = 0;
            Assert.AreEqual(look, EdgeLook.Current, "Preview controls must not alter the desktop effect.");
            Find<TrackBar>(window, "Speed").Value = EdgeLook.Default.Speed;
            Find<ComboBox>(window, "Side").SelectedItem = "Left";
            pressure.Value = 56;
            if (PreviewFolder() is { } folder)
            {
                using var bitmap = Capture(window);
                bitmap.Save(Path.Combine(folder, $"edge-visuals-{percent}.png"), ImageFormat.Png);
                backdrop.SelectedItem = "Match effect color";
                Find<Button>(window, "StyleMist").PerformClick();
                using var contrast = Capture(window);
                contrast.Save(Path.Combine(folder, $"edge-matching-{percent}.png"), ImageFormat.Png);
                pressure.Value = -13;
                using var approach = Capture(window);
                approach.Save(Path.Combine(folder, $"edge-approach-{percent}.png"), ImageFormat.Png);
            }
        }
        finally { EdgeLook.Current = original; }
    }

    [STATestMethod]
    public void MatchingPreviewUsesTheExactSelectedColorAcrossSwatches()
    {
        var original = EdgeLook.Current;
        try
        {
            EdgeLook.Current = EdgeLook.Default with { Speed = 0 };
            using var window = new EdgeEffectsWindow();
            window.Show();
            Application.DoEvents();
            var canvas = Find<Panel>(window, "Preview");
            Find<ComboBox>(window, "Background").SelectedItem = "Match effect color";
            foreach (int index in new[] { 5, 6, 1 })
            {
                Find<Button>(window, "Color" + index).PerformClick();
                int color = EdgeLook.Current.Color.ToArgb();
                using var main = Capture(canvas);
                for (int x = 2; x < main.Width; x += 13)
                    Assert.AreEqual(color, main.GetPixel(x, 1).ToArgb(), "Preview must have a solid matching background.");
                foreach (var style in Enum.GetValues<EdgeStyle>())
                {
                    using var swatch = Capture(Find<Button>(window, "Style" + style));
                    Assert.AreEqual(color, swatch.GetPixel(8, 8).ToArgb(), style.ToString());
                }
            }
            Assert.AreEqual(Color.Black, EdgeEffectsWindow.ReadableInk(EdgeLook.Default.Color));
            Assert.AreEqual(Color.Black, EdgeEffectsWindow.ReadableInk(Color.Gray));
            Assert.AreEqual(Color.White, EdgeEffectsWindow.ReadableInk(Color.Blue));
            Assert.AreEqual(Color.White, EdgeEffectsWindow.ReadableInk(Color.Black));
        }
        finally { EdgeLook.Current = original; }
    }

    [TestMethod]
    public void AutomaticPreviewShowsApproachThenPushAndHonorsIndividualToggles()
    {
        var look = EdgeLook.Default;
        Assert.IsTrue(EdgeEffectsWindow.PreviewAt(look, 0).Value < 0);
        Assert.IsTrue(EdgeEffectsWindow.PreviewAt(look, 1199).Value < 0);
        Assert.AreEqual(0, EdgeEffectsWindow.PreviewAt(look, 1200).Value);
        Assert.AreEqual(50, EdgeEffectsWindow.PreviewAt(look, 2400).Value);
        Assert.AreEqual((100, true, 1f), EdgeEffectsWindow.PreviewAt(look, 3600));
        var noLead = look with { Approach = 0, ShowExit = true, ShowArrival = false };
        Assert.AreEqual((0, false, 1f), EdgeEffectsWindow.PreviewAt(noLead, 0));
        Assert.AreEqual((100, false, 1f), EdgeEffectsWindow.PreviewAt(noLead, 2400));
        Assert.AreEqual(0, EdgeEffectsWindow.PreviewAt(noLead, 2400 + look.Fade).Value);
    }

    private static Bitmap Capture(Control control)
    {
        control.Refresh();
        var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        return bitmap;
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

        foreach (var style in Enum.GetValues<EdgeStyle>())
        foreach (var side in Sides)
        {
            var look = EdgeLook.Default with { Style = style };
            using var far = Frame(look, side, 0, approach: true);
            using var approaching = Frame(look, side, .6f, approach: true);
            using var touching = Frame(look, side, 1f, approach: true);
            using var contact = Frame(look, side, 0, 0);
            using var middle = Frame(look, side, .5f, 0);
            using var full = Frame(look, side, 1f, 0);
            string message = $"{style} on the {side} edge.";
            Assert.AreEqual(0, LitPixels(far), message);
            Assert.IsTrue(Pixels(touching).AsSpan().SequenceEqual(Pixels(contact)), message);
            Assert.IsTrue(LitPixels(approaching) > 0, message);
            if (!Mists.Contains(style)) continue;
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
        // Check the actual rendered pixels on matching lime. The blue
        // channel catches white highlights and green reveals shadows.
        // Measuring them separately prevents opposite offsets cancelling.
        foreach (var style in Mists)
        foreach (var side in Sides)
        foreach (var phase in new[] { 0f, .25f, .5f, .75f })
        foreach (var pressure in new[] { 0f, .56f, 1f })
        {
            var look = EdgeLook.Default with { Style = style };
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
                int bright = Math.Max(0, pixels[i] - (a * look.Color.B + 127) / 255 - 3);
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
                string sample = $"{style} {layer} on {side}, pressure {pressure}, phase {phase}";
                Assert.IsTrue(amount > 0, $"Missing {sample}");
                // GDI+ samples at pixel centers and may round the bounds of a stamp.
                Assert.AreEqual(0d, moment / (double)amount, 1.5d, sample);
            }
            Check("alpha", opacity, opacityMoment);
            Check("light", light, lightMoment);
            if (style != EdgeStyle.Haze) Check("shadow", shadow, shadowMoment);
        }
    }

    [TestMethod]
    public void PushAccentCanBeSwitchedOffIndependentlyOfProgress()
    {
        foreach (var style in Enum.GetValues<EdgeStyle>())
        {
            var look = EdgeLook.Default with { Style = style, Pulse = true };
            using var soft = Frame(look, "Right", .5f, 0);
            using var hard = Frame(look, "Right", .5f, 1);
            Assert.IsFalse(Pixels(soft).AsSpan().SequenceEqual(Pixels(hard)), $"{style} ignored the push accent.");
            look = look with { Pulse = false };
            using var steady = Frame(look, "Right", .5f, 0);
            using var steadyHard = Frame(look, "Right", .5f, 1);
            Assert.IsTrue(Pixels(steady).AsSpan().SequenceEqual(Pixels(steadyHard)), $"{style} ignored the disabled accent.");
        }
    }

    [TestMethod]
    public void EachEdgeShowsContactPartialAndFullPressureEvenAtFixedIntensityAndPhase()
    {
        foreach (var style in Enum.GetValues<EdgeStyle>())
        foreach (string side in Sides)
        {
            var look = EdgeLook.Default with { Style = style };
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
                string sample = $"{style} {side} at {progress:P0}";
                Assert.IsTrue(ink && transparent, "Missing art or opaque overlay rectangle in " + sample);
                foreach (var previous in frames)
                    Assert.IsFalse(bytes.AsSpan().SequenceEqual(previous), "Pressure had no effect on " + sample);
                frames.Add(bytes);
            }
        }
        if (PreviewFolder() is { } folder)
        {
            SaveComparison(folder, false);
            SaveComparison(folder, true);
        }
    }

    private static string? PreviewFolder() =>
        Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS") is { Length: > 0 } path
            ? Directory.CreateDirectory(path).FullName : null;

    [TestMethod]
    public void VisibleAgainstMatchingLightAndDarkBackgrounds()
    {
        foreach (var style in Enum.GetValues<EdgeStyle>())
        {
            var look = EdgeLook.Default with { Style = style };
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
                Assert.IsTrue(visible >= 12, $"No contrasting core for {style} on {bg}.");
            }
        }
    }

    private static void SaveComparison(string folder, bool progress)
    {
        // Actual desktop renderer and dimensions, anchored to the lower
        // edge as in the gallery. The swatch backgrounds are solid colors.
        var styles = Mists;
        var dark = Color.FromArgb(19, 35, 47);
        var backdrops = new[] { EdgeLook.Default.Color, dark, Color.White, Color.Gray };
        string[] captions = progress ? ["134 px away", "Contact", "56% push", "Full push"] :
            ["Same color", "Dark", "White", "Gray"];
        const int margin = 18, labelWidth = 134, rowStart = 126, gap = 10;
        int width = EdgeLook.Default.Length + 14, height = EdgeLook.Default.Depth + 26;
        int pitch = width + gap, row = height + gap;
        using var sheet = new Bitmap(labelWidth + pitch * styles.Length - gap + margin,
            rowStart + row * captions.Length - gap + margin);
        using var g = Graphics.FromImage(sheet);
        using var ink = new SolidBrush(dark);
        using var muted = new SolidBrush(Color.FromArgb(62, 85, 81));
        using var title = new Font("Segoe UI", 25, FontStyle.Bold, GraphicsUnit.Pixel);
        using var label = new Font("Segoe UI", 16, FontStyle.Bold, GraphicsUnit.Pixel);
        using var note = new Font("Segoe UI", 16, FontStyle.Regular, GraphicsUnit.Pixel);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.Clear(Color.FromArgb(234, 240, 239));
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.DrawString(progress ? "Edge Lab    /    Mist from approach to full pressure" : "Edge Lab    /    Five mist styles on four backgrounds",
            title, ink, margin, 12);
        g.DrawString(progress ? "The glow begins 268 px from the edge. Pressure starts at contact." :
            "The top row matches the selected lime green exactly. All five previews use 56% pressure and the same 191 × 120 px settings.",
            note, muted, margin + 1, 51);
        for (int i = 0; i < styles.Length; i++)
        {
            int x = labelWidth + pitch * i;
            var look = EdgeLook.Default with { Style = styles[i] };
            g.DrawString(look.Style.ToString(), label, ink, new RectangleF(x, 85, width, 38), center);
            for (int j = 0; j < captions.Length; j++)
            {
                int y = rowStart + row * j;
                if (i == 0)
                    g.DrawString(captions[j], label, ink, new RectangleF(0, y, labelWidth, height), center);
                using var backdrop = new SolidBrush(progress ? dark : backdrops[j]);
                g.FillRectangle(backdrop, x, y, width, height);
                float fraction = !progress ? .56f : j switch
                {
                    0 => 1f - 134f / look.Approach,
                    1 => 0,
                    2 => .56f,
                    _ => 1,
                };
                using var sample = Frame(look, "Bottom", fraction, fraction == 0 ? 0 : .7f, progress && j == 0);
                g.DrawImageUnscaled(sample, x + (width - sample.Width) / 2, y + height - sample.Height);
            }
        }
        sheet.Save(Path.Combine(folder, progress ? "edge-mist-pressure.png" : "edge-mist-comparison.png"), ImageFormat.Png);
    }
}
