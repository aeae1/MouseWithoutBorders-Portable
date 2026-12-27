// Licensed under the MIT license.
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Clipboard = MouseWithoutBorders.Core.Clipboard;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class ClipboardOrderTests
{
    // Check lock ownership at the actual boundaries instead of depending on
    // scheduler timing or changing the Windows clipboard.
    private static object Gate => typeof(Clipboard).GetField("copyGate",
        BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

    [TestMethod]
    public void FinalCheckWriteAndReceiptShareTheClaimGate()
    {
        object gate = Gate;
        var stages = new List<string>();
        void Stage(string name)
        {
            Assert.IsTrue(Monitor.IsEntered(gate), name);
            stages.Add(name);
        }
        Assert.IsTrue(Clipboard.TryCommitIncoming(
            () => { Stage("current"); return true; },
            () => Stage("write"), () => Stage("receipt")));
        CollectionAssert.AreEqual(new[] { "current", "write", "receipt" }, stages);
        Assert.IsFalse(Monitor.IsEntered(gate));
    }

    [TestMethod]
    public void BusyAttemptReleasesGateAndRetryRespectsNewSelection()
    {
        object gate = Gate;
        int checks = 0, writes = 0, receipts = 0, sequence = 1;
        bool Attempt() => Clipboard.TryCommitIncoming(
            () => { ++checks; return sequence == 1; },
            () => { if (++writes == 1) throw new ExternalException(); },
            () => ++receipts);

        Assert.ThrowsException<ExternalException>(() => Attempt());
        Assert.IsFalse(Monitor.IsEntered(gate));
        Assert.AreEqual(0, receipts);
        ++sequence;
        Assert.IsFalse(Attempt());
        Assert.AreEqual(2, checks);
        Assert.AreEqual(1, writes);
        Assert.AreEqual(0, receipts);
        Assert.IsFalse(Monitor.IsEntered(gate));
    }
}
