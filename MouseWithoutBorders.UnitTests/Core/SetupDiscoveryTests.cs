// Licensed under the MIT license.
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class SetupDiscoveryTests
{
    // No test needs the real discovery port, a firewall exception or a physical LAN.
    private static readonly SetupDiscovery.Lan[] Local = [new(IPAddress.Loopback, 8, 0)];

    [TestMethod]
    public void OnlyPrivateOnLinkUnicastFromTheExpectedAdapterIsEligible()
    {
        var lan = new SetupDiscovery.Lan(IPAddress.Parse("192.168.1.2"), 25, 5);
        Assert.AreEqual(IPAddress.Parse("192.168.1.127"), lan.Broadcast);
        Assert.IsTrue(lan.Accepts(IPAddress.Parse("192.168.1.126"), 5));
        Assert.IsFalse(lan.Accepts(IPAddress.Parse("192.168.1.126"), 6));
        foreach (string address in new[] { "192.168.1.0", "192.168.1.2", "192.168.1.127", "192.168.1.128",
                                           "192.168.2.5", "255.255.255.255", "224.0.0.1", "0.0.0.0", "::1" })
            Assert.IsFalse(lan.Accepts(IPAddress.Parse(address), 5), address);
        foreach (string address in new[] { "10.0.1.7", "172.16.3.4", "172.31.2.1", "192.168.1.2", "169.254.2.1" })
            Assert.IsTrue(SetupDiscovery.Lan.Eligible(IPAddress.Parse(address), 24), address);
        foreach (string address in new[] { "127.0.0.1", "172.15.3.4", "172.32.2.1", "203.0.113.1", "192.167.1.2", "::1" })
            Assert.IsFalse(SetupDiscovery.Lan.Eligible(IPAddress.Parse(address), 24), address);
        foreach (int prefix in new[] { 0, 15, 31, 32 })
            Assert.IsFalse(SetupDiscovery.Lan.Eligible(lan.Address, prefix));
    }

    [TestMethod]
    public void DiscoveryDatagramsRejectTruncationForeignSearchesAndMalformedReplies()
    {
        Guid query = Guid.NewGuid();
        byte[] packet = SetupDatagram.Query(query);
        Assert.IsTrue(SetupDatagram.IsQuery(packet));
        Assert.IsFalse(SetupDatagram.IsQuery(SetupDatagram.Query(Guid.Empty)));
        Assert.IsFalse(SetupDatagram.IsQuery(packet[..^1]));
        Assert.IsFalse(SetupDatagram.IsQuery([..packet, 0]));
        packet[^1] = 1;
        Assert.IsFalse(SetupDatagram.IsQuery(packet));
        packet[^1] = 0;
        var offer = new SetupOffer("Office_PC-12", false, Guid.NewGuid(), new(IPAddress.Any, 49152), 121000);
        SetupDatagram.Reply(packet, offer, 1000);
        Assert.IsFalse(SetupDatagram.IsQuery(packet));
        var ip = IPAddress.Parse("192.168.1.42");
        bool Read(byte[] bytes) => SetupDatagram.TryRead(bytes, query, ip, out _);
        Assert.IsTrue(SetupDatagram.TryRead(packet, query, ip, out SetupOffer actual));
        Assert.AreEqual(ip, actual.Endpoint.Address);
        Assert.AreEqual(offer.Endpoint.Port, actual.Endpoint.Port);
        Assert.AreEqual(offer.Name, actual.Name);
        Assert.AreEqual("", actual.GroupId);
        Assert.IsFalse(actual.InGroup);
        Assert.IsFalse(SetupDatagram.TryRead(packet, Guid.NewGuid(), ip, out _));
        for (int i = 0; i < packet.Length; i++) Assert.IsFalse(Read(packet[..i]));
        Assert.IsFalse(Read([..packet, 0]));
        foreach (int offset in new[] { 0, 8, 62, 63, 64, packet.Length - 1 })
        {
            byte[] invalid = packet.ToArray();
            invalid[offset] ^= 255;
            Assert.IsFalse(Read(invalid));
        }
        foreach (int milliseconds in new[] { -1, 0, 120001 })
        {
            byte[] invalid = packet.ToArray();
            BinaryPrimitives.WriteInt32BigEndian(invalid.AsSpan(58), milliseconds);
            Assert.IsFalse(Read(invalid));
        }
        foreach (string bad in new[] { "", ",", ".", "127.0.0.1", "a..b", "bad\nname", "ú", "name\\file", new string('a', 33) })
            Assert.IsFalse(SetupDatagram.ValidName(bad));
        Assert.IsTrue(SetupDatagram.ValidName(new string('a', 32)));
        byte[] lowPort = packet.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(lowPort.AsSpan(56), 80);
        Assert.IsFalse(Read(lowPort));
        packet.AsSpan(24, 16).Clear();
        Assert.IsFalse(Read(packet));
    }

    [TestMethod]
    public async Task OneOfferSurvivesDuplicatesRejectsStaleTokensAndCarriesVerifiedPairing()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        CancellationToken ct = timeout.Token;
        string group = Guid.NewGuid().ToString("N");
        using var visible = new SetupDiscovery("studio", true, ct, group, Local, 0);
        int port = visible.Port;
        Task<TcpClient> accepting = visible.AcceptAsync(ct);
        var hits = await SetupDiscovery.SearchAsync([Local[0], Local[0]], port, ct);
        Assert.AreEqual(1, hits.Count);
        var offer = hits.Single();
        Assert.AreEqual("studio", offer.Name);
        Assert.AreEqual(group, offer.GroupId);
        Assert.IsTrue(offer.InGroup);
        Assert.AreEqual(visible.Token, offer.Token);
        Assert.IsTrue(offer.ExpiresAt - Environment.TickCount64 is > 0 and <= 120_000);
        await Assert.ThrowsExceptionAsync<IOException>(() => SetupDiscovery.ConnectAsync(offer with { ExpiresAt = 0 }, ct));
        try
        {
            using var stale = await SetupDiscovery.ConnectAsync(offer with { Token = Guid.NewGuid() }, ct);
            Assert.Fail("A stale visibility token was accepted.");
        }
        catch (Exception error) when (error is IOException or SocketException) { }
        Assert.IsFalse(accepting.IsCompleted);
        using var guest = await SetupDiscovery.ConnectAsync(offer, ct);
        using var host = await accepting;
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => visible.AcceptAsync(ct));

        // The offer is now private. Its UDP port can be immediately reused.
        using var next = new SetupDiscovery("studio", true, ct, group, Local, port);
        Assert.AreNotEqual(offer.Token, next.Token);
        next.Dispose();
        string? serverCode = null, clientCode = null;
        string hostHello = "studio/" + visible.Token.ToString("N");
        var server = PairChannel.OpenAsync(host.GetStream(), true, hostHello, (peer, digits, _) =>
        {
            serverCode = digits;
            return Task.FromResult(peer == "laptop");
        }, ct);
        var client = PairChannel.OpenAsync(guest.GetStream(), false, "laptop", (peer, digits, _) =>
        {
            clientCode = digits;
            return Task.FromResult(peer == "studio/" + offer.Token.ToString("N"));
        }, ct);
        await using var verifiedHost = await server;
        await using var verifiedGuest = await client;
        Assert.IsNotNull(serverCode);
        Assert.AreEqual(serverCode, clientCode);
        await verifiedHost.SendAsync("layout", ct);
        Assert.AreEqual("layout", await verifiedGuest.ReceiveAsync(ct));
    }

    [TestMethod]
    public async Task HidingAndCancellationStopBothListenersAndReleaseTheirPorts()
    {
        // Alternate the two shutdown paths. A cancellation callback can
        // finish the UDP read or TCP accept before its sibling has run.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        for (int trial = 0; trial < 16; trial++)
        {
            using var stop = new CancellationTokenSource();
            using var visible = new SetupDiscovery("net", false, stop.Token, "", Local, 0);
            int port = visible.Port;
            var accept = visible.AcceptAsync(timeout.Token);
            if (trial % 2 == 0) visible.Dispose(); else stop.Cancel();
            try
            {
                using var unexpected = await accept.WaitAsync(timeout.Token);
                Assert.Fail("A hidden PC accepted a request.");
            }
            catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { }
            using var next = new SetupDiscovery("net", false, timeout.Token, "", Local, port);
            Assert.AreNotEqual(visible.Token, next.Token);
        }
    }
}
