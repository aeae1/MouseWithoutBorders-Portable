// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using SharedClipboard = MouseWithoutBorders.Core.Clipboard;
using WindowsClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class ClipboardProcessTests
{
    [TestMethod]
    public Task CaptureGeneratedImageFromAnotherProcess() => ClipboardTestDesktop.Run(() =>
    {
        using var current = Process.GetCurrentProcess();
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            current.SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        using var owner = new System.Windows.Forms.Form();
        var sample = new ClipboardSample(327, 640 * 360, 3);
        using var bitmap = ClipboardPicture.Generate(sample);
        WindowsClipboard.SetText("Generated test selection");
        try
        {
            uint initial = SharedClipboard.GetClipboardSequenceNumber();
            for (int i = 0; ; i++)
            {
                try
                {
                    Assert.IsTrue(SharedClipboard.TryWriteBitmap(owner.Handle, bitmap, initial, out _));
                    break;
                }
                catch (ExternalException) when (i < 8 && SharedClipboard.GetClipboardSequenceNumber() == initial)
                {
                    System.Threading.Thread.Sleep(12);
                }
            }
            CheckExternalOwner(owner.Handle, sample);
        }
        finally { WindowsClipboard.Clear(); }
    });

    private static void CheckExternalOwner(IntPtr owner, ClipboardSample sample)
    {
        string key = "MWB-Capture-" + Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, key + "-ready");
        using var read = new EventWaitHandle(false, EventResetMode.AutoReset, key + "-read");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-STA", "-Command", Publisher },
        };
        start.Environment["MWB_CAPTURE_EVENTS"] = key;
        start.Environment["MWB_CAPTURE_OWNER"] = owner.ToString();
        using var child = Process.Start(start)!;
        var errors = child.StandardError.ReadToEndAsync();
        string ErrorText() => errors.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        try
        {
            foreach (string format in new[] { "CF_BITMAP", "CF_DIB" })
            {
                // EmptyClipboard synchronously notifies the previous owner.
                var timer = Stopwatch.StartNew();
                while (!ready.WaitOne(5))
                {
                    Application.DoEvents();
                    if (child.HasExited) Assert.Fail($"{format} publisher exited. {ErrorText()}");
                    Assert.IsTrue(timer.ElapsedMilliseconds < 10000, $"{format} publisher timed out.");
                }
                foreach (string mode in new[] { "Classic", "Queued" })
                {
                    var details = new ClipboardCapture(mode, ProbeHistory.Clock);
                    Assert.AreEqual(ClipboardMMHelper.SharedContent.Image, FormHelper.ReadContent(ref details, out _), $"{format} {mode}");
                    using var copy = FormHelper.ReadImage(ref details, out _, owner);
                    Assert.IsTrue(copy is Bitmap image && ClipboardPicture.Matches(image, sample), $"{format} {mode} changed pixels.");
                    using var png = new MemoryStream();
                    copy.Save(png, ImageFormat.Png);
                    Assert.IsTrue(png.Length > 0);
                }
                read.Set();
            }
            Assert.IsTrue(child.WaitForExit(3000), "Publisher failed to exit.");
            Assert.AreEqual(0, child.ExitCode, ErrorText());
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                child.WaitForExit(2000);
            }
        }
    }

    // Duplicate only our generated selection. The helper normally reads pixels
    // while a different process still owns the native clipboard, without OLE.
    private const string Publisher = """
        $ErrorActionPreference = 'Stop'
        Add-Type -ReferencedAssemblies System.Drawing,System.Windows.Forms,System -TypeDefinition @'
        using System;
        using System.Drawing;
        using System.Runtime.InteropServices;
        using System.Threading;
        using System.Windows.Forms;
        public static class Publisher {
            [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
            [DllImport("user32.dll")] static extern bool CloseClipboard();
            [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
            [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
            [DllImport("user32.dll")] static extern bool EmptyClipboard();
            [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr data);
            [DllImport("ole32.dll")] static extern IntPtr OleDuplicateData(IntPtr data, uint format, uint flags);
            [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr bitmap);
            [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr memory);

            public static void Run(string key, long source) {
                IntPtr expected = new IntPtr(source);
                using (var ready = EventWaitHandle.OpenExisting(key + "-ready"))
                using (var read = EventWaitHandle.OpenExisting(key + "-read"))
                using (var window = new Form()) {
                    foreach (uint format in new uint[] { 2, 8 }) {
                        for (int i = 0; !OpenClipboard(window.Handle); i++) {
                            if (i >= 12) throw new Exception("Clipboard busy");
                            Thread.Sleep(10);
                        }
                        IntPtr copy = IntPtr.Zero;
                        try {
                            if (GetClipboardOwner() != expected) throw new Exception("Selection changed");
                            var data = GetClipboardData(format);
                            if (data == IntPtr.Zero) throw new Exception("Missing bitmap format");
                            if (format == 2) {
                                using (var image = Image.FromHbitmap(data))
                                    if (image.Width != 640 || image.Height != 360 || (image.GetPixel(10, 10).ToArgb() & 0xffffff) != 0x163052)
                                        throw new Exception("Unexpected generated bitmap");
                            }
                            copy = OleDuplicateData(data, format, 0);
                            if (copy == IntPtr.Zero || !EmptyClipboard() || SetClipboardData(format, copy) == IntPtr.Zero)
                                throw new Exception("Unable to publish image");
                            copy = IntPtr.Zero;
                            expected = window.Handle;
                        } finally {
                            CloseClipboard();
                            if (copy != IntPtr.Zero) {
                                if (format == 2) DeleteObject(copy); else GlobalFree(copy);
                            }
                        }
                        ready.Set();
                        var timeout = System.Diagnostics.Stopwatch.StartNew();
                        while (!read.WaitOne(5)) {
                            Application.DoEvents();
                            if (timeout.ElapsedMilliseconds > 5000) throw new TimeoutException("Reader did not respond");
                        }
                    }
                }
            }
        }
        '@
        [Publisher]::Run($env:MWB_CAPTURE_EVENTS, [long]$env:MWB_CAPTURE_OWNER)
        """;
}
