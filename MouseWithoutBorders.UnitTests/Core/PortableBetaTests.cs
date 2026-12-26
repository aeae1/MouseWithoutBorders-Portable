// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using WindowsClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class PortableBetaTests
{
    public sealed class ClipboardTarget
    {
        internal readonly TaskCompletionSource<string> Received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<uint> Invalidated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void PublishCopy(ByteArrayOrString data, uint sequence) => Received.TrySetResult(sequence + "/" + data.GetString());
        public void InvalidateCopy(uint sequence) => Invalidated.TrySetResult(sequence);
    }

    [TestMethod]
    public async Task PortableClipboardProxyCanCommunicateWithoutWpf()
    {
        var threading = System.Reflection.Assembly.Load("Microsoft.VisualStudio.Threading");
        Assert.IsFalse(threading.GetReferencedAssemblies().Any(a => a.Name == "WindowsBase" || a.Name == "PresentationFramework"));
        string name = "PortableBeta-" + Guid.NewGuid().ToString("N");
        using var receiver = IpcChannel<object>.CreateServer(name);
        using var sender = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        var accept = receiver.WaitForConnectionAsync();
        await sender.ConnectAsync(3000);
        await accept.WaitAsync(TimeSpan.FromSeconds(5));
        IpcChannel<object>.VerifyServerOwner(sender);
        LocalSelection.VerifyServer(sender);
        LocalSelection.VerifyClient(receiver, true);
        var target = new ClipboardTarget();
        using var service = StreamJsonRpc.JsonRpc.Attach(receiver, target);
        var proxy = StreamJsonRpc.JsonRpc.Attach<IClipboardHelper>(sender);
        try
        {
            proxy.InvalidateCopy(72);
            Assert.AreEqual(72u, await target.Invalidated.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.IsFalse(target.Received.Task.IsCompleted);
            proxy.PublishCopy("Äλ — sample", 73);
            Assert.AreEqual("73/Äλ — sample", await target.Received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { (proxy as IDisposable)?.Dispose(); }
    }

    [STATestMethod]
    [DoNotParallelize]
    public void HostedWindowsKeepsShellSelectionsLocalEvenWithTextAndImagePreviews()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            System.Diagnostics.Process.GetCurrentProcess().SessionId != Class.NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        var temp = Directory.CreateTempSubdirectory("MWB local ");
        try
        {
            var path = Path.Combine(temp.FullName, "café 東京.png");
            using var bitmap = new System.Drawing.Bitmap(2, 2);
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            WindowsClipboard.SetFileDropList(new() { path });
            Assert.AreEqual(ClipboardMMHelper.SharedContent.LocalOnly, ClipboardMMHelper.ShareableContent());
            Assert.AreEqual(path, WindowsClipboard.GetFileDropList()[0]);

            var selection = new System.Windows.Forms.DataObject();
            selection.SetFileDropList(new() { path, temp.FullName });
            selection.SetText("preview");
            selection.SetImage(bitmap);
            WindowsClipboard.SetDataObject(selection, true);
            Assert.IsTrue(WindowsClipboard.ContainsText() && WindowsClipboard.ContainsImage());
            Assert.AreEqual(ClipboardMMHelper.SharedContent.LocalOnly, ClipboardMMHelper.ShareableContent());
            CollectionAssert.AreEqual(new[] { path, temp.FullName }, WindowsClipboard.GetFileDropList());

            WindowsClipboard.SetText("shared text");
            Assert.AreEqual(ClipboardMMHelper.SharedContent.Text, ClipboardMMHelper.ShareableContent());
            WindowsClipboard.SetImage(bitmap);
            Assert.AreEqual(ClipboardMMHelper.SharedContent.Image, ClipboardMMHelper.ShareableContent());
        }
        finally
        {
            WindowsClipboard.Clear();
            temp.Delete(true);
        }
    }

    [TestMethod]
    public void ReturnShortcutStaysLocalAndSwallowsRepeatAndUp()
    {
        var chord = new ReturnShortcut();
        int fired = 0;
        void Return() => fired++;
        Assert.IsFalse(chord.Consume(false, true, false, true, Return), "Disabled chord must pass through remotely");
        Assert.IsFalse(chord.Consume(true, false, false, true, Return));
        Assert.IsFalse(chord.Consume(false, true, true, false, Return));
        Assert.IsFalse(chord.Consume(false, false, true, true, Return));
        Assert.IsTrue(chord.Consume(false, true, true, true, Return));
        Assert.IsTrue(chord.Consume(false, true, true, false, Return));
        Assert.IsTrue(chord.Consume(true, false, false, false, Return));
        Assert.IsFalse(chord.Consume(true, false, true, false, Return));
        Assert.AreEqual(1, fired);
        Assert.IsFalse(EmergencyReturn.IsRemote((ID)1, ID.NONE, (ID)1));
        Assert.IsTrue(EmergencyReturn.IsRemote(ID.ALL, (ID)1, (ID)1));
        Assert.IsTrue(EmergencyReturn.IsRemote((ID)1, (ID)2, (ID)1));
    }

    [TestMethod]
    public void EmergencyFlushOvertakesEvenAFullWrappedQueue()
    {
        var q = new InputQueue(4);
        q.Push(new DATA { Type = PackageType.Keyboard });
        q.Push(new DATA { Type = PackageType.Mouse });
        Assert.IsTrue(q.Take(0, out _));
        q.Push(new DATA { Type = PackageType.Heartbeat });
        q.Push(new DATA { Type = PackageType.Keyboard });
        q.Push(new DATA { Type = PackageType.ClipboardAsk });
        Assert.IsFalse(q.Push(new DATA { Type = PackageType.Hi }));
        var cancel = new DATA { Type = PackageType.ClipboardDragDropEnd, Machine2 = (ID)18 };
        q.CancelInput(cancel);
        cancel.Machine2 = ID.NONE;
        Assert.IsTrue(q.Take(0, out var reset));
        Assert.IsTrue(reset.Reset);
        Assert.AreEqual((ID)18, reset.Packet.Machine2);
        Assert.IsTrue(q.Take(0, out var a));
        Assert.AreEqual(PackageType.Heartbeat, a.Packet.Type);
        Assert.IsTrue(q.Take(0, out var b));
        Assert.AreEqual(PackageType.ClipboardAsk, b.Packet.Type);
        Assert.IsFalse(q.Take(0, out _));
    }

    [TestMethod]
    public void RoundTripsUseNearestRankAcrossSixtySeconds()
    {
        var p = new ProbeHistory(3200);
        for (int i = 1; i <= 100; i++)
        {
            int token = p.Begin(i * 400);
            Assert.IsTrue(p.Reply(token, i * 400 + i - 0.25, out _));
            Assert.IsFalse(p.Reply(token, i * 400 + i, out _));
        }
        var result = p.Read(40500);
        Assert.AreEqual(49.75, result.Percentile(50)!.Value);
        Assert.AreEqual(94.75, result.Percentile(95)!.Value);
        Assert.AreEqual(98.75, result.Percentile(99)!.Value);
        Assert.IsNull(p.Read(101000).Percentile(95));
    }

    [TestMethod]
    public void PendingProbesAndDisabledUdpCannotInflateLoss()
    {
        var probes = new ProbeHistory(750);
        Assert.IsNull(probes.Read(0).Loss);
        int a = probes.Begin(0), b = probes.Begin(300);
        Assert.IsTrue(probes.Reply(b, 301, out _));
        Assert.AreEqual(0d, probes.Read(500).Loss!.Value);
        Assert.AreEqual(50d, probes.Read(800).Loss!.Value);
        Assert.IsFalse(probes.Reply(a, 820, out _));
        probes.Reset();
        int c = probes.Begin(900);
        Assert.IsFalse(probes.Reply(b, 905, out _));
        Assert.IsTrue(probes.Reply(c, 908, out _));
        Assert.AreEqual(1, probes.Read(1000).Total);
        for (int i = 0; i < 400; i++) probes.Begin(1100 + 300 * i);
        Assert.IsFalse(probes.Reply(c, 120000, out _));
        Assert.IsTrue(probes.Read(120000).Total <= 201);
    }

    [TestMethod]
    public void StableReleaseUpgradesBothPreviousStableAndBetaWithoutOfferingPreviews()
    {
        const string json = """
            [{"tag_name":"mwb-v1.3.0","draft":true,"prerelease":false},
             {"tag_name":"mwb-v1.2.1-beta.1","draft":false,"prerelease":true},
             {"tag_name":"mwb-v1.2.0","draft":false,"prerelease":false},
             {"tag_name":"mwb-v1.2.0-beta.5","draft":false,"prerelease":true},
             {"tag_name":"mwb-v1.1.1","draft":false,"prerelease":false}]
            """;
        Assert.AreEqual("mwb-v1.2.0", ManualUpdates.SelectNewer(json, "1.1.1"));
        Assert.IsNull(ManualUpdates.SelectNewer(json, "1.2.0"));
        const string promoted = """
            [{"tag_name":"mwb-v1.2.0","draft":false,"prerelease":false},
             {"tag_name":"mwb-v1.2.0-beta.5","draft":false,"prerelease":true}]
            """;
        Assert.AreEqual("mwb-v1.2.0", ManualUpdates.SelectNewer(promoted, "1.2.0-beta.5"));
    }

    [TestMethod]
    public void BetaUpgradeOrderExcludesTheSeparateLiteChannel()
    {
        const string json = """
            [{"tag_name":"mwb-v1.2.0-lite-beta.7","draft":false,"prerelease":true},
             {"tag_name":"mwb-v1.2.0-beta.12","draft":false,"prerelease":true},
             {"tag_name":"mwb-v1.2.0-rc.1","draft":false,"prerelease":true}]
            """;
        Assert.AreEqual("mwb-v1.2.0-rc.1", ManualUpdates.SelectNewer(json, "1.2.0-beta.1"));
        Assert.IsNull(ManualUpdates.SelectNewer(json, "1.1.1"));
        Assert.IsNull(ManualUpdates.SelectNewer(json, "1.2.0-rc.2"));
    }
}
