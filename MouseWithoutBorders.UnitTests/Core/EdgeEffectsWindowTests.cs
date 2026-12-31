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
    private static readonly EdgeStyle[] SoftGlows = [EdgeStyle.Mist, EdgeStyle.Bloom, EdgeStyle.Beam, EdgeStyle.Aura];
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
            Assert.AreEqual("Left", Find<ComboBox>(window, "Side").Text);
            Assert.IsTrue(Find<CheckBox>(window, "Auto").Checked);
            Assert.AreEqual(new EdgeLook(EdgeStyle.Glow, Color.FromArgb(153, 222, 36),
                148, 120, 100, 100, 139, true, true, true, false, 120), EdgeLook.Current);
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
            Find<CheckBox>(window, "Light").Checked = percent == 150;
            Assert.AreEqual(look, EdgeLook.Current, "Preview controls must not alter the desktop effect.");
            Find<TrackBar>(window, "Speed").Value = EdgeLook.Default.Speed;
            Find<ComboBox>(window, "Side").SelectedItem = "Left";
            pressure.Value = 72;
            if (PreviewFolder() is { } folder)
            {
                using var bitmap = Capture(window);
                bitmap.Save(Path.Combine(folder, $"edge-visuals-{percent}.png"), ImageFormat.Png);
                Find<Button>(window, "StyleBloom").PerformClick();
                pressure.Value = -13;
                using var approach = Capture(window);
                approach.Save(Path.Combine(folder, $"edge-approach-{percent}.png"), ImageFormat.Png);
            }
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

    private static Bitmap Frame(EdgeLook look, string side, float progress, float intensity = .7f, bool approach = false)
    {
        bool vertical = side is "Left" or "Right";
        int depth = look.Depth + 12, length = look.Length + 12;
        var frame = new Bitmap(vertical ? depth : length, vertical ? length : depth, PixelFormat.Format32bppPArgb);
        var anchor = new PointF(side switch { "Left" => 0, "Right" => frame.Width - 1, _ => frame.Width / 2 },
            side switch { "Top" => 0, "Bottom" => frame.Height - 1, _ => frame.Height / 2 });
        using var g = Graphics.FromImage(frame);
        if (approach) EdgeEffectArt.DrawApproach(g, anchor, side, look, progress, .45f, 1f);
        else EdgeEffectArt.Draw(g, anchor, side, look, progress, intensity, .45f, 1f);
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

        foreach (var style in SoftGlows)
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

    private static void SaveComparison(string folder, bool glowOnly)
    {
        // Render each side on its own transparent surface, exactly as on the desktop.
        var styles = glowOnly ? SoftGlows : Enum.GetValues<EdgeStyle>();
        int columns = glowOnly ? 4 : 6, groups = styles.Length / columns;
        int rows = glowOnly ? 4 : 3;
        int pitch = 2 * (EdgeLook.Default.Depth + 12) + 14, row = EdgeLook.Default.Length + 24;
        int section = 58 + row * rows;
        using var sheet = new Bitmap(138 + pitch * columns, 76 + section * groups);
        using var g = Graphics.FromImage(sheet);
        using var dark = new SolidBrush(Color.FromArgb(23, 38, 44));
        using var title = new Font("Segoe UI", 15, FontStyle.Bold);
        using var label = new Font("Segoe UI", 11, FontStyle.Bold);
        using var center = new StringFormat { Alignment = StringAlignment.Center };
        g.Clear(Color.FromArgb(237, 242, 241));
        g.DrawString(glowOnly ? "Edge Lab    /    Glow without a bar" : "Edge Lab    /    Push progress on dark and light screens",
            title, dark, 22, 16);
        for (int group = 0; group < groups; group++)
        for (int rowIndex = 0; rowIndex < rows; rowIndex++)
        {
            int y = 100 + group * section + row * rowIndex;
            int stage = rowIndex - (glowOnly ? 1 : 0);
            string caption = stage switch { -1 => "40 px away", 0 => "Contact", _ => $"{stage * 50}% push" };
            g.DrawString(caption, label, dark, 63, y + row / 2 - 16, center);
            float fraction = stage < 0 ? 1f - 40f / EdgeLook.Default.Approach : stage / 2f;
            for (int i = 0; i < columns; i++)
            {
                var look = EdgeLook.Default with { Style = styles[group * columns + i] };
                float strength = stage <= 0 ? 0f : .7f;
                using var right = Frame(look, "Right", fraction, strength, stage < 0);
                using var left = Frame(look, "Left", fraction, strength, stage < 0);
                int x = 124 + pitch * i;
                if (rowIndex == 0) g.DrawString(look.Style.ToString(), label, dark, x + right.Width, y - 29, center);
                g.FillRectangle(dark, x, y, right.Width, right.Height);
                g.FillRectangle(Brushes.White, x + right.Width, y, left.Width, left.Height);
                g.DrawImageUnscaled(right, x, y);
                g.DrawImageUnscaled(left, x + right.Width, y);
            }
        }
        sheet.Save(Path.Combine(folder, glowOnly ? "edge-glows-comparison.png" : "edge-visuals-comparison.png"), ImageFormat.Png);
    }
}
