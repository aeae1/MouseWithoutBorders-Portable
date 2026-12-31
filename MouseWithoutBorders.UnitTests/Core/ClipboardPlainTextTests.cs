// Licensed under the MIT license.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using SharedClipboard = MouseWithoutBorders.Core.Clipboard;
using WindowsClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class ClipboardPlainTextTests
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")]
    private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();

    private static Task OnHostedDesktop(Action<IntPtr> test) => ClipboardTestDesktop.Run(() =>
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        using var owner = new System.Windows.Forms.Form();
        WindowsClipboard.SetText("Initial generated clipboard text");
        try { test(owner.Handle); }
        finally { WindowsClipboard.Clear(); }
    });

    [TestMethod]
    public Task EnduranceDirectionChangesPreserveSequenceAndUnicode() => OnHostedDesktop(first =>
    {
        using var second = new System.Windows.Forms.Form();
        var plan = ClipboardPlan.Create(ClipboardPlan.Endurance());
        bool sharing = Setting.Values.ShareClipboard;
        try
        {
            Setting.Values.ShareClipboard = true;
            // Includes the 22 -> 23 and 37 -> 38 changes of sender. Each
            // owner is a real window, without a listener or a network peer.
            for (int i = 0; i < 100; i++)
            {
                var step = plan.At(i);
                var sample = new ClipboardSample(ClipboardPlan.SampleId(71, step.Group),
                    step.Characters, step.Pattern, step.Unicode);
                string text = sample.Generate();
                IntPtr owner = plan.Reverse(i) ? second.Handle : first;
                var stamp = SharedClipboard.ReserveCopy();
                Assert.IsTrue(stamp.Claim());
                SharedClipboard.CopyStamp empty = default;
                Assert.IsTrue(SpinWait.SpinUntil(() => SharedClipboard.TryEmpty(stamp, out empty), 1000));
                Assert.IsTrue(empty.Current);
                Assert.IsFalse(WindowsClipboard.ContainsText());
                uint sequence = Write(owner, text, empty.Sequence);
                Assert.AreNotEqual(empty.Sequence, sequence);
                Assert.AreEqual(owner, GetClipboardOwner());
                Assert.AreEqual(text, ClipboardTestDesktop.ReadNonemptyText(sequence), $"Step {i + 1}");
                Application.DoEvents();
                Assert.AreEqual(sequence, SharedClipboard.GetClipboardSequenceNumber(), $"Step {i + 1}");
            }
            // A surrogate pair straddles the native writer's copy chunks.
            string unicode = new string('a', 8191) + "🚲 café e\u0301 日本語\r\nمرحبا";
            uint final = Write(first, unicode, SharedClipboard.GetClipboardSequenceNumber());
            Assert.AreEqual(unicode, ClipboardTestDesktop.ReadNonemptyText(final));
            Assert.AreEqual(final, SharedClipboard.GetClipboardSequenceNumber());
        }
        finally { Setting.Values.ShareClipboard = sharing; }
    });

    // A busy clipboard may be retried only with the original expectation.
    private static uint Write(IntPtr owner, string text, uint expected)
    {
        for (int retry = 0; ; retry++)
        {
            try
            {
                Assert.IsTrue(SharedClipboard.TryWritePlain(owner, text, expected, out uint written));
                Assert.AreNotEqual(0u, written);
                return written;
            }
            catch (ExternalException) when (retry < 8 && SharedClipboard.GetClipboardSequenceNumber() == expected)
            {
                System.Threading.Thread.Sleep(12);
            }
        }
    }

    [TestMethod]
    public Task ContentionDoesNotOverwriteAReplacementOnRetry() => OnHostedDesktop(owner =>
    {
        uint expected = SharedClipboard.GetClipboardSequenceNumber();
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Task blocker = Task.Run(() =>
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => OpenClipboard(IntPtr.Zero), 1000));
            try
            {
                held.Set();
                Assert.IsTrue(release.Wait(5000));
            }
            finally { Assert.IsTrue(CloseClipboard()); }
        });
        try
        {
            Assert.IsTrue(held.Wait(3000));
            Assert.ThrowsException<ExternalException>(() =>
                SharedClipboard.TryWritePlain(owner, "should be busy", expected, out _));
        }
        finally
        {
            release.Set();
            blocker.GetAwaiter().GetResult();
        }
        Assert.AreEqual(expected, SharedClipboard.GetClipboardSequenceNumber());
        WindowsClipboard.SetText("Newer local selection");
        uint local = SharedClipboard.GetClipboardSequenceNumber();
        Assert.AreNotEqual(expected, local);
        Assert.IsFalse(SharedClipboard.TryWritePlain(owner, "obsolete", expected, out uint written));
        Assert.AreEqual(0u, written);
        Assert.IsFalse(SharedClipboard.TryWritePlain(owner, "zero", 0, out written));
        Assert.AreEqual(0u, written);
        Assert.ThrowsException<ArgumentException>(() => SharedClipboard.TryWritePlain(IntPtr.Zero, "bad window", local, out _));
        Assert.ThrowsException<ArgumentException>(() => SharedClipboard.TryWritePlain(owner, "bad\0text", local, out _));
        Assert.AreEqual("Newer local selection", WindowsClipboard.GetText());
        Assert.AreEqual(local, SharedClipboard.GetClipboardSequenceNumber());
    });

    [TestMethod]
    public Task RejectedWritesReleaseUntransferredGlobalMemory() => OnHostedDesktop(owner =>
    {
        uint stale = SharedClipboard.GetClipboardSequenceNumber();
        WindowsClipboard.SetText("Keep this selection");
        uint current = SharedClipboard.GetClipboardSequenceNumber();
        Assert.AreNotEqual(current, stale);
        string text = new('x', 1_048_576);
        using var process = Process.GetCurrentProcess();
        void RejectStaleWrite()
        {
            // Windows may hold the clipboard briefly. Still require all
            // 96 rejections against the same unchanged selection.
            for (int retry = 0; ; retry++)
            {
                try
                {
                    Assert.IsFalse(SharedClipboard.TryWritePlain(owner, text, stale, out _));
                    return;
                }
                catch (ExternalException e) when (e.Message == "Clipboard is busy." &&
                    retry < 8 && SharedClipboard.GetClipboardSequenceNumber() == current)
                {
                    System.Threading.Thread.Sleep(12);
                }
            }
        }
        RejectStaleWrite();
        long start = process.PrivateMemorySize64;
        // A leaked HGLOBAL per rejection would retain over 192 MiB.
        for (int i = 0; i < 96; ++i) RejectStaleWrite();
        process.Refresh();
        Assert.IsTrue(process.PrivateMemorySize64 - start < 96L * 1024 * 1024);
        Assert.AreEqual("Keep this selection", WindowsClipboard.GetText());
        Assert.AreEqual(current, SharedClipboard.GetClipboardSequenceNumber());
    });
}
