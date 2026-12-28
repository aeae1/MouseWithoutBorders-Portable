// Licensed under the MIT license.
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class PairChannelTests
{
    private const string ClientHello = "{\"pc\":\"net\",\"offer\":\"example\"}";
    private const string ServerHello = "{\"pc\":\"lenovo\",\"offer\":\"example\"}";
    private const string Key = "A2tDF3f6A7n4";

    private static async Task OnLoopback(Func<Stream, Stream, CancellationToken, Task> exercise)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        var connect = client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, timeout.Token);
        using var server = await listener.AcceptTcpClientAsync(timeout.Token);
        await connect;
        server.NoDelay = true;
        await exercise(server.GetStream(), client.GetStream(), timeout.Token).WaitAsync(timeout.Token);
    }

    private static async Task ExpectFailure(Task<PairChannel> pending)
    {
        try
        {
            await using var unexpected = await pending;
            Assert.Fail("An unauthenticated setup channel was returned.");
        }
        catch (Exception error) when (error is AuthenticationException or IOException or OperationCanceledException or SocketException)
        {
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task BothApprovalsAreRequiredBeforeTransferringAnything(bool approveServerFirst) =>
        OnLoopback(async (server, client, token) =>
        {
            var serverSaw = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var clientSaw = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var serverDecision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var clientDecision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var first = PairChannel.OpenAsync(server, true, ServerHello, (peer, digits, ct) =>
            {
                Assert.AreEqual(ClientHello, peer);
                serverSaw.SetResult(digits);
                return serverDecision.Task.WaitAsync(ct);
            }, token);
            var second = PairChannel.OpenAsync(client, false, ClientHello, (peer, digits, ct) =>
            {
                Assert.AreEqual(ServerHello, peer);
                clientSaw.SetResult(digits);
                return clientDecision.Task.WaitAsync(ct);
            }, token);

            var code = await serverSaw.Task.WaitAsync(token);
            Assert.AreEqual(code, await clientSaw.Task.WaitAsync(token));
            Assert.AreEqual(6, code.Length);
            Assert.IsTrue(code.All(char.IsAsciiDigit));
            Assert.IsFalse(first.IsCompleted || second.IsCompleted);
            (approveServerFirst ? serverDecision : clientDecision).SetResult(true);
            await Task.Delay(30, token);
            Assert.IsFalse(first.IsCompleted || second.IsCompleted);
            (approveServerFirst ? clientDecision : serverDecision).SetResult(true);

            await using var host = await first;
            await using var guest = await second;
            Assert.AreEqual(ClientHello, host.RemoteHello);
            Assert.AreEqual(ServerHello, guest.RemoteHello);
            await host.SendAsync(Key, token);
            Assert.AreEqual(Key, await guest.ReceiveAsync(token));
            await guest.SendAsync("saved", token);
            Assert.AreEqual("saved", await host.ReceiveAsync(token));
        });

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task RejectionDismissesBothComparisons(bool rejectOnServer) =>
        OnLoopback(async (server, client, token) =>
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<bool> Decline(string _, string digits, CancellationToken ct)
            {
                await ready.Task.WaitAsync(ct);
                return false;
            }

            async Task<bool> Wait(string _, string digits, CancellationToken ct)
            {
                ready.SetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
                finally { closed.SetResult(); }
                return true;
            }

            var first = PairChannel.OpenAsync(server, true, ServerHello, rejectOnServer ? Decline : Wait, token);
            var second = PairChannel.OpenAsync(client, false, ClientHello, rejectOnServer ? Wait : Decline, token);
            await Task.WhenAll(ExpectFailure(first), ExpectFailure(second));
            await closed.Task.WaitAsync(token);
        });

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task CancelAfterFirstApprovalDoesNotReleasePeer(bool cancelOnApprovingSide) =>
        OnLoopback(async (server, client, token) =>
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            var firstReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = PairChannel.OpenAsync(server, true, ServerHello, (_, _, _) =>
            {
                firstReady.SetResult();
                return Task.FromResult(true);
            }, cancelOnApprovingSide ? stop.Token : token);
            var second = PairChannel.OpenAsync(client, false, ClientHello, (_, _, ct) =>
            {
                secondReady.SetResult();
                return new TaskCompletionSource<bool>().Task.WaitAsync(ct);
            }, cancelOnApprovingSide ? token : stop.Token);
            await Task.WhenAll(firstReady.Task, secondReady.Task).WaitAsync(token);
            await Task.Delay(50, token);
            stop.Cancel();
            await Task.WhenAll(ExpectFailure(first), ExpectFailure(second)).WaitAsync(TimeSpan.FromSeconds(5));
        });

    [TestMethod]
    public Task SavedKeyIsCaseSensitive() =>
        OnLoopback(async (server, client, token) =>
        {
            var first = PairChannel.OpenKnownAsync(server, true, Key, token);
            var second = PairChannel.OpenKnownAsync(client, false, Key.ToLowerInvariant(), token);
            await Assert.ThrowsExceptionAsync<AuthenticationException>(() => first);
            await Assert.ThrowsExceptionAsync<AuthenticationException>(() => second);
        });

    [TestMethod]
    public Task SavedKeyAuthenticatesBothDirectionsAndPreservesMessageBoundaries() =>
        OnLoopback(async (server, client, token) =>
        {
            var first = PairChannel.OpenKnownAsync(server, true, Key, token);
            var second = PairChannel.OpenKnownAsync(client, false, Key, token);
            await using var host = await first;
            await using var guest = await second;
            Assert.AreEqual("", host.RemoteHello);
            await host.SendAsync("one", token);
            await host.SendAsync("two", token);
            Assert.AreEqual("one", await guest.ReceiveAsync(token));
            Assert.AreEqual("two", await guest.ReceiveAsync(token));

            string max = new('x', 65536);
            var send = guest.SendAsync(max, token);
            Assert.AreEqual(max, await host.ReceiveAsync(token));
            await send;
            await Assert.ThrowsExceptionAsync<InvalidDataException>(() => guest.SendAsync(max + "x", token));
            await Assert.ThrowsExceptionAsync<InvalidDataException>(() => guest.SendAsync("", token));
        });

    [TestMethod]
    public Task KeyChallengeAndPairingAreNotInterchangeable() =>
        OnLoopback(async (server, client, token) =>
        {
            var first = PairChannel.OpenKnownAsync(server, true, Key, token);
            var second = PairChannel.OpenAsync(client, false, ClientHello, (_, _, _) =>
            {
                Assert.Fail("A different protocol reached user confirmation.");
                return Task.FromResult(false);
            }, token);
            await Task.WhenAll(ExpectFailure(first), ExpectFailure(second));
        });

    [TestMethod]
    public async Task SetupRejectsEmptyOversizedTruncatedAndMalformedFrames()
    {
        static Task<string> Read(byte[] bytes) =>
            PairChannel.ReadFrameAsync(new MemoryStream(bytes), 4096, CancellationToken.None);

        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => Read([0, 0, 0, 0]));
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => Read([0, 0, 16, 1]));
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => Read([255, 255, 255, 255]));
        await Assert.ThrowsExceptionAsync<EndOfStreamException>(() => Read([0, 0, 0]));
        await Assert.ThrowsExceptionAsync<EndOfStreamException>(() => Read([0, 0, 0, 2, 42]));
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => Read([0, 0, 0, 1, 255]));
    }

    [TestMethod]
    public async Task InvalidInvitationsDoNotStartTls()
    {
        foreach (var hello in new[] { string.Empty, new string('x', 4097), new string('ü', 2049) })
        {
            using var stream = new MemoryStream();
            await Assert.ThrowsExceptionAsync<ArgumentException>(() =>
                PairChannel.OpenAsync(stream, false, hello, (_, _, _) => Task.FromResult(true), CancellationToken.None));
            Assert.IsFalse(stream.CanRead);
            Assert.AreEqual(0, stream.ToArray().Length);
        }
    }

    [TestMethod]
    public async Task CanceledConnectionSendsNothing()
    {
        using var stream = new MemoryStream();
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() =>
            PairChannel.OpenKnownAsync(stream, false, Key, new CancellationToken(canceled: true)));
        Assert.IsFalse(stream.CanRead);
        Assert.AreEqual(0, stream.ToArray().Length);
    }
}
