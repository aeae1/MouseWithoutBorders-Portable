// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class TransferLabTests
{
    [TestMethod]
    public void InvitationMustMatchCurrentWindowsAndKnownPlan()
    {
        var hello = new TransferMessage { Op = TransferLab.HelloOp, Protocol = 2, Offer = 888,
            Id = "777", Offset = 333, Action = "Quick" };
        bool Accepted() => TransferLab.Valid(hello, 888, 777);
        Assert.IsTrue(Accepted());
        Assert.IsFalse(TransferLab.Valid(hello, 777, 888));
        Assert.IsFalse(TransferLab.Valid(hello, 888, 776));
        Assert.IsFalse(TransferLab.Valid(hello, 889, 777));
        Assert.IsFalse(TransferLab.Valid(hello, 0, 0));
        hello.Action = "Full";
        Assert.IsTrue(Accepted());
        hello.Action = "Custom";
        Assert.IsFalse(Accepted());
        hello.Action = "Quick";
        hello.Offset = 0;
        Assert.IsFalse(Accepted());
        hello.Offset = (long)int.MaxValue + 1;
        Assert.IsFalse(Accepted());
        hello.Offset = 1;
        hello.Protocol = 1;
        Assert.IsFalse(Accepted());
        hello.Protocol = 2;
        hello.Op = "Hello";
        Assert.IsFalse(Accepted());
    }

    [TestMethod]
    public void ClosedTesterRejectsEvenAWelFormedInvitation()
    {
        using var input = new MemoryStream();
        using var output = new MemoryStream();
        TransferLab.Detach();
        TransferLab.Accept("other", new TransferMessage { Op = TransferLab.HelloOp, Protocol = 2,
            Offer = 888, Id = "777", Offset = 333, Action = "Full" }, input, output, null);
        output.Position = 0;
        Assert.AreEqual("Denied", TransferWire.Read(output).Op);
        Assert.IsFalse(TransferLab.View().Running);
        Assert.IsFalse(TransferLab.View().CanStart);
    }
}
