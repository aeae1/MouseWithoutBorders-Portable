// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class TransferClockTests
{
    [TestMethod]
    public void RelativeDeadlinesRoundUpAndStayBounded()
    {
        Assert.AreEqual(-1L, TransferClock.RelativeTicks(0.000001));
        Assert.AreEqual(-2L, TransferClock.RelativeTicks(0.000101));
        Assert.AreEqual(-6250L, TransferClock.RelativeTicks(0.625));
        Assert.AreEqual(-312500L, TransferClock.RelativeTicks(31.25));
        Assert.AreEqual(-TimeSpan.TicksPerSecond, TransferClock.RelativeTicks(double.MaxValue));
    }

    [TestMethod]
    public void InvalidAndExpiredDeadlinesNeverStartAnUnboundedWait()
    {
        using var clock = new TransferClock();
        foreach (double due in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.MaxValue })
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => clock.WaitUntil(due, default));
        clock.WaitUntil(ProbeHistory.Clock - 1, default);
        var canceled = new CancellationToken(true);
        var error = Assert.ThrowsException<OperationCanceledException>(() => clock.WaitUntil(0, canceled));
        Assert.AreEqual(canceled, error.CancellationToken);
        clock.Dispose();
        Assert.IsFalse(clock.HighResolution);
        Assert.ThrowsException<ObjectDisposedException>(() => clock.WaitUntil(0, default));
    }

    [TestMethod, Timeout(15000)]
    public void RepeatedWaitsReachAbsoluteDeadlinesWithEitherTimer()
    {
        foreach (bool high in new[] { false, true })
        {
            using var clock = new TransferClock(high);
            if (!high) Assert.IsFalse(clock.HighResolution);
            using var cancel = new CancellationTokenSource();
            foreach (double delay in new[] { 1.25, 0.125, 15.625, 2.2 })
            {
                double due = ProbeHistory.Clock + delay;
                clock.WaitUntil(due, cancel.Token);
                Assert.IsTrue(ProbeHistory.Clock >= due);
            }
            // Cancellation should win over a distant deadline. A canceled
            // timer must not satisfy the next wait on this same worker.
            cancel.CancelAfter(20);
            var error = Assert.ThrowsException<OperationCanceledException>(() =>
                clock.WaitUntil(ProbeHistory.Clock + 60000, cancel.Token));
            Assert.AreEqual(cancel.Token, error.CancellationToken);
            double next = ProbeHistory.Clock + 2.5;
            clock.WaitUntil(next, CancellationToken.None);
            Assert.IsTrue(ProbeHistory.Clock >= next);
        }
    }

    [TestMethod, Timeout(15000)]
    public async Task ConcurrentDisposeReleasesWaitingWorker()
    {
        using var clock = new TransferClock();
        using var start = new ManualResetEventSlim();
        var worker = Task.Run(() =>
        {
            start.Set();
            Assert.ThrowsException<ObjectDisposedException>(() => clock.WaitUntil(ProbeHistory.Clock + 60000, default));
        });
        Assert.IsTrue(start.Wait(5000));
        clock.Dispose();
        await worker.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(clock.HighResolution);
    }
}
