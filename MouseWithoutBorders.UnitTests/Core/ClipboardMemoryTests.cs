// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using SharedClipboard = MouseWithoutBorders.Core.Clipboard;
using WindowsClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class ClipboardMemoryTests
{
    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr process, uint flags);
    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")]
    private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string name);

    private static Task OnDesktop(Action<IntPtr> test) => ClipboardTestDesktop.Run(() =>
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        using var owner = new System.Windows.Forms.Form();
        WindowsClipboard.SetText("Generated test selection");
        try { test(owner.Handle); }
        finally { WindowsClipboard.Clear(); }
    });

    private static uint Write(IntPtr owner, Bitmap bitmap, ArraySegment<byte> png = default)
    {
        uint expected = SharedClipboard.GetClipboardSequenceNumber();
        for (int i = 0; ; i++)
        {
            try
            {
                Assert.IsTrue(SharedClipboard.TryWriteBitmap(owner, bitmap, expected, out uint written, png));
                Assert.AreNotEqual(expected, written);
                Assert.AreEqual(written, SharedClipboard.GetClipboardSequenceNumber());
                return written;
            }
            catch (ExternalException) when (i < 8 && SharedClipboard.GetClipboardSequenceNumber() == expected)
            {
                System.Threading.Thread.Sleep(12);
            }
        }
    }

    // The shell can briefly open a freshly written bitmap. Retry only a busy
    // open, on this desktop thread and for the original clipboard sequence.
    // Conversion errors, changed selections and pixel mismatches still fail.
    private static Bitmap ReadAfterWrite(IntPtr reader, uint sequence)
    {
        ReadOnlySpan<int> delays = [10, 25, 50, 90];
        for (int attempt = 0; ; attempt++)
        {
            Assert.AreEqual(sequence, SharedClipboard.GetClipboardSequenceNumber());
            var bitmap = SharedClipboard.ReadBitmap(sequence, out int issue, reader);
            if (issue == ClipboardIssue.BitmapBusy && attempt < delays.Length)
            {
                Assert.IsNull(bitmap);
                System.Threading.Thread.Sleep(delays[attempt]);
                continue;
            }
            Assert.AreEqual(0, issue, $"Native bitmap read after {attempt} retries");
            Assert.IsNotNull(bitmap);
            return bitmap;
        }
    }

    // Just as for GetText, WinForms can return null on brief clipboard
    // contention. Never rewrite the image or retry a changed selection.
    private static Bitmap ReadWinFormsImage(uint sequence)
    {
        for (int attempt = 0; ; attempt++)
        {
            Assert.AreEqual(sequence, SharedClipboard.GetClipboardSequenceNumber());
            try
            {
                var image = WindowsClipboard.GetImage();
                if (image is Bitmap bitmap) return bitmap;
                using (image) Assert.IsNull(image, "Unexpected clipboard image type.");
            }
            catch (ExternalException) when (attempt < 8) { }
            Assert.IsTrue(attempt < 8, "WinForms could not read the original clipboard image.");
            System.Threading.Thread.Sleep(12);
        }
    }

    [TestMethod]
    public Task RepeatedImageCopiesDoNotAccumulateBitmaps() => OnDesktop(owner =>
    {
        using var process = Process.GetCurrentProcess();
        void Round(int index)
        {
            int pattern = 3 + index % 4;
            var sample = new ClipboardSample(1000 + index, ClipboardBattery.Picture(pattern).Characters, pattern);
            using var image = ClipboardPicture.Generate(sample);
            Assert.AreEqual(0, SharedClipboard.AlphaPng(image).Count);
            var sequence = Write(owner, image);
            using var native = ReadAfterWrite(owner, sequence);
            Assert.IsTrue(ClipboardPicture.Matches(native, sample), $"Native image {index}");
            using var actual = ReadWinFormsImage(sequence);
            Assert.IsTrue(ClipboardPicture.Matches(actual, sample), $"Image {index}");
            Assert.AreEqual(sequence, SharedClipboard.GetClipboardSequenceNumber());
            Application.DoEvents();
        }

        // Warm up GDI and WinForms, then write three full image blocks,
        // including 18 full-screen 1080p images. One leak per write used to
        // leave 72 extra GDI handles and ~246 MiB of bitmap memory.
        for (int i = 0; i < 4; i++) Round(i);
        uint initial = GetGuiResources(process.Handle, 0);
        Assert.IsTrue(initial > 0);
        for (int i = 4; i < 76; i++) Round(i);
        uint final = GetGuiResources(process.Handle, 0);
        Assert.IsTrue(final <= initial + 4, $"GDI count grew from {initial} to {final}.");
        if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is string dir &&
            Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS") != null)
            File.WriteAllText(Path.Combine(dir, "mwb-settings-stage-clipboard-handles.txt"),
                $"72 image copies, GDI {initial} -> {final}.");
    });

    [TestMethod]
    public Task PaddedDibRowsPreserveOrientationAndColour() => OnDesktop(owner =>
    {
        foreach (int width in new[] { 5, 6, 7, 8 })
        {
            using var image = new Bitmap(width, 3);
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < width; x++)
                    image.SetPixel(x, y, Color.FromArgb(17 + x, 3 + y, 200 - x * y));
            uint sequence = Write(owner, image);
            Assert.IsTrue(IsClipboardFormatAvailable(8));
            Assert.IsTrue(IsClipboardFormatAvailable(2));
            using var copy = ReadAfterWrite(owner, sequence);
            Assert.AreEqual(image.Size, copy.Size);
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < width; x++)
                    Assert.AreEqual(image.GetPixel(x, y).ToArgb(), copy.GetPixel(x, y).ToArgb());
        }
    });

    [TestMethod]
    public Task BusyBitmapCanOnlyBeRetriedForItsOriginalSelection() => OnDesktop(owner =>
    {
        var sample = new ClipboardSample(327, 640 * 360, 3);
        using var image = ClipboardPicture.Generate(sample);
        var sequence = Write(owner, image);
        using var opened = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = Task.Run(() =>
        {
            for (int i = 0; !OpenClipboard(IntPtr.Zero); i++)
            {
                if (i == 8) Assert.Fail("Could not acquire the generated selection.");
                System.Threading.Thread.Sleep(12);
            }
            try
            {
                opened.Set();
                Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(5)));
            }
            finally { Assert.IsTrue(CloseClipboard()); }
        });
        try
        {
            Assert.IsTrue(opened.Wait(TimeSpan.FromSeconds(3)));
            Assert.IsNull(SharedClipboard.ReadBitmap(sequence, out int issue, owner));
            Assert.AreEqual(ClipboardIssue.BitmapBusy, issue);
        }
        finally
        {
            release.Set();
            holder.GetAwaiter().GetResult();
        }
        using var recovered = SharedClipboard.ReadBitmap(sequence, out int result, owner);
        Assert.AreEqual(0, result);
        Assert.IsTrue(ClipboardPicture.Matches(recovered, sample));
        WindowsClipboard.SetText("Newer copy");
        Assert.IsNull(SharedClipboard.ReadBitmap(sequence, out int changed, owner));
        Assert.AreEqual(ClipboardIssue.Changed, changed);
        Assert.AreEqual("Newer copy", WindowsClipboard.GetText());
    });

    [TestMethod]
    public Task RejectedImagesReleaseHandlesAndPreserveNewerCopy() => OnDesktop(owner =>
    {
        using var image = new Bitmap(160, 90);
        image.SetPixel(15, 14, Color.FromArgb(130, 11, 23, 54));
        var png = SharedClipboard.AlphaPng(image);
        Assert.IsTrue(png.Count > 0);
        using var buffer = new MemoryStream(png.Array!, png.Offset, png.Count, writable: false);
        using var decoded = new Bitmap(buffer);
        Assert.AreEqual(image.GetPixel(15, 14).ToArgb(), decoded.GetPixel(15, 14).ToArgb());
        uint stale = Write(owner, image, png);
        Assert.IsTrue(IsClipboardFormatAvailable(RegisterClipboardFormat("PNG")));
        Assert.IsTrue(IsClipboardFormatAvailable(2));
        WindowsClipboard.SetText("Newer selection");
        uint current = SharedClipboard.GetClipboardSequenceNumber();
        Assert.AreNotEqual(current, stale);
        Assert.IsNull(SharedClipboard.ReadBitmap(stale, out int readIssue));
        Assert.AreEqual(ClipboardIssue.Changed, readIssue);
        Assert.IsNull(SharedClipboard.ReadBitmap(0));
        using var process = Process.GetCurrentProcess();
        uint initial = GetGuiResources(process.Handle, 0);
        for (int i = 0; i < 72; i++)
        {
            Assert.IsFalse(SharedClipboard.TryWriteBitmap(owner, image, stale, out uint written, png));
            Assert.AreEqual(0u, written);
        }
        Assert.IsTrue(GetGuiResources(process.Handle, 0) <= initial + 4);
        Assert.IsFalse(SharedClipboard.TryWriteBitmap(owner, image, 0, out _));
        Assert.ThrowsException<ArgumentException>(() => SharedClipboard.TryWriteBitmap(IntPtr.Zero, image, current, out _));
        Assert.AreEqual("Newer selection", WindowsClipboard.GetText());
        Assert.AreEqual(current, SharedClipboard.GetClipboardSequenceNumber());
    });

    public sealed class Receiver
    {
        internal readonly TaskCompletionSource<string> Text = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<byte[]> Data = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<string[]> LocalPaths = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<string[]> Paths = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void PublishCopy(ByteArrayOrString data, uint sequence)
        {
            if (sequence == 100 && data.IsString) Text.TrySetResult(data.GetString());
            if (sequence == 101 && data.IsByteArray) Data.TrySetResult(data.GetByteArray());
        }
        public void CaptureLocalDrag(int press, string[] paths)
        {
            if (press == 103) LocalPaths.TrySetResult(paths);
        }
        public void CaptureRemoteDrag(int ticket, string[] paths)
        {
            if (ticket == 102) Paths.TrySetResult(paths);
        }
    }

    [TestMethod]
    public async Task BinaryHelperPreservesBothPayloadKindsAndDragPaths()
    {
        string name = "MWB-Binary-" + Guid.NewGuid().ToString("N");
        using var server = IpcChannel<object>.CreateServer(name);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var connected = server.WaitForConnectionAsync();
        await client.ConnectAsync(5000);
        await connected.WaitAsync(TimeSpan.FromSeconds(5));
        IpcChannel<object>.VerifyServerOwner(client);
        LocalSelection.VerifyServer(client);
        LocalSelection.VerifyClient(server, true);
        var receiver = new Receiver();
        using var service = ClipboardRpc.Serve(server, receiver);
        var proxy = ClipboardRpc.Connect(client);
        using var connection = (IDisposable)proxy;
        const string text = "café 東京 🚲";
        byte[] bytes = new byte[2 * 1024 * 1024 + 3];
        new Random(503).NextBytes(bytes);
        string[] paths = [@"C:\test\東京.txt", @"D:\generated sample.png"];
        proxy.PublishCopy(text, 100);
        proxy.PublishCopy(bytes, 101);
        proxy.CaptureRemoteDrag(102, paths);
        proxy.CaptureLocalDrag(103, paths);
        await Task.WhenAll(receiver.Text.Task, receiver.Data.Task, receiver.Paths.Task, receiver.LocalPaths.Task).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.AreEqual(text, await receiver.Text.Task);
        Assert.IsTrue(bytes.AsSpan().SequenceEqual(receiver.Data.Task.Result));
        CollectionAssert.AreEqual(paths, await receiver.Paths.Task);
        CollectionAssert.AreEqual(paths, await receiver.LocalPaths.Task);
    }
}
