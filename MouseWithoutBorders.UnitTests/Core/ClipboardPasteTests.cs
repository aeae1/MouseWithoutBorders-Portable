// Licensed under the MIT license.
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class ClipboardPasteTests
{
    private const ID Source = (ID)42;
    private const ID Local = (ID)7;

    [TestMethod]
    public void HandoffOnlyArmsTheMatchingCopyAndDoesNotReserveOrPrompt()
    {
        var offers = new ClipboardOffers();
        var copy = new ClipboardOffers.Copy(Source, 1, 3, 500);
        offers.Replace(copy);
        Assert.IsNull(offers.Candidate(ID.NONE, keyboard: true));
        Assert.AreSame(copy, offers.Candidate(ID.NONE, keyboard: false), "Manual tray fallback available");
        Assert.IsFalse(offers.Arm((ID)43));
        Assert.IsTrue(offers.Arm(Source));
        Assert.IsFalse(offers.Current(copy, 510), "Handoff must not reserve a prompt");
        Assert.AreSame(copy, offers.Candidate(Source, keyboard: true));
        Assert.AreSame(copy, offers.Candidate(ID.NONE, keyboard: true));
        Assert.IsNull(offers.Candidate((ID)43, keyboard: true));
        offers.Disarm();
        Assert.IsFalse(offers.Request(Source, out _, copy, keyboard: true));
        Assert.IsTrue(offers.Request(ID.NONE, out var tray, copy));
        Assert.AreSame(copy, tray);
        Assert.IsNull(offers.Finish(copy));
        Assert.IsNull(offers.Candidate(ID.NONE, keyboard: false));
    }

    [TestMethod]
    public void ReplacementUnderAConsentDialogCannotPromptWithoutAnotherPaste()
    {
        var offers = new ClipboardOffers();
        var old = new ClipboardOffers.Copy(Source, 33, 2, 500, 77, new object());
        offers.Replace(old);
        offers.Arm(Source);
        Assert.IsTrue(offers.Request(Source, out var first, old, keyboard: true));
        Assert.AreSame(old, first);
        Assert.IsTrue(offers.Request(Source, out var duplicate, old, keyboard: true));
        Assert.IsNull(duplicate);
        var newer = old with { Offer = 34 };
        offers.Replace(newer);
        Assert.IsFalse(offers.Current(old, 600));
        Assert.IsNull(offers.Finish(old));
        Assert.IsNull(offers.Candidate(Source, keyboard: true));
        offers.Arm(Source);
        Assert.IsFalse(offers.Request(Source, out _, old, keyboard: true), "A replacement between checking and reserving cannot steal a paste");
        Assert.IsTrue(offers.Request(Source, out var second, newer, keyboard: true));
        Assert.AreSame(newer, second);
        offers.Replace(null);
        Assert.IsFalse(offers.Current(newer, 700));
    }

    [TestMethod]
    public void ExpiryLocalClipboardWritesAndDisconnectsInvalidatePaste()
    {
        var session = new object();
        var copy = new ClipboardOffers.Copy(Source, 10, 4, 1000, 82, session);
        Assert.IsTrue(copy.Live(31000, 82, session));
        Assert.IsFalse(copy.Live(31001, 82, session));
        Assert.IsFalse(copy.Live(999, 82, session));
        Assert.IsFalse(copy.Live(1050, 83, session));
        Assert.IsFalse(copy.Live(1050, 82, new object()));
    }

    [TestMethod]
    public void RecognizeOnlyUnmodifiedPhysicalPasteInFileViews()
    {
        var v = new KEYBDDATA { wVk = 'V' };
        var insert = new KEYBDDATA { wVk = (int)VK.INSERT, dwFlags = (int)WM.LLKHF.EXTENDED };
        Assert.IsTrue(FilePaste.Chord(v, true, false, false, false));
        Assert.IsTrue(FilePaste.Chord(insert, false, true, false, false));
        Assert.IsFalse(FilePaste.Chord(v, true, true, false, false));
        Assert.IsFalse(FilePaste.Chord(v, true, false, true, false));
        Assert.IsFalse(FilePaste.Chord(v, true, false, false, true));
        Assert.IsFalse(FilePaste.Chord(v, false, false, false, false));
        Assert.IsFalse(FilePaste.Chord(insert, true, false, false, false));
        foreach (var flag in new[] { WM.LLKHF.UP, WM.LLKHF.INJECTED, WM.LLKHF.ALTDOWN })
        {
            v.dwFlags = (int)flag;
            Assert.IsFalse(FilePaste.Chord(v, true, false, false, false));
        }
        Assert.IsTrue(FilePaste.FileView("CabinetWClass", "DirectUIHWND"));
        Assert.IsTrue(FilePaste.FileView("WorkerW", "SysListView32"));
        Assert.IsTrue(FilePaste.FileView("Progman", "SHELLDLL_DefView"));
        Assert.IsFalse(FilePaste.FileView("CabinetWClass", "Edit"));
        Assert.IsFalse(FilePaste.FileView("CabinetWClass", "Windows.UI.Input.InputSite.WindowClass"));
        Assert.IsFalse(FilePaste.FileView("Chrome_WidgetWin_1", "DirectUIHWND"));
        Assert.IsFalse(FilePaste.FileView("Progman", "Edit"));
    }

    private static DATA Key(int key, bool up = false, ID destination = Local) => new()
    {
        Type = PackageType.Keyboard, Src = Source, Des = destination,
        Kd = new KEYBDDATA { wVk = key, dwFlags = up ? (int)WM.LLKHF.UP : 0 }
    };

    [TestMethod]
    public void OnlyTheFirstPhysicalPressCanStartAPasteAndOnlyItsReleaseEndsIt()
    {
        var latch = new FilePaste.TriggerLatch();
        foreach (int key in new[] { (int)'V', (int)VK.INSERT })
        {
            Assert.IsFalse(latch.Consume(key, 0, out bool first));
            Assert.IsTrue(first);
            for (int i = 0; i < 10; ++i)
            {
                Assert.IsFalse(latch.Consume(key, 0, out first));
                Assert.IsFalse(first, "A repeat must not take a key the application already received");
            }
            Assert.IsFalse(latch.Consume(key, (int)WM.LLKHF.UP, out _));
            Assert.IsFalse(latch.Consume(key, 0, out first));
            Assert.IsTrue(first);
            latch.Capture(key);
            Assert.IsFalse(latch.Consume((int)VK.LCONTROL, (int)WM.LLKHF.UP, out _));
            Assert.IsFalse(latch.Consume(key, (int)(WM.LLKHF.INJECTED | WM.LLKHF.UP), out _));
            Assert.IsTrue(latch.Consume(key, 0, out first));
            Assert.IsFalse(first);
            Assert.IsTrue(latch.Consume(key, (int)WM.LLKHF.UP, out _));
            Assert.IsFalse(latch.Consume(key, (int)WM.LLKHF.UP, out _));
        }
    }

    [TestMethod]
    public void DisablingEitherPreferenceImmediatelyStopsPasteCapture()
    {
        var settings = Setting.Values;
        if (settings.ShareClipboardIsGpoConfigured || settings.TransferFileIsGpoConfigured)
            Assert.Inconclusive("Clipboard sharing or transfers are disabled by policy.");
        bool share = settings.ShareClipboard, files = settings.TransferFile;
        try
        {
            settings.ShareClipboard = settings.TransferFile = true;
            Assert.IsTrue(settings.FilePasteEnabled);
            settings.TransferFile = false;
            Assert.IsFalse(settings.FilePasteEnabled);
            settings.TransferFile = true;
            settings.ShareClipboard = false;
            Assert.IsFalse(settings.FilePasteEnabled);
        }
        finally { settings.ShareClipboard = share; settings.TransferFile = files; }
    }

    [TestMethod]
    public void RemotePasteConsumesOnlyTheTriggerAndReleasesItsModifiers()
    {
        var held = new HeldInput();
        int attempts = 0;
        bool Handle(ID from) { Assert.AreEqual(Source, from); ++attempts; return true; }
        held.Track(Key((int)VK.LCONTROL));
        Assert.IsFalse(held.ConsumePaste(Key('V', destination: ID.ALL), Source, Handle));
        Assert.IsFalse(held.ConsumePaste(Key('V', true, ID.ALL), Source, Handle));
        Assert.IsFalse(held.ConsumePaste(Key('V'), (ID)19, Handle));
        Assert.IsFalse(held.ConsumePaste(Key('C'), Source, Handle));
        Assert.IsFalse(held.ConsumePaste(Key('V'), Source, _ => false), "No pending selection");
        Assert.IsFalse(held.ConsumePaste(Key('V'), Source, Handle), "The application owns this press");
        Assert.IsFalse(held.ConsumePaste(Key('V', true), Source, Handle));
        Assert.IsTrue(held.ConsumePaste(Key('V'), Source, Handle));
        Assert.IsFalse(held.ConsumePaste(Key('V', true), (ID)19, Handle));
        Assert.IsTrue(held.ConsumePaste(Key('V'), Source, Handle));
        Assert.IsFalse(held.ConsumePaste(Key((int)VK.LCONTROL, true), Source, Handle));
        held.Track(Key((int)VK.LCONTROL, true));
        Assert.IsTrue(held.ConsumePaste(Key('V', true), Source, Handle));
        Assert.IsFalse(held.ConsumePaste(Key('V'), Source, Handle));
        Assert.AreEqual(1, attempts);
        held.Track(Key((int)VK.RSHIFT));
        Assert.IsTrue(held.ConsumePaste(Key((int)VK.INSERT), Source, Handle));
        List<int> releases = new();
        held.Release(k => releases.Add(k.wVk), _ => Assert.Fail());
        CollectionAssert.AreEqual(new[] { (int)VK.RSHIFT }, releases);
        Assert.IsFalse(held.ConsumePaste(Key((int)VK.INSERT), Source, Handle));
    }

    [TestMethod]
    public async Task RevokedConsentAutomaticallyClosesWithoutReceiving()
    {
        var result = new TaskCompletionSource<DialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                bool current = true;
                using var dialog = new ReceiveFilesDialog("OFFICE", 3, @"C:\Incoming", () => current, true);
                dialog.Shown += (_, _) => current = false;
                result.SetResult(dialog.ShowDialog());
            }
            catch (Exception e) { result.SetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.AreEqual(DialogResult.Cancel, await result.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
