// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using Work = MouseWithoutBorders.Core.ReconnectSchedule.Work;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class ReconnectScheduleTests
{
    [TestMethod]
    public void PeriodicRetryWaitsOneSecondAndOnlySpendsOneAttempt()
    {
        var schedule = new ReconnectSchedule();
        var owner = new object();
        int signal = 9;
        bool connected = false;
        Work Tick(long now, bool periodic = false) => schedule.Poll(ref signal, owner, now, periodic, () => connected);

        Assert.AreEqual(Work.None, Tick(0));
        Assert.AreEqual(Work.None, Tick(100, periodic: true));
        Assert.AreEqual(Work.None, Tick(1099));
        Assert.AreEqual(9, signal);
        Assert.AreEqual(Work.Reopen, Tick(1100));
        Assert.AreEqual(8, signal);
        Assert.AreEqual(Work.None, Tick(2200));
        connected = true;
        Assert.AreEqual(Work.None, Tick(30100, periodic: true));
        Assert.AreEqual(0, signal);
    }

    [TestMethod]
    public void RecoveryOrOwnerChangeDuringDelayPreventsReopen()
    {
        var schedule = new ReconnectSchedule();
        var owner = new object();
        int signal = 10;
        Assert.AreEqual(Work.None, schedule.Poll(ref signal, owner, 0, false, () => false));
        Assert.AreEqual(Work.None, schedule.Poll(ref signal, owner, 1000, false, () => true));
        Assert.AreEqual(9, signal);

        signal = 10;
        Assert.AreEqual(Work.None, schedule.Poll(ref signal, owner, 2000, false, () => false));
        owner = new object();
        Assert.AreEqual(Work.None, schedule.Poll(ref signal, owner, 3000, false, () => false));
        Assert.AreEqual(Work.None, schedule.Poll(ref signal, owner, 4000, false, () => false));
    }

    [TestMethod]
    public void SocketResetRefreshesClientsEvenWithOnePeerConnected()
    {
        var schedule = new ReconnectSchedule();
        var owner = new object();
        int signal = InitAndCleanup.REOPEN_WHEN_WSAECONNRESET;
        Work Tick(long now) => schedule.Poll(ref signal, owner, now, false, () => true);
        Assert.AreEqual(Work.None, Tick(0));
        Assert.AreEqual(Work.None, Tick(999));
        Assert.AreEqual(Work.RefreshClients, Tick(1000));
        Assert.AreEqual(0, signal);
        Assert.AreEqual(Work.None, Tick(2000));
    }

    [TestMethod]
    public void DesktopAndNetworkChangesCancelPendingWorkAndPreserveNewHotkey()
    {
        var schedule = new ReconnectSchedule();
        var owner = new object();
        int signal = InitAndCleanup.REOPEN_WHEN_WSAECONNRESET;
        Work Tick(long now) => schedule.Poll(ref signal, owner, now, false, () => false);

        Assert.AreEqual(Work.None, Tick(0));
        schedule.Cancel(ref signal);
        Assert.AreEqual(0, signal);
        Assert.AreEqual(Work.None, Tick(1500));

        signal = 10;
        Assert.AreEqual(Work.None, Tick(2000));
        signal = 0;
        Assert.AreEqual(Work.None, Tick(3000));
        signal = 10;
        Assert.AreEqual(Work.None, Tick(4000));
        signal = InitAndCleanup.REOPEN_WHEN_HOTKEY;
        Assert.AreEqual(Work.Hotkey, Tick(4200));
        Assert.AreEqual(0, signal);
        Assert.AreEqual(Work.None, Tick(5000));
    }

    [TestMethod]
    public void BusyPeerKeepsEightAttemptsAndDoesNotDelayAnotherPeer()
    {
        var retries = new PeerRetries();
        retries.Lost("Laptop", 0);
        retries.Lost("Studio", 0);
        CollectionAssert.AreEqual(new[] { "Studio" }, retries.Due(1500, name => name != "Laptop"));
        retries.Forget("Studio");
        for (int i = 1; i <= 10; i++) Assert.AreEqual(0, retries.Due(i * 61000, _ => false).Length);
        for (int i = 11; i <= 18; i++) Assert.AreEqual(1, retries.Due(i * 61000, _ => true).Length);
        Assert.AreEqual(0, retries.Due(19 * 61000).Length);
    }

    [TestMethod]
    public void LosingPeerAgainDuringSocketCheckPreservesFreshDelay()
    {
        var retries = new PeerRetries();
        retries.Lost("Laptop", 0);
        var due = retries.Due(1500, name =>
        {
            retries.Forget(name);
            retries.Lost(name, 1500);
            return true;
        });
        Assert.AreEqual(0, due.Length);
        Assert.AreEqual(0, retries.Due(2499).Length);
        Assert.AreEqual(1, retries.Due(3000).Length);
    }
}
