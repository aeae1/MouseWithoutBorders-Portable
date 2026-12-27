// Licensed under the MIT license.
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using SharedClipboard = MouseWithoutBorders.Core.Clipboard;
using WindowsClipboard = System.Windows.Forms.Clipboard;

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
        StringAssert.EndsWith(string.Join(",", rows[2].Split(',').Take(64)), ",0,,,,");
    }

    [TestMethod]
    public Task TesterReusesItsWindowSupportsCustomCountsAndKeepsTheSelectedTrial() => ClipboardTestDesktop.Run(() =>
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
        Assert.IsFalse(Field<Button>("runTests").Enabled);
        Assert.IsFalse(Field<Button>("quickTests").Enabled);
        Assert.IsFalse(Field<Button>("robustnessTests").Enabled);
        Assert.IsFalse(Field<Button>("resumeTests").Enabled);
        var options = Field<Button>("moreTests").ContextMenuStrip!.Items;
        Assert.IsFalse(options["clearTimingTests"]!.Enabled);
        StringAssert.Contains(options["clearTimingTests"]!.Text, "Clear timing (82 transfers, both directions)");
        Assert.IsFalse(options["imageTests"]!.Enabled);
        StringAssert.Contains(options["imageTests"]!.Text, "Images");
        Assert.IsFalse(options["enduranceTests"]!.Enabled);
        Assert.IsFalse(options["allTests"]!.Enabled);
        StringAssert.Contains(options["autoSaveNotice"]!.Text, "CSV in Clipboard-tests");
        Assert.IsNotNull(options["customTests"]);
        Assert.IsFalse(Field<Button>("cancelTests").Enabled);
        Assert.IsFalse(Field<Button>("copyResults").Enabled);
        Assert.IsFalse(Field<Button>("exportResults").Enabled);
        Assert.IsTrue(Field<Button>("verifyPaste").Enabled);
        StringAssert.Contains(Field<Label>("testWarning").Text, "BOTH clipboards");
        StringAssert.Contains(Field<Label>("testGuide").Text, "generated text and images");
        StringAssert.Contains(Field<Label>("testGuide").Text, "Ctrl+C");

        var history = Field<ListView>("sampleHistory");
        static ClipboardTrial Trial(int id) => new(id, 16_000, 1, 0, "Background", "Pending", -1) { Compression = "Fast" };
        var trials = Enumerable.Range(1, 800).Select(Trial).ToArray();
        form.Display(trials);
        Assert.AreEqual(800, history.Items.Count);
        Assert.AreEqual("—", history.Items[0].SubItems[7].Text);
        var pinned = history.Items[303];
        pinned.Selected = true;
        history.TopItem = history.Items[300];
        var receipt = new ClipboardTrial(304, 16_000, 1, 9502, "Background", "Received by LAPTOP", 7.5)
        {
            Phase = "Transport", Direction = "B to A", Mode = "Snapshot", Repeat = 3, Validation = "Verified",
            Compression = "Fast", EmptyMs = 1.5, CaptureMs = 2.0, IpcMs = .5, CompressMs = 1.2, ConnectMs = .6,
            SendMs = .7, ReceiveMs = .8, DecodeMs = .3, WriteMs = .9, NotificationMs = .4, LocalWriteMs = .3,
            MemoryMiB = 72,
        };
        trials[303] = receipt;
        trials[304] = receipt with { Token = 305, Milliseconds = 9.5, Repeat = 4 };
        form.Display([Trial(801), .. trials]);
        Assert.AreEqual(801, history.Items.Count);
        // The first sample of a rapid copy disappears when the second arrives.
        form.Display([Trial(802), .. trials]);
        Assert.AreEqual(801, history.Items.Count);
        Assert.AreEqual(802, (int)history.Items[0].Tag!);
        Assert.AreEqual(1, history.SelectedItems.Count);
        var selected = history.SelectedItems[0];
        Assert.AreSame(pinned, selected, "Updating a receipt should not rebuild completed rows.");
        Assert.IsTrue(history.TopItem!.Index > 200, "New results jumped away from the selected trial.");
        Assert.AreEqual("B to A", selected.Text);
        Assert.AreEqual(9502.ToString("N0"), selected.SubItems[3].Text);
        Assert.AreEqual("Fast", selected.SubItems[5].Text);
        Assert.AreEqual(1.5.ToString("N1"), selected.SubItems[6].Text);
        Assert.AreEqual(7.5.ToString("N1"), selected.SubItems[7].Text);
        Assert.AreEqual("Received", selected.SubItems[8].Text);
        StringAssert.Contains(Field<Label>("testStatistics").Text, "Average " + 8.5.ToString("N1"));
        StringAssert.Contains(Field<Label>("testSelection").Text, "Repeat 3");
        StringAssert.Contains(Field<Label>("testSelection").Text, "Verified");
        StringAssert.Contains(Field<Label>("testStages").Text, "Write " + 0.9.ToString("N1"));
        StringAssert.Contains(Field<Label>("testStages").Text, "Notification " + 0.4.ToString("N1"));
        StringAssert.Contains(Field<Label>("testStages").Text, "72 MiB");
        form.Size = form.MinimumSize;
        form.PerformLayout();
        AssertLayout(form);
        var timing = receipt with
        {
            Phase = "Clear timing", Mode = "Queued", SplitCapture = true, PriorCharacters = 8_000_000,
            Characters = 128, NotificationMs = 1, EmptyMs = 10, Milliseconds = 13, ClearQueuedMs = 2.5,
            ClearQueueMs = .5, ClearRoundTripMs = 7, ClearDispatchMs = .3, ClearAttemptMs = .2, ClearRetries = 2,
        };
        form.Display([timing]);
        StringAssert.Contains(Field<Label>("testSelection").Text, "Split");
        StringAssert.Contains(Field<Label>("testStatistics").Text, $"Previous {8_000_000:N0}  →  New 128");
        StringAssert.Contains(Field<Label>("testStatistics").Text, "Notify to empty " + 9.ToString("N1"));
        var stages = Field<Label>("testStages").Text;
        StringAssert.Contains(stages, "Notify to queue " + 1.5.ToString("N1"));
        StringAssert.Contains(stages, "Queue wait " + 0.5.ToString("N1"));
        StringAssert.Contains(stages, "Round trip " + 7.ToString("N1"));
        StringAssert.Contains(stages, "UI dispatch " + 0.3.ToString("N1"));
        StringAssert.Contains(stages, "Clear attempts " + 0.2.ToString("N1"));
        StringAssert.Contains(stages, "Retries 2");
        AssertLayout(form);
        form.Display([Trial(803) with { Phase = "Clear setup" }]);
        StringAssert.Contains(Field<Label>("testSelection").Text, "Combined");
        StringAssert.Contains(Field<Label>("testStatistics").Text, "Previous —");
        StringAssert.Contains(Field<Label>("testStages").Text, "Retries —");
        var simulation = new ClipboardTrial(999, 480, 7, 0, "", "Passed", -1)
        {
            Direction = "Local", Phase = "Read formats", SimulationMs = 3.5, Validation = "All reads matched",
        };
        form.Display([simulation]);
        StringAssert.Contains(Field<Label>("testSelection").Text, "Read formats");
        StringAssert.Contains(Field<Label>("testStatistics").Text, "480 bytes read");
        StringAssert.Contains(Field<Label>("testStatistics").Text, 3.5.ToString("N1") + " ms");
        StringAssert.Contains(Field<Label>("testStages").Text, "All reads matched");
        StringAssert.Contains(ClipboardBattery.Csv([simulation]), ",480,bytes,");
        form.Display([]);
        Assert.AreEqual(0, history.Items.Count);
        form.Close();
        Assert.IsFalse(ClipboardTrial.Open);
    });

    [TestMethod]
    public Task CopyResultsAndShortcutUseFreshMetadataAndPreserveTheStopReason() => ClipboardTestDesktop.Run(() =>
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            System.Diagnostics.Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        bool share = Setting.Values.ShareClipboard;
        var sockets = Common.Sk;
        var prior = SharedClipboard.Published;
        var drag = SharedClipboard.LastDragDropFile;
        long copied = SharedClipboard.clipboardCopiedTime;
        try
        {
            Common.Sk = null;
            Setting.Values.ShareClipboard = false;
            SharedClipboard.Published = null;
            WindowsClipboard.SetText("Untouched");
            using var owner = new MiniLogForm("PRIVATE DIAGNOSTICS");
            owner.Show();
            ClipboardTestForm.Open(owner);
            Application.DoEvents();
            using var form = owner.OwnedForms.OfType<ClipboardTestForm>().Single();
            var copy = (Button)form.Controls.Find("copyResults", true).Single();
            var status = (Label)form.Controls.Find("sampleResult", true).Single();
            const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var process = typeof(ClipboardTestForm).GetMethod("ProcessCmdKey", Hidden)!;
            void Shortcut() => Assert.IsTrue((bool)process.Invoke(form, [new Message(), Keys.Control | Keys.C])!);
            string Expected() => ClipboardReport.Format(ClipboardTrial.Snapshot(), ClipboardRun.Status,
                ClipboardRun.Progress, ClipboardRun.Maximum);

            Shortcut();
            Assert.AreEqual("Untouched", WindowsClipboard.GetText());
            // A failure can occur before the very first sample is published.
            const string reason = "Stopped at step 1. Peer skipped copy.";
            typeof(ClipboardRun).GetProperty("Status", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, reason);
            form.RefreshState();
            Assert.IsTrue(copy.Enabled);
            Assert.IsFalse(form.Controls.Find("exportResults", true).Single().Enabled);
            copy.PerformClick();
            Assert.AreEqual(Expected(), WindowsClipboard.GetText());
            StringAssert.Contains(status.Text, reason);
            StringAssert.Contains(status.Text, "copied");

            // A result that arrived after the last UI tick must still be in the report.
            ClipboardTrial.Store(new ClipboardTrial(70, 128, 1, 304, "Inline", "Received by PRIVATE-HOST", 14.5)
            {
                Phase = "Capture", Row = 1, Validation = "Verified", EmptyMs = 4.25,
            });
            WindowsClipboard.SetText("Unrelated text");
            var exporting = typeof(ClipboardTestForm).GetField("exporting", Hidden)!;
            exporting.SetValue(form, true);
            form.RefreshState();
            Assert.IsFalse(copy.Enabled);
            Shortcut();
            Assert.AreEqual("Unrelated text", WindowsClipboard.GetText());
            exporting.SetValue(form, false);
            form.RefreshState();
            ClipboardTrial.Store(new ClipboardTrial(71, 32000, 1, 46910, "Inline", "Peer skipped copy", -1)
            {
                Phase = "Crossover", Row = 2, EmptyMs = 6,
            });
            Shortcut();
            string text = WindowsClipboard.GetText();
            Assert.AreEqual(Expected(), text);
            Assert.IsFalse(text.Contains("PRIVATE", StringComparison.Ordinal));
            Assert.IsNull(SharedClipboard.Published);
            Assert.AreEqual(2, ClipboardTrial.Snapshot().Length);
            StringAssert.Contains(status.Text, reason);
            ClipboardRun.Clear();
            form.RefreshState();
            Assert.IsFalse(copy.Enabled);
            Shortcut();
            Assert.AreEqual(text, WindowsClipboard.GetText());
        }
        finally
        {
            ClipboardRun.Clear();
            Common.Sk = sockets;
            Setting.Values.ShareClipboard = share;
            SharedClipboard.Published = prior;
            SharedClipboard.LastDragDropFile = drag;
            SharedClipboard.clipboardCopiedTime = copied;
            WindowsClipboard.Clear();
        }
    });

    [TestMethod]
    public Task CustomTestsKeepImageSizesFixedAndRestoreTextControls() => ClipboardTestDesktop.Run(() =>
    {
        using var setup = new ClipboardTestForm.CustomDialog([new ClipboardBattery.Step(100_000, 0)], true);
        setup.Show();
        T Field<T>(string name) where T : Control => (T)setup.Controls.Find(name, true).Single();
        Assert.AreEqual("Auto", Field<ComboBox>("sampleRoute").Text);
        Assert.AreEqual("Fast", Field<ComboBox>("sampleCompression").Text);
        var repeats = Field<NumericUpDown>("sampleRepeats");
        Assert.AreEqual(1m, repeats.Value);
        var preset = Field<ComboBox>("samplePreset");
        var pattern = Field<ComboBox>("samplePattern");
        var characters = Field<NumericUpDown>("sampleCharacters");
        Assert.AreEqual(100_000m, characters.Value);
        Assert.AreEqual(0, pattern.SelectedIndex);
        Assert.AreEqual(8_000_000m, characters.Maximum);
        decimal lastSize = 0;
        for (int i = 2; i < preset.Items.Count; ++i)
        {
            preset.SelectedIndex = i;
            Assert.AreEqual(1, pattern.SelectedIndex);
            Assert.IsTrue(characters.Value >= 128 && characters.Value <= ClipboardSample.MaxCharacters);
            Assert.IsTrue(characters.Value > lastSize);
            lastSize = characters.Value;
        }
        Assert.AreEqual(characters.Maximum, lastSize);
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
        repeats.Value = 5;
        var plan = setup.Selection();
        Assert.AreEqual(5, plan.Length);
        Assert.IsTrue(plan.All(s => s.Pattern == 4 && s.Compression == "PNG" && s.Characters == 921600));
        preset.SelectedIndex = 1;
        Assert.IsTrue(characters.Enabled);
        Assert.AreEqual("Fast", Field<ComboBox>("sampleCompression").Text);
        Assert.AreEqual(100000, setup.Selection()[0].Characters);
    });

    [TestMethod]
    [DataRow(100, 100)]
    [DataRow(125, 125)]
    [DataRow(150, 150)]
    [DataRow(200, 200)]
    [DataRow(100, 150)]
    [DataRow(100, 200)]
    public Task MiniLogKeepsAllButtonsVisibleWhenResized(int dpi, int text) => ClipboardTestDesktop.Run(() =>
    {
        using var font = new Font(SystemFonts.MessageBoxFont!.FontFamily, SystemFonts.MessageBoxFont.SizeInPoints * text / 100f);
        using var log = new MiniLogForm("Connected to LAPTOP\r\nRound trip 5 ms");
        log.Show();
        log.Scale(new SizeF(dpi / 100f, dpi / 100f));
        log.Font = font;
        var initial = log.Size;
        var report = log.Controls.OfType<TextBox>().Single();
        var buttons = log.Controls.OfType<Button>().ToArray();
        Assert.AreEqual(3, buttons.Length);
        Assert.AreEqual("Test transfers…", buttons.Single(b => b.Name == "testTransfers").Text.Replace("&", ""));
        log.PerformLayout();
        var original = buttons.Select(b => b.Size).ToArray();
        foreach (var size in new[] { initial, log.MinimumSize, initial })
        {
            log.Size = size;
            log.PerformLayout();
            Application.DoEvents();
            CollectionAssert.AreEqual(original, buttons.Select(b => b.Size).ToArray(), "Buttons grew during layout.");
            AssertLayout(log);
            Assert.IsTrue(report.ClientSize.Height >= report.Font.Height, $"Log text must stay visible in {report.Bounds}.");
            foreach (Button button in buttons)
            {
                Assert.IsTrue(button.Height <= button.Font.Height * 3, button.Name);
                Assert.IsTrue(button.Top > report.Bottom && button.Bottom <= log.ClientSize.Height - log.Padding.Bottom, button.Name);
            }
            if (size == log.MinimumSize) SavePreview(log, $"mini-log-{dpi}-text-{text}");
        }
    });

    [TestMethod]
    [DataRow(100, 100)]
    [DataRow(140, 140)]
    [DataRow(100, 140)]
    [DataRow(200, 200)]
    public Task ResultsAndCustomOptionsFitAtIndependentTextAndDisplayScales(int dpi, int text) => ClipboardTestDesktop.Run(() =>
    {
        // Keep the shared font alive through both forms' disposal.
        using var font = new Font(SystemFonts.MessageBoxFont!.FontFamily, SystemFonts.MessageBoxFont.SizeInPoints * text / 100f);
        using var owner = new MiniLogForm("Synthetic settings");
        owner.Show();
        ClipboardTestForm.Open(owner);
        Application.DoEvents();
        using var form = owner.OwnedForms.OfType<ClipboardTestForm>().Single();
        form.Scale(new SizeF(dpi / 100f, dpi / 100f));
        form.Font = font;
        var examples = ClipboardBattery.Plan().Select((step, i) =>
            new ClipboardTrial(i + 1, step.Characters, step.Pattern, step.Characters * 4 / 5,
                step.Route == "Auto" ? "Inline" : step.Route, "Received by LAPTOP", 5.5 + i)
            {
                Phase = "Transport", Direction = i % 2 == 0 ? "A to B" : "B to A", Mode = "Snapshot",
                Repeat = i % 3 + 1, Validation = "Verified", LocalWriteMs = 0.6, NotificationMs = 0.9,
                Compression = step.Compression, EmptyMs = 1.7, CaptureMs = 2.5, IpcMs = .4, CompressMs = 1.7,
                ConnectMs = 0, SendMs = 1.5, ReceiveMs = 1.4, DecodeMs = 1.1, WriteMs = 1.3,
            }).Reverse().ToArray();
        form.Display(examples);
        form.ShowProgress("LAPTOP", "B to A · Transport comparison · Repeat 3 · 1,000,000 characters · Waiting for confirmation", 352, 720);
        var history = (ListView)form.Controls.Find("sampleHistory", true).Single();
        Assert.IsTrue(history.Items.Cast<ListViewItem>().Any(row => row.SubItems[1].Text == "Detail image" &&
            row.SubItems[2].Text == 921600.ToString("N0") && row.SubItems[5].Text == "PNG"));
        Assert.AreEqual(352, ((ProgressBar)form.Controls.Find("testProgress", true).Single()).Value);
        var suffix = dpi == text ? (dpi == 100 ? "" : $"-{dpi}") : $"-{dpi}-text-{text}";
        AssertLayout(form);
        SavePreview(form, "clipboard-test" + suffix);

        foreach (var row in examples.Reverse()) ClipboardTrial.Store(row);
        form.RefreshState();
        Assert.IsTrue(form.Controls.Find("copyResults", true).Single().Enabled);
        Assert.IsTrue(form.Controls.Find("exportResults", true).Single().Enabled);
        form.ShowProgress("LAPTOP", "Stopped at step 495. Copy results to share the partial report.", 494, 872);
        AssertLayout(form);
        if (dpi == 100 && text == 100) SavePreview(form, "clipboard-copy-results");

        using var custom = new ClipboardTestForm.CustomDialog([new ClipboardBattery.Step(1_000_000, 1)], true);
        custom.Font = font;
        custom.Show();
        custom.PerformLayout();
        AssertLayout(custom);
        SavePreview(custom, "clipboard-custom" + suffix);
    });

    private static void SavePreview(System.Windows.Forms.Form form, string name)
    {
        var folder = Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS");
        if (string.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        using var image = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
        image.Save(Path.Combine(folder, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
    }

    private static void AssertLayout(System.Windows.Forms.Form form)
    {
        var bounds = new List<Rectangle>();
        foreach (Control field in form.Controls)
        {
            string name = field.Name;
            Assert.IsTrue(field.Visible && form.ClientRectangle.Contains(field.Bounds),
                $"{name} {field.Bounds} outside {form.ClientRectangle}");
            Assert.IsFalse(bounds.Any(r => r.IntersectsWith(field.Bounds)), $"{name} overlaps another control");
            bounds.Add(field.Bounds);
            if (field is Button)
            {
                Assert.IsTrue(field.Height >= field.Font.Height + 4, name);
                Assert.IsTrue(field.Width >= TextRenderer.MeasureText(field.Text.Replace("&", ""), field.Font).Width + 4, name);
            }
            if (field is Label label)
            {
                int width = label.Width - label.Padding.Horizontal;
                var size = TextRenderer.MeasureText(label.Text, label.Font, new Size(width, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
                Assert.IsTrue(label.Height >= size.Height, $"{name} needs {size.Height} in {label.Bounds}");
            }
            if (field is ComboBox combo)
            {
                int widest = combo.Items.Cast<object>().Max(item => TextRenderer.MeasureText(item.ToString(), combo.Font).Width);
                Assert.IsTrue(combo.ClientSize.Width >= widest + SystemInformation.VerticalScrollBarWidth, name);
                Assert.IsTrue(combo.Height >= combo.Font.Height, name);
            }
            if (field is ListView list)
            {
                Assert.IsTrue(list.Height >= 5 * list.Font.Height, $"Only {list.Height} for list with font {list.Font.Height}");
                Assert.IsTrue(list.Columns.Cast<ColumnHeader>().Sum(c => c.Width) <= list.ClientSize.Width,
                    "Results must not need horizontal scrolling.");
                Assert.IsTrue(list.Columns[8].Width >= TextRenderer.MeasureText("Received", list.Font).Width,
                    "Leave room for the status column.");
            }
        }
    }
}
