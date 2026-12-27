// Licensed under the MIT license.
using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Pipes;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using SharedClipboard = MouseWithoutBorders.Core.Clipboard;
using WindowsClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class ClipboardCaptureTests
{
    [TestMethod]
    public void TimingFieldsRoundTripAndMalformedDiagnosticsAreIgnored()
    {
        var timings = new ClipboardCapture("Snapshot", 1000.25, 1, 2, 3, 4, 5, -1, 7, 8, 9, -1, 11, 12);
        double[] wire = timings.ToArray();
        Assert.IsTrue(ClipboardCapture.TryRead("Snapshot", wire, out var parsed));
        Assert.AreEqual(timings, parsed);
        Assert.IsFalse(ClipboardCapture.TryRead("Other", wire, out _));
        Assert.IsFalse(ClipboardCapture.TryRead("Snapshot", wire[..^1], out _));
        Assert.IsFalse(ClipboardCapture.TryRead("Snapshot", null!, out _));
        foreach (double bad in new[] { -2, -0.5, double.NaN, double.PositiveInfinity })
        {
            wire[5] = bad;
            Assert.IsFalse(ClipboardCapture.TryRead("Snapshot", wire, out _));
        }
    }

    [TestMethod]
    public Task SingleDataObjectKeepsRichTextAndChecksFileDropFirst() => ClipboardTestDesktop.Run(() =>
    {
        // In-memory only. No system clipboard read or write.
        var snapshot = new DataObject();
        string[] formats = [DataFormats.UnicodeText, DataFormats.Rtf, DataFormats.Html];
        string[] values = ["café 東京", @"{\rtf1 example}", "<b>example</b>"];
        for (int i = 0; i < formats.Length; i++) snapshot.SetData(formats[i], false, values[i]);
        var details = new ClipboardCapture("Snapshot", ProbeHistory.Clock);
        Assert.AreEqual(ClipboardMMHelper.SharedContent.Text, ClipboardMMHelper.ShareableContent(ref details, snapshot));
        string sep = SharedClipboard.TEXT_TYPE_SEP;
        Assert.AreEqual($"TXT{values[0]}{sep}RTF{values[1]}{sep}HTM{values[2]}{sep}",
            FormHelper.GetClipboardText(snapshot, ref details));
        snapshot.SetData(DataFormats.FileDrop, false, new[] { @"C:\MWB-test\not-shared.txt" });
        details = new ClipboardCapture("Snapshot", ProbeHistory.Clock);
        Assert.AreEqual(ClipboardMMHelper.SharedContent.LocalOnly, ClipboardMMHelper.ShareableContent(ref details, snapshot));
        Assert.IsTrue(details.FileDropMs >= 0);
        Assert.AreEqual(-1.0, details.TextProbeMs);
        Assert.AreEqual(-1.0, details.PlainMs);
    });

    [TestMethod]
    public Task QueuedBitmapUsesTheSnapshotAndKeepsFilePreviewsLocal() => ClipboardTestDesktop.Run(() =>
    {
        using var bitmap = new Bitmap(24, 12);
        var snapshot = new DataObject();
        snapshot.SetImage(bitmap);
        var queued = new ClipboardCapture("Queued", ProbeHistory.Clock);
        Assert.AreEqual(ClipboardMMHelper.SharedContent.Image, ClipboardMMHelper.ShareableContent(ref queued, snapshot));
        Assert.IsTrue(queued.ImageProbeMs >= 0);
        foreach (var mode in new[] { "Snapshot", "Deferred" })
        {
            var comparison = new ClipboardCapture(mode, ProbeHistory.Clock);
            Assert.AreEqual(ClipboardMMHelper.SharedContent.LocalOnly,
                ClipboardMMHelper.ShareableContent(ref comparison, snapshot));
        }
        snapshot.SetData(DataFormats.FileDrop, false, new[] { @"C:\MWB-test\preview.png" });
        Assert.AreEqual(ClipboardMMHelper.SharedContent.LocalOnly, ClipboardMMHelper.ShareableContent(ref queued, snapshot));
        Assert.AreEqual(-1d, queued.TextProbeMs);
        Assert.AreEqual(-1d, queued.ImageProbeMs);
    });

    [TestMethod]
    public Task SyntheticCaptureModesAndPngCarryTimingsThroughTheHelperPipe() =>
        ClipboardTestDesktop.Run(HostedCapture);

    private static void HostedCapture()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            System.Diagnostics.Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        var sockets = Common.Sk;
        var prior = SharedClipboard.Published;
        bool share = Setting.Values.ShareClipboard, switched = SharedClipboard.HasSwitchedMachineSinceLastCopy;
        string? drag = SharedClipboard.LastDragDropFile;
        long copied = SharedClipboard.clipboardCopiedTime;
        var icons = Common.ToggleIcons;
        int icon = Common.toggleIconsIndex;
        bool open = ClipboardTrial.Open;
        var previous = ClipboardTrial.Snapshot();
        string pipe = "MWB-capture-" + Guid.NewGuid().ToString("N");
        using var server = IpcChannel<object>.CreateServer(pipe);
        using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        var rpc = Task.Run(async () =>
        {
            var connected = server.WaitForConnectionAsync();
            await client.ConnectAsync(5000);
            await connected.WaitAsync(TimeSpan.FromSeconds(5));
            IpcChannel<object>.VerifyServerOwner(client);
            LocalSelection.VerifyServer(client);
            LocalSelection.VerifyClient(server, true);
            return (Service: ClipboardRpc.Serve(server, new ClipboardHelper()),
                Proxy: ClipboardRpc.Connect(client));
        }).WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        using var service = rpc.Service;
        using var proxy = rpc.Proxy as IDisposable;
        ClipboardTrial WaitFor(int token)
        {
            Assert.IsTrue(System.Threading.SpinWait.SpinUntil(() =>
                ClipboardTrial.Snapshot().Any(t => t.Token == token && t.PackedBytes > 0), 5000));
            return ClipboardTrial.Snapshot().Single(t => t.Token == token);
        }

        try
        {
            Common.Sk = null;
            Setting.Values.ShareClipboard = true;
            SharedClipboard.Published = null;
            ClipboardTrial.Clear();
            ClipboardTrial.Open = true;
            int token = 19000;
            foreach (string requested in new[] { "Classic", "Snapshot", "Deferred", "Queued" })
            {
                var sample = new ClipboardSample(++token, 16000, 1);
                string text = sample.Generate();
                uint sequence = SharedClipboard.CopyTestText(text, sample, 0, null!, mode: requested);
                Assert.AreNotEqual(0u, sequence);
                double notified = ProbeHistory.Clock;
                bool marked = ClipboardCapture.HasSnapshotMarker();
                Assert.AreEqual(requested is "Snapshot" or "Deferred", marked);
                string mode = FormHelper.ComparisonModeAsync(rpc.Proxy, sequence).GetAwaiter().GetResult();
                Assert.AreEqual(requested, mode);
                var details = new ClipboardCapture(mode, notified, 0, ProbeHistory.Clock - notified);
                ClipboardTrial.CaptureDetails(sequence, sample.Token,
                    details with { Mode = mode == "Classic" ? "Snapshot" : "Classic" });
                Assert.AreEqual(-1.0, ClipboardTrial.Snapshot()[0].NotificationMs, "Ignore mismatched modes.");
                int ticket = rpc.Proxy.PrepareText(sequence).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                Assert.IsTrue(ticket > 0, "Reserve the selection before rendering any text.");
                rpc.Proxy.ReportCaptureRetries(sequence, 1).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                Assert.AreEqual(ClipboardMMHelper.SharedContent.Text, FormHelper.ReadContent(ref details, out var snapshot));
                Assert.AreEqual(requested != "Classic", snapshot != null);
                string wire = FormHelper.GetClipboardText(snapshot!, ref details);
                Assert.AreEqual("TXT" + text + SharedClipboard.TEXT_TYPE_SEP, wire);
                FormHelper.SendCapturedText(rpc.Proxy, sequence, wire, details);
                var result = WaitFor(sample.Token);
                Assert.AreEqual(ticket, SharedClipboard.Published!.Id);
                Assert.AreEqual(1, result.CaptureRetries);
                Assert.IsTrue(result.NotificationMs >= 0);
                Assert.AreEqual(mode, result.Details.Mode);
                Assert.AreEqual(notified, result.Details.NotifiedAt, 0.001);
                Assert.AreEqual(requested != "Classic", result.Details.SnapshotMs >= 0);
                Assert.IsTrue(result.Details.FileDropMs >= 0 && result.Details.TextProbeMs >= 0);
                Assert.IsTrue(result.Details.PlainMs >= 0 && result.Details.RtfMs >= 0 && result.Details.HtmlMs >= 0);
                Assert.IsTrue(result.Details.AssembleMs >= 0 && result.Details.BeginTextMs >= 0);
                Assert.AreEqual(-1.0, result.Details.ImageMs);
                Assert.AreEqual(wire, ClipboardTextDecoder.Decode(SharedClipboard.Published!.Bytes));
                Assert.AreEqual("Classic", rpc.Proxy.CaptureMode(sequence).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult());
            }

            var picture = new ClipboardSample(++token, 640 * 360, 3);
            using var original = ClipboardPicture.Generate(picture);
            using var imageOwner = new System.Windows.Forms.Form();
            uint seq = SharedClipboard.CopyTestImage(original, picture, 0, null!, owner: imageOwner.Handle);
            var imageDetails = new ClipboardCapture("Classic", ProbeHistory.Clock, 0, 0);
            Assert.IsFalse(ClipboardCapture.HasSnapshotMarker());
            Assert.AreEqual(ClipboardMMHelper.SharedContent.Image, FormHelper.ReadContent(ref imageDetails, out _));
            using var image = FormHelper.ReadImage(ref imageDetails, out var captured);
            using var png = new MemoryStream();
            image.Save(png, ImageFormat.Png);
            double sent = ProbeHistory.Clock;
            rpc.Proxy.PackedImageTimed(seq, png.ToArray(), picture.Token, captured, sent - captured,
                sent, imageDetails.Mode, imageDetails.ToArray());
            var received = WaitFor(picture.Token);
            Assert.IsTrue(received.Details.ImageProbeMs >= 0 && received.Details.ImageMs >= 0);
            Assert.AreEqual(-1.0, received.Details.BeginTextMs);
            Assert.IsTrue(SharedClipboard.Published!.Image);

            // A regular screenshot does not carry a test token. CopyTestImage
            // requests Classic, so it alone cannot exercise this path.
            // Write from a separate app so the controller's process-owner
            // echo guard does not treat our test fixture as a received item.
            var writer = new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { "-NoProfile", "-NonInteractive", "-STA", "-Command",
                    "$ErrorActionPreference='Stop'; Add-Type -AssemblyName System.Windows.Forms; " +
                    "$b=[Drawing.Bitmap]::new(48,24); $b.SetPixel(4,7,[Drawing.Color]::Red); " +
                    "[Windows.Forms.Clipboard]::SetImage($b); $b.Dispose()" },
            };
            using var external = System.Diagnostics.Process.Start(writer)!;
            Assert.IsTrue(external.WaitForExit(15000));
            Assert.AreEqual(0, external.ExitCode);
            uint ordinary = SharedClipboard.GetClipboardSequenceNumber();
            string selected = FormHelper.ComparisonModeAsync(rpc.Proxy, ordinary).GetAwaiter().GetResult();
            Assert.AreEqual("Queued", selected);
            var queued = new ClipboardCapture(selected, ProbeHistory.Clock);
            Assert.AreEqual(ClipboardMMHelper.SharedContent.Image, FormHelper.ReadContent(ref queued, out var source));
            Assert.IsNotNull(source);
            using var copy = FormHelper.ReadImage(ref queued, out double started);
            Assert.IsNotNull(copy);
            Assert.AreEqual(new Size(48, 24), copy.Size);
            using var encoded = new MemoryStream();
            copy.Save(encoded, ImageFormat.Png);
            double packedAt = ProbeHistory.Clock;
            rpc.Proxy.PackedImage(ordinary, encoded.ToArray(), 0, started, packedAt - started, packedAt);
            Assert.IsTrue(System.Threading.SpinWait.SpinUntil(() =>
                SharedClipboard.Published is { Image: true, Test: 0 } item && item.Sequence == ordinary, 5000));
            CollectionAssert.AreEqual(encoded.ToArray(), SharedClipboard.Published!.Bytes);
        }
        finally
        {
            ClipboardTrial.Clear();
            ClipboardTrial.Open = open;
            if (open)
                foreach (var trial in previous.Reverse()) ClipboardTrial.Store(trial);
            SharedClipboard.ClearOldOffer();
            SharedClipboard.Published = prior;
            SharedClipboard.LastDragDropFile = drag;
            SharedClipboard.clipboardCopiedTime = copied;
            SharedClipboard.HasSwitchedMachineSinceLastCopy = switched;
            Common.SetToggleIcon(icons);
            Common.toggleIconsIndex = icon;
            Setting.Values.ShareClipboard = share;
            Common.Sk = sockets;
            WindowsClipboard.Clear();
        }
    }
}
