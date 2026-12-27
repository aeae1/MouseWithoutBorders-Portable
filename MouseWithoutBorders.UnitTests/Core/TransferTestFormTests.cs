// Licensed under the MIT license.
using System.Drawing;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class TransferTestFormTests
{
    [TestMethod]
    public Task OpensFromMiniLogAndStaysIdleWithoutAnEligiblePeer() => ClipboardTestDesktop.Run(() =>
    {
        using var owner = new MiniLogForm("Private diagnostics");
        owner.Show();
        owner.Controls.OfType<Button>().Single(b => b.Name == "testTransfers").PerformClick();
        Application.DoEvents();
        using var form = owner.OwnedForms.OfType<TransferTestForm>().Single();
        TransferTestForm.Open(owner);
        Assert.AreSame(form, owner.OwnedForms.OfType<TransferTestForm>().Single());
        Assert.IsFalse(TransferLab.View().Running);
        Assert.IsFalse(form.Controls["fullTransfer"]!.Enabled);
        Assert.IsFalse(form.Controls["quickTransfer"]!.Enabled);
        Assert.IsFalse(form.Controls["stopTransfer"]!.Enabled);
        string budget = form.Controls["transferBudget"]!.Text;
        StringAssert.Contains(budget, $"Full {TransferPhase.Plan(true).Length} stages");
        StringAssert.Contains(budget, $"Quick {TransferPhase.Plan(false).Length} stages");
        StringAssert.Contains(budget, "12 GiB");
        StringAssert.Contains(budget, "2 GiB");
        StringAssert.Contains(form.Controls["transferDetails"]!.Text, "No input is required");
        Assert.IsFalse(form.Controls.OfType<TextBox>().Any(t => t.Text.Contains("Private diagnostics")));
        form.Close();
        Assert.IsFalse(TransferLab.View().Running);
    });

    [TestMethod]
    [DataRow(100, 100)]
    [DataRow(125, 125)]
    [DataRow(150, 150)]
    [DataRow(200, 200)]
    [DataRow(100, 150)]
    [DataRow(100, 200)]
    public Task BothDirectionsAndTimingDetailsFitAtIndependentScales(int dpi, int text) => ClipboardTestDesktop.Run(() =>
    {
        using var font = new Font(SystemFonts.MessageBoxFont!.FontFamily, SystemFonts.MessageBoxFont.SizeInPoints * text / 100f);
        using var owner = new MiniLogForm("Example");
        owner.Show();
        TransferTestForm.Open(owner);
        Application.DoEvents();
        using var form = owner.OwnedForms.OfType<TransferTestForm>().Single();
        form.Scale(new SizeF(dpi / 100f, dpi / 100f));
        form.Font = font;
        var active = new TransferLatency
        {
            Sent = 110, Replies = 110, UdpSent = 110, UdpReplies = 110,
            Median = 5, P95 = 7, P99 = 12, Max = 18, QueuePeak = 1,
            UdpMedian = 3.2, UdpP95 = 5, UdpMax = 8,
        };
        var rows = TransferPhase.Plan(true).Select(p => new TransferTrial
        {
            Direction = p.Direction, Step = p.Step, Mode = p.Mode, Target = p.Target, Pass = p.Pass,
            Rate = p.Mode == "Idle" ? 0 : p.Target > 0 ? p.Target * .9 : 13.5,
            Seconds = p.DurationMs / 1000d, Bytes = p.Mode == "Idle" ? 0 : 32L << 20,
            Chunks = p.Mode == "Idle" ? 0 : 8, ChunkKiB = p.Chunk / 1024,
            LowRate = 8, HighRate = 20, EndRate = 16, Raises = 4, Cuts = 1,
            HighResolution = p.Mode is "Precise" or "Balanced" or "Latency" or "Live",
            RequestedMs = 244.5, WaitMs = 263, Emergency = 2,
            Latency = new TransferLatency
            {
                Sent = 220, Replies = 220, UdpSent = 220, UdpReplies = 220,
                Median = 4, P95 = p.Mode == "Idle" ? 6 : 9, P99 = 12, Max = 18, QueuePeak = 1,
                UdpMedian = 3.2, UdpP95 = 5, UdpMax = 8,
            },
        }).ToArray();
        foreach (var t in rows.Where(r => r.Mode.StartsWith("Switch", StringComparison.Ordinal)))
        {
            t.Switches = 2;
            t.ReactMs = 4;
            t.ActiveMs = 2500;
            t.ActiveBytes = 16L << 20;
            t.Active = active;
            t.Onset = active with { P95 = 11 };
        }
        var running = new TransferView(true, false, true, true, "LAPTOP", "Second pass · A to B · Live",
            rows.Length - 1, rows.Length, rows[..^1])
        {
            AdapterA = new TransferAdapter { Kind = "Ethernet", Up = true, SpeedBps = 1_000_000_000 },
            AdapterB = new TransferAdapter { Kind = "Wi-Fi", Up = true, TxBps = 216_000_000, RxBps = 144_000_000 },
        };
        form.Display(running);
        var list = (ListView)form.Controls["transferRows"]!;
        Assert.IsFalse(form.Controls["fullTransfer"]!.Enabled);
        Assert.IsTrue(form.Controls["stopTransfer"]!.Enabled);
        Assert.IsFalse(form.Controls["copyTransfer"]!.Enabled);
        Assert.AreEqual(running.Done, ((ProgressBar)form.Controls["transferProgress"]!).Value);
        Assert.AreEqual(running.Done, list.Items.Count);
        StringAssert.Contains(form.Controls["transferStatus"]!.Text, "remote pointer is optional");
        Check(form, list);

        var pinned = list.Items[3].Tag;
        list.Items[3].Selected = true;
        var finished = running with { Succeeded = true, Running = false, CanStart = true, Rows = rows, Done = rows.Length, Status = "Complete" };
        form.Display(finished);
        Assert.AreSame(pinned, list.SelectedItems[0].Tag);
        list.Items[0].Selected = true;
        Assert.IsTrue(form.Controls["fullTransfer"]!.Enabled);
        Assert.IsTrue(form.Controls["quickTransfer"]!.Enabled);
        Assert.IsFalse(form.Controls["stopTransfer"]!.Enabled);
        Assert.IsTrue(form.Controls["copyTransfer"]!.Enabled);
        Assert.IsTrue(form.Controls["exportTransfer"]!.Enabled);
        Assert.AreEqual(rows.Length, list.Items.Count);
        Assert.AreEqual("Live", list.Items[0].SubItems[2].Text);
        Assert.AreEqual("Active · no input", list.Items[0].SubItems[8].Text);
        Assert.AreEqual("—", list.Items[0].SubItems[6].Text);
        Assert.AreEqual("ref", list.Items[list.Items.Count - 1].SubItems[8].Text);
        string details = form.Controls["transferDetails"]!.Text;
        StringAssert.Contains(details, TransferReport.Summary(finished));
        StringAssert.Contains(details, "TCP round trip");
        StringAssert.Contains(details, "UDP round trip");
        StringAssert.Contains(details, "No active interval");
        StringAssert.Contains(details, "PC A start  Ethernet");
        StringAssert.Contains(details, "PC B start  Wi-Fi");
        ListViewItem Select(string mode)
        {
            var row = list.Items.Cast<ListViewItem>().First(i => ((TransferTrial)i.Tag!).Mode == mode);
            row.Selected = true;
            return row;
        }
        Select("Stream");
        StringAssert.Contains(form.Controls["transferDetails"]!.Text, "one final receipt");
        Select("Precise");
        StringAssert.Contains(form.Controls["transferDetails"]!.Text, "High-resolution timer yes");
        StringAssert.Contains(form.Controls["transferDetails"]!.Text, "Pacing requested");
        var segment = Select("Switch Balanced");
        Assert.AreEqual("Active · ok", segment.SubItems[8].Text);
        Assert.AreEqual(9d.ToString("N1"), segment.SubItems[5].Text);
        Assert.AreEqual(7d.ToString("N1"), segment.SubItems[6].Text);
        details = form.Controls["transferDetails"]!.Text;
        StringAssert.Contains(details, "Scripted input starts 2");
        StringAssert.Contains(details, "Worst time to apply pacing");
        StringAssert.Contains(details, "During activity");
        StringAssert.Contains(details, "First second after each start");
        StringAssert.Contains(details, "Decreases 1");
        StringAssert.Contains(details, "Emergency 2");
        Check(form, list);
        if (dpi == 100 && text == 100) Preview(form, "transfer-test");
        form.Size = form.MinimumSize;
        form.Display(running);
        Check(form, list);
        if (dpi == 100 && text == 200) Preview(form, "transfer-test-large-text");
        form.Display(running with { Running = false, Status = "Stopped" });
        Assert.IsTrue(form.Controls["copyTransfer"]!.Enabled);
        Assert.IsTrue(form.Controls["exportTransfer"]!.Enabled);
        Check(form, list);
    });

    private static void Check(TransferTestForm form, ListView list)
    {
        form.PerformLayout();
        var placed = new List<Rectangle>();
        foreach (Control c in form.Controls)
        {
            Assert.IsTrue(c.Visible && form.ClientRectangle.Contains(c.Bounds), $"{c.Name} at {c.Bounds} outside {form.ClientRectangle}");
            Assert.IsFalse(placed.Any(r => r.IntersectsWith(c.Bounds)), $"{c.Name} at {c.Bounds} overlaps another control");
            placed.Add(c.Bounds);
            if (c is Button)
            {
                Assert.IsTrue(c.Height >= c.Font.Height + 4, c.Name);
                Assert.IsTrue(c.Width >= TextRenderer.MeasureText(c.Text.Replace("&", ""), c.Font).Width + 4, c.Name);
            }
            if (c is TextBox) Assert.IsTrue(c.ClientSize.Height >= c.Font.Height, $"{c.Name} at {c.Bounds}");
            if (c is Label label && !label.AutoEllipsis)
            {
                int needed = TextRenderer.MeasureText(c.Text, c.Font, new Size(c.Width, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl).Height;
                Assert.IsTrue(c.Height >= needed, $"{c.Name} needs {needed} at {c.Bounds}");
            }
        }
        Assert.IsTrue(list.Height >= list.Font.Height * 2, $"List too short in {form.ClientRectangle} at {list.Bounds}");
        Assert.IsTrue(list.Columns.Cast<ColumnHeader>().Sum(c => c.Width) <= list.ClientSize.Width,
            "No horizontal scrolling should be needed.");
        foreach (int i in new[] { 1, 2, 4, 5 }) Assert.IsTrue(list.Columns[i].Width > 0);
    }

    private static void Preview(TransferTestForm form, string name)
    {
        var folder = Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS");
        if (string.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        using var image = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
        image.Save(Path.Combine(folder, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
    }
}
