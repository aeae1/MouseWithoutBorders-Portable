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

    [STATestMethod]
    public void TesterReusesItsWindowSupportsCustomCountsAndKeepsTheSelectedTrial()
    {
        using var owner = new MiniLogForm("Example diagnostics");
        owner.Show();
        owner.Controls.OfType<Button>().Single(b => b.Name == "testClipboard").PerformClick();
        Application.DoEvents();
        var form = owner.OwnedForms.OfType<ClipboardTestForm>().Single();
        Assert.IsTrue(ClipboardTrial.Open);
        ClipboardTestForm.Open(owner);
        Assert.AreSame(form, owner.OwnedForms.OfType<ClipboardTestForm>().Single());

        T Field<T>(string name) where T : Control => (T)form.Controls.Find(name, true).Single();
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

        var history = Field<ListView>("sampleHistory");
        static ClipboardTrial Trial(int id) => new(id, 16_000, 1, 0, "Background", "Pending", -1);
        var trials = Enumerable.Range(1, 24).Select(Trial).ToArray();
        form.Display(trials);
        Assert.AreEqual(24, history.Items.Count);
        Assert.AreEqual("—", history.Items[0].SubItems[5].Text);
        history.Items[3].Selected = true;
        var receipt = new ClipboardTrial(4, 16_000, 1, 9502, "Background", "Received by LAPTOP", 7.5);
        trials[3] = receipt;
        form.Display(new[] { Trial(25) }.Concat(trials).ToArray());
        Assert.AreEqual(24, history.Items.Count);
        Assert.AreEqual(1, history.SelectedItems.Count);
        var selected = history.SelectedItems[0];
        Assert.AreEqual("00000004", selected.Text);
        Assert.AreEqual(9502.ToString("N0"), selected.SubItems[3].Text);
        Assert.AreEqual(7.5.ToString("N1"), selected.SubItems[5].Text);
        Assert.AreEqual("Received by LAPTOP", selected.SubItems[6].Text);
        var folder = Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS");
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
            using var image = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
            image.Save(Path.Combine(folder, "clipboard-test.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        form.Size = form.MinimumSize;
        form.PerformLayout();
        foreach (var name in new[] { "samplePreset", "samplePattern", "sampleCharacters", "copySample", "verifyPaste", "sampleHistory" })
        {
            var field = Field<Control>(name);
            Assert.IsTrue(field.Visible && field.Parent!.ClientRectangle.Contains(field.Bounds),
                $"{name} {field.Bounds} in {field.Parent!.ClientRectangle}");
            Rectangle screen = field.Parent.RectangleToScreen(field.Bounds);
            Assert.IsTrue(form.RectangleToScreen(form.ClientRectangle).Contains(screen), $"{name} extends past the window");
            if (field is Button) Assert.IsTrue(field.Height < 3 * field.Font.Height);
            if (field is ListView) Assert.IsTrue(field.Height >= 4 * field.Font.Height);
        }
        form.Close();
        Assert.IsFalse(ClipboardTrial.Open);
    }
}
