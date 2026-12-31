using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.PowerToys.Settings.UI.Library;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class TransferButtonTests
{
    private sealed class SettingsWithoutPolling : FrmMatrix
    {
        // Keep the real Load path but don't start the live network/input timer.
        protected override void OnShown(EventArgs e) { }
    }

    [STATestMethod]
    [DataRow(100)]
    [DataRow(125)]
    [DataRow(150)]
    [DataRow(200)]
    public void TransferStatesKeepTheSameTabStripAndStopAnimatingWhenHidden(int percent)
    {
        var original = Setting.Values;
        string machine = Common.MachineName;
        var folder = Directory.CreateTempSubdirectory("mwb-button-");
        string path = Path.Combine(folder.FullName, "prefs.json");
        try
        {
            Common.MachineName = "DESKTOP";
            var document = new MouseWithoutBordersSettings();
            document.Properties.SecurityKey.Value = "test-key";
            document.Properties.MachineMatrixString = ["DESKTOP", "LAPTOP", "STUDIO", ""];
            PortableSettingsStore.Write(path, JsonSerializer.Serialize(document, SettingsUtils.SerializerOptions));
            Setting.Values = new MouseWithoutBorders.Class.Settings(new SettingsUtils(path), false);
            Setting.Values.Username = "ui-test";
            using var form = new SettingsWithoutPolling();
            float scale = percent / 100f;
            form.Scale(new SizeF(scale, scale));
            using var font = new Font(form.Font.FontFamily, form.Font.SizeInPoints * scale);
            form.Font = font;
            form.Show();
            Application.DoEvents();
            var tabs = form.Controls.OfType<TabControl>().Single();
            var button = form.Controls.OfType<TransferButton>().Single();
            var client = form.ClientSize;
            var bounds = button.Bounds;
            var page = tabs.DisplayRectangle;

            Color Check(TransferSignal signal, string text, string? preview = null)
            {
                button.Display(signal, text);
                Assert.AreEqual("File Transfers", button.Text);
                Assert.AreEqual(client, form.ClientSize);
                Assert.AreEqual(page, tabs.DisplayRectangle);
                Assert.AreEqual(bounds, button.Bounds);
                Assert.IsTrue(button.Bottom <= page.Top && button.Left >= tabs.GetTabRect(tabs.TabCount - 1).Right + 2);
                Assert.AreSame(button, form.GetChildAtPoint(new Point(button.Left + 3, button.Top + 3)));
                Assert.IsTrue(button.Height >= button.Font.Height * 1.65, $"Room for two lines at {percent}%");
                if (text.Length > 0) StringAssert.Contains(button.AccessibleDescription!, text);
                if (signal != TransferSignal.Active || SystemInformation.HighContrast) Assert.IsFalse(button.Pulsing);
                using var picture = new Bitmap(button.Width, button.Height);
                button.DrawToBitmap(picture, button.ClientRectangle);
                string? output = Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS");
                if (preview != null && !string.IsNullOrEmpty(output))
                {
                    Directory.CreateDirectory(output);
                    using var frame = new Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(frame, new Rectangle(Point.Empty, frame.Size));
                    var origin = form.PointToScreen(button.Location);
                    origin.Offset(-form.Left, -form.Top);
                    DrawButton(frame, picture, origin);
                    frame.Save(Path.Combine(output, $"transfers-{preview}-{percent}.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                return picture.GetPixel(2, 2);
            }

            Check(TransferSignal.Idle, "");
            Check(TransferSignal.Active, "Preparing…");
            var blue = Check(TransferSignal.Active, "82 MB/s · ETA 30s", "active");
            var red = Check(TransferSignal.Failed, "1023 MB/s · ETA 59m 59s", "mixed");
            if (!SystemInformation.HighContrast)
            {
                Assert.IsTrue(blue.B > blue.R);
                Assert.IsTrue(red.R > red.B);
            }
            Check(TransferSignal.Failed, "");
            StringAssert.Contains(button.AccessibleDescription!, "failed");
            Assert.IsFalse(button.AccessibleDescription!.Contains("ETA"));
            Check(TransferSignal.Idle, "");
            Assert.IsFalse(button.AccessibleDescription!.Contains("failed"));
            Check(TransferSignal.Active, "Estimating…");
            form.Hide();
            Assert.IsFalse(button.Pulsing);
            button.Display(TransferSignal.Active, "82 MB/s · ETA 30s");
            Assert.IsFalse(button.Pulsing);
        }
        finally
        {
            Setting.Values = original;
            Common.MachineName = machine;
            folder.Delete(true);
        }
    }

    private static void DrawButton(Bitmap frame, Bitmap picture, Point origin)
    {
        // DrawToBitmap renders overlapping siblings in reverse order.
        using var g = Graphics.FromImage(frame);
        g.DrawImageUnscaled(picture, origin);
    }
}
