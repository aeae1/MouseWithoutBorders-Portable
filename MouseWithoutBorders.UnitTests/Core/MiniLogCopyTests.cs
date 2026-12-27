// Licensed under the MIT license.
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using SharedClipboard = MouseWithoutBorders.Core.Clipboard;
using WindowsClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class MiniLogCopyTests
{
    [STATestMethod]
    public void CopyAllWritesTheFullReportLocallyAndSharesOnlyOnRequest()
    {
        // This exercises the real Windows clipboard. Never overwrite a developer's clipboard.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            System.Diagnostics.Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        bool share = Setting.Values.ShareClipboard;
        var previous = SharedClipboard.Published;
        var switched = SharedClipboard.HasSwitchedMachineSinceLastCopy;
        var drag = SharedClipboard.LastDragDropFile;
        var copied = SharedClipboard.clipboardCopiedTime;
        var icons = Common.ToggleIcons;
        try
        {
            Setting.Values.ShareClipboard = false;
            SharedClipboard.Published = null;
            WindowsClipboard.SetText("unchanged");
            string report = string.Join("\r\n", Enumerable.Range(1, 1600).Select(i => $"PC {i} — café 東京 | 3.9 ms"));
            using var log = new MiniLogForm(report);
            log.Show();
            Application.DoEvents();
            var copy = log.Controls.OfType<Button>().Single(b => b.Name == "copyAll");
            var test = log.Controls.OfType<Button>().Single(b => b.Name == "testClipboard");
            Assert.IsTrue(test.Visible && test.Right < copy.Left);
            Assert.AreEqual("unchanged", WindowsClipboard.GetText());
            Assert.IsNull(SharedClipboard.Published);

            log.Controls.OfType<TextBox>().Single().Select(0, 5);
            copy.PerformClick();
            Assert.AreEqual(report, WindowsClipboard.GetText());
            Assert.IsNull(SharedClipboard.Published, "Sharing is disabled.");

            Setting.Values.ShareClipboard = true;
            WindowsClipboard.SetText("another copy");
            copy.PerformClick();
            Assert.AreEqual(report, WindowsClipboard.GetText());
            uint sequence = SharedClipboard.GetClipboardSequenceNumber();
            Assert.IsTrue(SharedClipboard.IsOurWrite(sequence));
            Assert.IsTrue(SpinWait.SpinUntil(() => SharedClipboard.Published != null, 5000));
            var offer = SharedClipboard.Published!;
            Assert.IsFalse(offer.Image);
            string wireText = "TXT" + report + SharedClipboard.TEXT_TYPE_SEP;
            Assert.AreEqual(wireText, ClipboardTextDecoder.Decode(offer.Bytes));

            // Simulate duplicate clipboard notifications after a switch, when
            // text matching alone would no longer suppress a duplicate.
            SharedClipboard.HasSwitchedMachineSinceLastCopy = true;
            var helper = new ClipboardHelper();
            helper.PublishCopy(wireText, sequence);
            helper.InvalidateCopy(sequence);
            Assert.AreSame(offer, SharedClipboard.Published);

            // Feed the real Windows selection through the same callback as
            // the helper, including a delayed notification and two replies.
            ClipboardTrial.Open = true;
            var sample = new ClipboardSample(42, 100000, 0);
            string text = sample.Generate();
            SharedClipboard.CopyTestText(text, sample);
            Assert.AreEqual(text, WindowsClipboard.GetText());
            helper.PublishCopy(wireText, sequence);
            Assert.AreSame(offer, SharedClipboard.Published);
            uint fresh = SharedClipboard.GetClipboardSequenceNumber();
            helper.PublishCopy("TXT" + WindowsClipboard.GetText() + SharedClipboard.TEXT_TYPE_SEP, fresh);
            var trial = ClipboardTrial.Snapshot().Single();
            Assert.AreEqual("Inline", trial.Route);
            Assert.IsTrue(trial.PackedBytes > 3072);
            Assert.AreEqual(SharedClipboard.Published!.Bytes.Length, trial.PackedBytes);
            ClipboardTrial.Confirm(41, 100000, "Wrong");
            ClipboardTrial.Confirm(42, 99999, "Short");
            Assert.IsTrue(ClipboardTrial.Snapshot().Single().Milliseconds < 0);
            ClipboardTrial.Confirm(42, 100000, "First");
            ClipboardTrial.Confirm(42, 100000, "Late");
            var received = ClipboardTrial.Snapshot().Single();
            Assert.AreEqual("Received by First", received.Status);
            Assert.IsTrue(received.Milliseconds >= 0);
        }
        finally
        {
            ClipboardTrial.Open = false;
            Setting.Values.ShareClipboard = share;
            SharedClipboard.Published = previous;
            SharedClipboard.HasSwitchedMachineSinceLastCopy = switched;
            SharedClipboard.LastDragDropFile = drag;
            SharedClipboard.clipboardCopiedTime = copied;
            Common.SetToggleIcon(icons);
            WindowsClipboard.Clear();
        }
    }
}
