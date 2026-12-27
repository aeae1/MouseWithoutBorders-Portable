// Licensed under the MIT license.
using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class ClipboardVerificationTests
{
    private static readonly ClipboardSample Text = new(1234, 4096, 1, Unicode: true);
    private static readonly ClipboardSample Picture = new(9876, 640 * 360, 3);

    // Inject readers so none of these tests touches the desktop clipboard.
    private static Task<(int Issue, int Retries)> Read(ClipboardSample sample, Func<string>? text = null,
        Func<Image>? image = null, Func<uint>? current = null, Func<int, CancellationToken, Task>? wait = null,
        CancellationToken token = default) =>
        ClipboardVerification.ReadAsync(sample, 42, token, current ?? (() => 42u),
            text ?? (() => throw new AssertFailedException("Unexpected text read.")),
            image ?? (() => throw new AssertFailedException("Unexpected image read.")),
            wait ?? ((_, _) => Task.CompletedTask));

    [TestMethod]
    public async Task BusyAndTemporarilyEmptySelectionsRecoverOnTheSameSequence()
    {
        int reads = 0;
        var result = await Read(Text, () => ++reads switch
        {
            1 => throw new ExternalException("Busy", unchecked((int)0x800401D0)),
            2 => "",
            _ => Text.Generate(),
        });
        Assert.AreEqual((0, 2), result);
        Assert.AreEqual(3, reads);
        int pictures = 0;
        Assert.AreEqual((0, 1), await Read(Picture, image: () =>
            ++pictures == 1 ? null! : ClipboardPicture.Generate(Picture)));
        Assert.AreEqual(2, pictures);
    }

    [TestMethod]
    public async Task MissingClipboardDataHasAShortRetryBudget()
    {
        int reads = 0, delay = 0;
        var result = await Read(Text, () => { reads++; return ""; }, wait: (ms, _) =>
        {
            Assert.IsTrue(ms > 0);
            delay += ms;
            return Task.CompletedTask;
        });
        Assert.AreEqual(ClipboardIssue.Unreadable, result.Issue);
        Assert.AreEqual(result.Retries + 1, reads);
        Assert.IsTrue(result.Retries is > 0 and <= 5);
        Assert.IsTrue(delay is > 0 and <= 300);
        Assert.AreEqual(ClipboardIssue.Unreadable,
            (await Read(Picture, image: () => throw new ExternalException("Busy", unchecked((int)0x800401D0)))).Issue);
    }

    [TestMethod]
    public async Task WrongMarkersAndCorruptBodiesAreNeverRetried()
    {
        Assert.AreEqual((ClipboardIssue.Marker, 0), await Read(Text, () => "other text"));
        Assert.AreEqual((ClipboardIssue.Marker, 0), await Read(Text, (Text with { Token = 44 }).Generate));
        string expected = Text.Generate();
        int at = expected.IndexOf('é');
        Assert.IsTrue(at > 0);
        string edited = expected[..at] + "e" + expected[(at + 1)..];
        Assert.AreEqual((ClipboardIssue.Mismatch, 0), await Read(Text, () => edited));
        Assert.AreEqual((ClipboardIssue.Marker, 0), await Read(Picture, image: () => new Bitmap(12, 12)));
        Assert.AreEqual((ClipboardIssue.Mismatch, 0), await Read(Picture, image: () =>
        {
            var bitmap = ClipboardPicture.Generate(Picture);
            bitmap.SetPixel(bitmap.Width - 1, bitmap.Height - 1, Color.Red);
            return bitmap;
        }));
    }

    [TestMethod]
    public async Task ChangesBeforeDuringOrAfterAReadAbortVerification()
    {
        Assert.AreEqual((ClipboardIssue.Changed, 0), await Read(Text, current: () => 43));
        Assert.AreEqual((ClipboardIssue.Changed, 0), await Read(Picture, current: () => 0));
        uint current = 42;
        Assert.AreEqual((ClipboardIssue.Changed, 0), await Read(Text, () =>
        {
            current++;
            return "new user selection";
        }, current: () => current));
        int reads = 0;
        current = 42;
        Assert.AreEqual((ClipboardIssue.Changed, 0), await Read(Text, () => { reads++; return ""; },
            current: () => current, wait: (_, _) => { current++; return Task.CompletedTask; }));
        Assert.AreEqual(1, reads);
        int checks = 0;
        Assert.AreEqual((ClipboardIssue.Changed, 0), await Read(Text, Text.Generate,
            current: () => ++checks <= 2 ? 42u : 43u), "Repeat the sequence check after comparison.");
    }

    [TestMethod]
    public async Task CancellationAndUnexpectedErrorsCannotTurnIntoRetries()
    {
        using var cancellation = new CancellationTokenSource();
        int reads = 0;
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => Read(Text, () =>
        {
            reads++;
            return "";
        }, wait: (_, _) =>
        {
            cancellation.Cancel();
            return Task.CompletedTask;
        }, token: cancellation.Token));
        Assert.AreEqual(1, reads);
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => Read(Text, token: cancellation.Token));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            Read(Text, () => throw new InvalidOperationException()));
        await Assert.ThrowsExceptionAsync<ExternalException>(() =>
            Read(Text, () => throw new ExternalException("Access denied", unchecked((int)0x80070005))));
    }
}
