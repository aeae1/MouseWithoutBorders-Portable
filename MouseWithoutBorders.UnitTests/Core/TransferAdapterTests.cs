// Licensed under the MIT license.
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using Newtonsoft.Json;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class TransferAdapterTests
{
    [TestMethod]
    public void AddressMatchingNormalizesMappedIpv4AndHonorsIpv6Scope()
    {
        var address = IPAddress.Parse("192.0.2.123");
        Assert.IsTrue(TransferAdapter.Matches(address, address.MapToIPv6()));
        Assert.IsTrue(TransferAdapter.Matches(address.MapToIPv6(), address));
        Assert.IsFalse(TransferAdapter.Matches(address, IPAddress.Parse("192.0.2.124")));
        Assert.IsFalse(TransferAdapter.Matches(IPAddress.Parse("fe80::1%2"), IPAddress.Parse("fe80::1%3")));
        Assert.AreEqual(new TransferAdapter(), TransferAdapter.Capture(null));
        Assert.AreEqual(new TransferAdapter(), TransferAdapter.Capture(new DnsEndPoint("test.invalid", 123)));
    }

    [TestMethod]
    public void ReportsOnlyHardwareWordsAndDirectionalRates()
    {
        var nic = new TransferAdapter
        {
            Kind = "Wi-Fi", Up = true, TxBps = 433_300_000, RxBps = 866_700_000,
            Model = TransferAdapter.HardwareModel("Intel(R) Wi-Fi 6 AX201 160MHz #3 SSID MyHome 10.0.0.1 00:11:22:33:44:55"),
        };
        Assert.AreEqual("Intel Wi-Fi 6 AX201 160MHz", nic.Model);
        Assert.IsTrue(nic.Valid());
        Assert.AreEqual("Wi-Fi · Intel Wi-Fi 6 AX201 160MHz · up · TX 433.3 / RX 866.7 Mbps", nic.Summary());
        Assert.AreEqual("Realtek PCIe 2.5GbE Family Controller",
            TransferAdapter.HardwareModel("Realtek PCIe 2.5GbE Family Controller #2"));
        Assert.AreEqual(nic, JsonConvert.DeserializeObject<TransferAdapter>(JsonConvert.SerializeObject(nic)));
        var single = new TransferAdapter { Kind = "Ethernet", SpeedBps = 1_000_000_000 };
        Assert.IsTrue(single.Valid());
        Assert.AreEqual("Ethernet · down · Link 1000 Mbps", single.Summary());
    }

    [TestMethod]
    public void InvalidPeerFieldsNeverEnterTheReport()
    {
        var good = new TransferAdapter { Kind = "Ethernet", Up = true, TxBps = 100_000_000 };
        foreach (var bad in new[]
        {
            good with { Kind = "Unknown" }, good with { Kind = "Custom" },
            good with { TxBps = -1 }, good with { SpeedBps = 1 }, good with { RxBps = long.MaxValue },
            good with { Model = null! }, good with { Model = new string('X', 65) },
            good with { Model = "Intel\r\nAdapter" }, good with { Model = "=Formula" },
            good with { Model = "Wi-Fi 192.0.2.1" }, good with { Model = "Family ac-12-13-14-15-16" },
        })
        {
            Assert.IsFalse(bad.Valid());
            Assert.AreEqual("Adapter unknown", bad.Summary());
        }
    }

    [TestMethod]
    public void NativeLayoutAndLoopbackLookupAreSafe()
    {
        var row = typeof(TransferAdapter).GetNestedType("IfRow", BindingFlags.NonPublic)!;
        Assert.AreEqual(1352, Marshal.SizeOf(row));
        Assert.AreEqual(1192, Marshal.OffsetOf(row, "Transmit").ToInt32());
        Assert.AreEqual(1200, Marshal.OffsetOf(row, "Receive").ToInt32());
        var result = TransferAdapter.Capture(new IPEndPoint(IPAddress.Loopback.MapToIPv6(), 4567));
        Assert.IsTrue(result.Valid());
        Assert.IsTrue(result.Kind is "Loopback" or "Unknown");
        Assert.IsFalse(result.Summary().Contains("127.0.0.1"));
    }
}
