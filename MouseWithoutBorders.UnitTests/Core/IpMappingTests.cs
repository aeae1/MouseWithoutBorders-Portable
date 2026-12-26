// Licensed under the MIT license.
using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class IpMappingTests
{
    [TestMethod]
    public void SingleManualEntryDoesNotNeedALeadingOrTrailingNewline()
    {
        var addresses = SocketStuff.ParseIpMappings("office-pc", "", "OFFICE-PC 192.168.1.20");
        CollectionAssert.AreEqual(new[] { IPAddress.Parse("192.168.1.20") }, addresses);
    }

    [TestMethod]
    public void FirstManualEntryFollowsPolicyWithoutJoiningTheTwoLines()
    {
        var addresses = SocketStuff.ParseIpMappings("Studio", "STUDIO 2001:db8::1", "studio 192.0.2.5");
        CollectionAssert.AreEqual(new[] { IPAddress.Parse("2001:db8::1"), IPAddress.Parse("192.0.2.5") }, addresses);
    }

    [TestMethod]
    public void MixedLineEndingsKeepUniqueMatchingAddressesInSourceOrder()
    {
        var addresses = SocketStuff.ParseIpMappings("LAPTOP",
            "OTHER 192.0.2.1\r\nLAPTOP 2001:db8::2\nLAPTOP 192.0.2.3\r\n",
            "Laptop 2001:db8:0:0:0:0:0:2\nLAPTOP bad-ip\nLAPTOP\r\n\r\n  laptop   192.0.2.4\nLAPTOP 192.0.2.3");
        CollectionAssert.AreEqual(new[]
        {
            IPAddress.Parse("2001:db8::2"), IPAddress.Parse("192.0.2.3"), IPAddress.Parse("192.0.2.4"),
        }, addresses);
    }
}
