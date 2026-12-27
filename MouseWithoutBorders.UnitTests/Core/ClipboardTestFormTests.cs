// Licensed under the MIT license.
using System.Drawing;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class ClipboardTestFormTests
{
    [TestMethod]
    public void VerificationChecksTheWholeSampleAndNeverEchoesUnrelatedText()
    {
        foreach (int pattern in new[] { 0, 1, 2 })
        {
            var sample = new ClipboardSample(0x1234, 16_000, pattern);
            string text = sample.Generate();
            StringAssert.Contains(ClipboardTestForm.CheckText(text), "Verified test 00001234");
            StringAssert.Contains(ClipboardTestForm.CheckText(text), text.Length.ToString("N0"));
            int at = text.Length / 2;
            string edited = text[..at] + (text[at] == 'x' ? 'y' : 'x') + text[(at + 1)..];
            StringAssert.Contains(ClipboardTestForm.CheckText(edited), "text has changed");
            Assert.IsFalse(ClipboardTestForm.CheckText(text[..^1]).StartsWith("Verified"));
        }
        string unrelated = "Private text unrelated to clipboard testing";
        Assert.IsFalse(ClipboardTestForm.CheckText(unrelated).Contains(unrelated));
    }

    [TestMethod]
    public void SuiteIncludesMatchingTransportPairsAndLargeAutomaticSamples()
    {
        var steps = ClipboardBattery.Plan();
        Assert.AreEqual(24, steps.Length);
        Assert.AreEqual(new ClipboardBattery.Step(230400, 3, "Auto", "PNG"), steps.Single(s => s.Pattern == 3));
        Assert.AreEqual(new ClipboardBattery.Step(921600, 4, "Auto", "PNG"), steps.Single(s => s.Pattern == 4));
        Assert.IsTrue(steps[^1].Pattern < 3);
        Assert.IsTrue(steps.All(s => s.Characters is >= 128 and <= 8_000_000));
        foreach (string route in new[] { "Inline", "Persistent", "Background" })
            Assert.AreEqual(2, steps.Count(s => s.Pattern == 1 && s.Characters == 1_000_000 &&
                s.Route == route && s.Compression == "Fast"));
        Assert.AreEqual(2, steps.Count(s => s.Pattern == 1 && s.Characters == 1_000_000 &&
            s.Route == "Inline" && s.Compression == "Optimal"));
        foreach (int size in new[] { 4_000_000, 8_000_000 })
            Assert.IsTrue(steps.Any(s => s.Characters == size && s.Route == "Auto"));
    }

    [TestMethod]
    public void VerificationHandlesBothSyntheticImages()
    {
        foreach (var step in ClipboardBattery.Plan().Where(s => s.Pattern >= 3))
        {
            using var image = ClipboardPicture.Generate(new ClipboardSample(42, step.Characters, step.Pattern));
            StringAssert.Contains(ClipboardTestForm.CheckImage(image), "pixels match");
        }
    }

    [TestMethod]
    public void SummaryExcludesFailuresAndDifferentTargetsRoutesAndSettings()
    {
        var trial = new ClipboardTrial(1, 1_000_000, 1, 812345, "Inline", "Received by PC", 1) { Compression = "Fast" };
        ClipboardTrial[] rows =
        [
            .. Enumerable.Range(1, 20).Select(i => trial with { Token = i, Milliseconds = i }),
            trial with { Milliseconds = -1 },
            trial with { Status = "Received by OTHER", Milliseconds = 300 },
            trial with { Route = "Background", Milliseconds = 300 },
            trial with { Compression = "Optimal", Milliseconds = 300 },
            trial with { Pattern = 0, Milliseconds = 300 },
            trial with { Characters = 100_000, Milliseconds = 300 },
        ];
        Assert.AreEqual(new ClipboardBattery.Summary(20, 1, 20, 10.5, 19), ClipboardBattery.Statistics(rows, trial));
    }

    [TestMethod]
    public void ExportRetainsMissingStagesAndProtectsSpreadsheetCells()
    {
        var trial = new ClipboardTrial(0x1AB, 32000, 1, 12000, "Inline", "Received by PC", 4.25)
        {
            Compression = "Fast", EmptyMs = 0.25, IpcMs = 0.125, SendMs = 1.5, WriteMs = 0.75,
        };
        var csv = ClipboardBattery.Csv([trial with { Token = 42, Status = "  =1+1\r\n", Milliseconds = -1 }, trial]);
        var rows = csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.AreEqual(3, rows.Length);
        Assert.IsFalse(csv.Contains("Received by PC"));
        StringAssert.Contains(rows[0], "Empty ms");
        StringAssert.Contains(rows[0], "Ready ms");
        StringAssert.Contains(rows[1], "000001AB");
        StringAssert.Contains(rows[1], ",0.25,,0.125,,,1.5,,,0.75,4.25,1,4.25,4.25,4.25,4.25");
        StringAssert.Contains(rows[2], "'=1+1");
        StringAssert.EndsWith(rows[2], ",0,,,,");
    }

    [TestMethod]
    public Task TesterReusesItsWindowSupportsCustomCountsAndKeepsTheSelectedTrial() => ClipboardTestDesktop.Run(TesterReusesItsWindowSupportsCustomCountsAndKeepsTheSelectedTrialCore);

    private static void TesterReusesItsWindowSupportsCustomCountsAndKeepsTheSelectedTrialCore()
    {
        using var owner = new MiniLogForm("Example diagnostics");
        owner.Show();
        owner.Controls.OfType<Button>().Single(b => b.Name == "testClipboard").PerformClick();
        Application.DoEvents();
        using var form = owner.OwnedForms.OfType<ClipboardTestForm>().Single();
        Assert.IsTrue(ClipboardTrial.Open);
        ClipboardTestForm.Open(owner);
        Assert.AreSame(form, owner.OwnedForms.OfType<ClipboardTestForm>().Single());

        T Field<T>(string name) where T : Control => (T)form.Controls.Find(name, true).Single();
        Assert.IsFalse(Field<Button>("runTests").Enabled, "No compatible peer is connected.");
        Assert.IsFalse(Field<Button>("copySample").Enabled);
        Assert.IsFalse(Field<Button>("cancelTests").Enabled);
        Assert.IsFalse(Field<Button>("exportResults").Enabled);
        Assert.IsTrue(Field<Button>("verifyPaste").Enabled);
        Assert.AreEqual("Auto", Field<ComboBox>("sampleRoute").Text);
        Assert.AreEqual("Fast", Field<ComboBox>("sampleCompression").Text);
        Assert.AreEqual(1m, Field<NumericUpDown>("sampleRepeats").Value);
        var preset = Field<ComboBox>("samplePreset");
        var pattern = Field<ComboBox>("samplePattern");
        var characters = Field<NumericUpDown>("sampleCharacters");
        Assert.AreEqual(100_000m, characters.Value);
        Assert.AreEqual(0, pattern.SelectedIndex);
        for (int i = 2; i < preset.Items.Count; ++i)
        {
            preset.SelectedIndex = i;
            Assert.AreEqual(1, pattern.SelectedIndex);
            Assert.IsTrue(characters.Value >= 128 && characters.Value <= ClipboardSample.MaxCharacters);
        }
        Assert.IsTrue(characters.Value >= 32_000_000);
        characters.Value = 4321;
        Assert.AreEqual(0, preset.SelectedIndex);
        pattern.SelectedIndex = 2;
        Assert.AreEqual(4321m, characters.Value);
        pattern.SelectedIndex = 3;
        Assert.AreEqual(230400m, characters.Value);
        Assert.IsFalse(characters.Enabled);
        Assert.AreEqual("PNG", Field<ComboBox>("sampleCompression").Text);
        pattern.SelectedIndex = 4;
        Assert.AreEqual(921600m, characters.Value);
        Assert.IsFalse(Field<ComboBox>("sampleRoute").Enabled);
        preset.SelectedIndex = 1;
        Assert.IsTrue(characters.Enabled);
        Assert.AreEqual("Fast", Field<ComboBox>("sampleCompression").Text);

        var history = Field<ListView>("sampleHistory");
        static ClipboardTrial Trial(int id) => new(id, 16_000, 1, 0, "Background", "Pending", -1) { Compression = "Fast" };
        var trials = Enumerable.Range(1, 24).Select(Trial).ToArray();
        form.Display(trials);
        Assert.AreEqual(24, history.Items.Count);
        Assert.AreEqual("—", history.Items[0].SubItems[7].Text);
        history.Items[3].Selected = true;
        var receipt = new ClipboardTrial(4, 16_000, 1, 9502, "Background", "Received by LAPTOP", 7.5)
        {
            Compression = "Fast", EmptyMs = 1.5, CaptureMs = 2.0, IpcMs = .5, CompressMs = 1.2, ConnectMs = .6,
            SendMs = .7, ReceiveMs = .8, DecodeMs = .3, WriteMs = .9,
        };
        trials[3] = receipt;
        trials[4] = receipt with { Token = 5, Milliseconds = 9.5 };
        form.Display(new[] { Trial(25) }.Concat(trials).ToArray());
        Assert.AreEqual(24, history.Items.Count);
        Assert.AreEqual(1, history.SelectedItems.Count);
        var selected = history.SelectedItems[0];
        Assert.AreEqual("00000004", selected.Text);
        Assert.AreEqual(9502.ToString("N0"), selected.SubItems[3].Text);
        Assert.AreEqual("Fast", selected.SubItems[5].Text);
        Assert.AreEqual(1.5.ToString("N1"), selected.SubItems[6].Text);
        Assert.AreEqual(7.5.ToString("N1"), selected.SubItems[7].Text);
        Assert.AreEqual("Received by LAPTOP", selected.SubItems[8].Text);
        StringAssert.Contains(Field<Label>("testStatistics").Text, "Average " + 8.5.ToString("N1"));
        StringAssert.Contains(Field<Label>("testStages").Text, "Write " + 0.9.ToString("N1"));
        AssertLayout(form);
        SavePreview(form, "clipboard-test");
        form.Size = form.MinimumSize;
        form.PerformLayout();
        AssertLayout(form);
        form.Close();
        Assert.IsFalse(ClipboardTrial.Open);
    }

    [TestMethod]
    public Task ScaledBatteryLayoutAtOneHundredFortyPercent() => ClipboardTestDesktop.Run(ScaledBatteryLayoutAtOneHundredFortyPercentCore);

    private static void ScaledBatteryLayoutAtOneHundredFortyPercentCore()
    {
        using var owner = new MiniLogForm("Synthetic settings");
        owner.Show();
        ClipboardTestForm.Open(owner);
        Application.DoEvents();
        using var form = owner.OwnedForms.OfType<ClipboardTestForm>().Single();
        using var font = new Font(form.Font.FontFamily, form.Font.SizeInPoints * 1.4f);
        form.Scale(new SizeF(1.4f, 1.4f));
        form.Font = font;
        form.PerformLayout();
        var examples = ClipboardBattery.Plan().Select((step, i) =>
            new ClipboardTrial(i + 1, step.Characters, step.Pattern, step.Characters * 4 / 5,
                step.Route == "Auto" ? "Inline" : step.Route, "Received by LAPTOP", 5.5 + i)
            {
                Compression = step.Compression, EmptyMs = 1.7, CaptureMs = 2.5, IpcMs = .4, CompressMs = 1.7,
                ConnectMs = 0, SendMs = 1.5, ReceiveMs = 1.4, DecodeMs = 1.1, WriteMs = 1.3,
            }).Reverse().ToArray();
        form.Display(examples);
        var history = (ListView)form.Controls.Find("sampleHistory", true).Single();
        Assert.IsTrue(history.Items.Cast<ListViewItem>().Any(row => row.SubItems[1].Text == "Detail image" &&
            row.SubItems[2].Text == 921600.ToString("N0") && row.SubItems[5].Text == "PNG"));
        StringAssert.Contains(ClipboardBattery.Csv(examples), ",921600,pixels,");
        AssertLayout(form);
        SavePreview(form, "clipboard-test-140");
        form.Close();
    }

    private static void SavePreview(ClipboardTestForm form, string name)
    {
        var folder = Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS");
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
            using var image = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
            image.Save(Path.Combine(folder, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    private static void AssertLayout(ClipboardTestForm form)
    {
        var bounds = new List<Rectangle>();
        foreach (var name in new[] { "runTests", "cancelTests", "clearResults", "exportResults", "verifyPaste",
            "samplePreset", "samplePattern", "sampleCharacters", "sampleRoute", "sampleCompression",
            "sampleRepeats", "copySample", "sampleHistory", "testStatistics", "testStages", "testProgress" })
        {
            var field = form.Controls.Find(name, true).Single();
            Assert.IsTrue(field.Visible && field.Parent!.ClientRectangle.Contains(field.Bounds),
                $"{name} {field.Bounds} in {field.Parent!.ClientRectangle}");
            Rectangle screen = field.Parent.RectangleToScreen(field.Bounds);
            Assert.IsTrue(form.RectangleToScreen(form.ClientRectangle).Contains(screen), $"{name} extends past the window");
            Assert.IsFalse(bounds.Any(r => r.IntersectsWith(screen)), name);
            bounds.Add(screen);
            if (field is Button)
            {
                Assert.IsTrue(field.Height < 3 * field.Font.Height);
                Assert.IsTrue(field.Width >= TextRenderer.MeasureText(field.Text.Replace("&", ""), field.Font).Width, name);
            }
            if (field is ListView) Assert.IsTrue(field.Height >= 4 * field.Font.Height);
        }
    }
}
