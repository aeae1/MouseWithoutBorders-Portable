// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using System.Windows.Forms;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class ClipboardCaptureRecoveryTests
{
    [TestMethod]
    public void WatchdogCatchesMissedUpdatesWithoutRepublishingStaleOrDuplicateData()
    {
        uint seen = 0;
        Assert.IsFalse(ClipboardCaptureRecovery.Observe(ref seen, 0, true));
        Assert.IsFalse(ClipboardCaptureRecovery.Observe(ref seen, 91, true), "Startup baseline.");
        Assert.IsFalse(ClipboardCaptureRecovery.Observe(ref seen, 91, false));
        Assert.IsTrue(ClipboardCaptureRecovery.Observe(ref seen, 92, false));
        Assert.IsFalse(ClipboardCaptureRecovery.Observe(ref seen, 92, true));
        Assert.IsFalse(ClipboardCaptureRecovery.Observe(ref seen, 0, false));
        Assert.AreEqual(92u, seen);
        Assert.IsTrue(ClipboardCaptureRecovery.Observe(ref seen, 94, true), "Missed notification.");
        Assert.IsFalse(ClipboardCaptureRecovery.Observe(ref seen, 94, false), "Late notification.");
        Assert.IsTrue(ClipboardCaptureRecovery.Observe(ref seen, uint.MaxValue, false));
        Assert.IsTrue(ClipboardCaptureRecovery.Observe(ref seen, 1, true), "Sequence wrapped.");
    }

    [TestMethod]
    public async Task EmptyFirstReadCanRecoverButOnlyForSameSelection()
    {
        var delays = new List<int>();
        Task Wait(int ms) { delays.Add(ms); return Task.CompletedTask; }
        int calls = 0;
        int result = await ClipboardCaptureRecovery.RetryAsync(() => true,
            i => { calls++; return i == 0 ? ClipboardIssue.CaptureText : 0; }, Wait);
        Assert.AreEqual(0, result);
        Assert.AreEqual(2, calls);
        CollectionAssert.AreEqual(new[] { 10 }, delays);

        bool current = true;
        calls = 0;
        result = await ClipboardCaptureRecovery.RetryAsync(() => current,
            _ => { calls++; return ClipboardIssue.CaptureProbe; },
            _ => { current = false; return Task.CompletedTask; });
        Assert.AreEqual(ClipboardIssue.Changed, result);
        Assert.AreEqual(1, calls);

        current = true;
        result = await ClipboardCaptureRecovery.RetryAsync(() => current,
            _ => { current = false; return 0; }, Wait);
        Assert.AreEqual(ClipboardIssue.Changed, result);
        Assert.AreEqual(1, delays.Count);
    }

    [TestMethod]
    public async Task AttemptsAreBoundedAndTerminalConditionsNeverReplay()
    {
        foreach (int status in new[] { ClipboardIssue.CaptureProbe, ClipboardIssue.CaptureText,
            ClipboardIssue.CaptureImage, ClipboardIssue.BitmapBusy, ClipboardIssue.BitmapMissing,
            ClipboardIssue.BitmapConvert, ClipboardIssue.BitmapPixels, ClipboardIssue.CaptureLimit, ClipboardIssue.CapturePack, 0 })
        {
            var delays = new List<int>();
            int calls = 0;
            int result = await ClipboardCaptureRecovery.RetryAsync(() => true,
                _ => { calls++; return status; },
                ms => { delays.Add(ms); return Task.CompletedTask; });
            Assert.AreEqual(status, result);
            bool retry = status is not (ClipboardIssue.CaptureLimit or ClipboardIssue.CapturePack or 0);
            Assert.AreEqual(retry ? 5 : 1, calls);
            CollectionAssert.AreEqual(retry ? new[] { 10, 25, 50, 90 } : Array.Empty<int>(), delays);
            if (status != 0)
            {
                Assert.IsTrue(ClipboardIssue.Recoverable(status));
                Assert.IsFalse(string.IsNullOrEmpty(ClipboardIssue.Label(status)));
            }
        }
    }

    [TestMethod]
    public async Task InsufficientMemoryStopsCaptureWithoutRetrying()
    {
        int result = await ClipboardCaptureRecovery.RetryAsync(() => true, _ => ClipboardIssue.Memory,
            _ => throw new InvalidOperationException("Retried under memory pressure."));
        Assert.AreEqual(ClipboardIssue.Memory, result);
        Assert.IsFalse(ClipboardIssue.Recoverable(result));
    }

    [TestMethod]
    public Task DelayedRichFormatsCannotBecomeAPlainTextFallback() => ClipboardTestDesktop.Run(() =>
    {
        var snapshot = new DataObject();
        var capture = new ClipboardCapture("Queued", ProbeHistory.Clock);
        string Read() => FormHelper.GetClipboardText(snapshot, ref capture, requireRtf: true, requireHtml: true);
        snapshot.SetData(DataFormats.UnicodeText, false, "example");
        Assert.AreEqual("", Read());
        snapshot.SetData(DataFormats.Html, false, "<b>example</b>");
        Assert.AreEqual("", Read());
        snapshot.SetData(DataFormats.Rtf, false, "");
        Assert.AreEqual("", Read());
        snapshot.SetData(DataFormats.Rtf, false, @"{\rtf1 example}");
        var (plain, rtf, html) = ClipboardTextPolicy.Decode(Read());
        Assert.AreEqual("example", plain);
        Assert.AreEqual(@"{\rtf1 example}", rtf);
        Assert.AreEqual("<b>example</b>", html);
    });
}
