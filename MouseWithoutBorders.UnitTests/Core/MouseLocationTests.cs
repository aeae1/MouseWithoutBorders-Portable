// Licensed under the MIT license.
using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class MouseLocationTests
{
    private const ID Local = (ID)11;
    private const ID Remote = (ID)12;

    [TestMethod]
    public void DelayedLocalHelperCannotStealRemoteLanding()
    {
        var location = new MouseLocation();
        location.Publish(Local, new Point(23, 45));
        var helper = location.Current;

        var edge = new Point(1000, 1200);
        location.Publish(Remote, edge);
        Assert.IsFalse(location.TryTake(helper, Local, out _));
        Assert.IsFalse(location.TryTake(location.Current, Local, out _));
        Assert.IsTrue(location.TryTake(location.Current, Remote, out var landing));
        Assert.AreEqual(edge, landing);
        Assert.AreEqual(Remote, location.Current.Destination);
        Assert.IsNull(location.Current.Position);
    }

    [TestMethod]
    public void ReturnLocalSupersedesPendingRemoteShortcut()
    {
        var location = new MouseLocation();
        location.Publish(Remote, new Point(301280, 300800));
        var hook = location.Current;

        var local = new Point(299040, 300540);
        location.Publish(Local, local);
        Assert.IsFalse(location.TryTake(hook, Remote, out _));
        Assert.IsTrue(location.TryTake(location.Current, Local, out var landing));
        Assert.AreEqual(local, landing);
    }

    [TestMethod]
    public void ReturningToSameEdgeRequiresFreshRequestEvenAtIdenticalCoordinates()
    {
        var location = new MouseLocation();
        location.Publish(Remote, Point.Empty);
        var first = location.Current;
        location.Publish(Local, new Point(65535, 0));
        location.Publish(Remote, Point.Empty);

        Assert.IsFalse(location.TryTake(first, Remote, out _));
        Assert.IsTrue(location.TryTake(location.Current, Remote, out var landing));
        Assert.AreEqual(Point.Empty, landing);
    }

    [TestMethod]
    public void PeerRefreshPreservesLandingButChangingDestinationOrBroadcastingClearsIt()
    {
        var location = new MouseLocation();
        location.Publish(Remote, new Point(123, 456));
        var request = location.Current;
        location.Select(Remote);
        Assert.AreSame(request, location.Current);
        location.Select(Local);
        Assert.IsFalse(location.TryTake(request, Remote, out _));
        Assert.IsNull(location.Current.Position);

        location.Publish(Local, new Point(9, 10));
        location.Publish(ID.ALL);
        Assert.AreEqual(ID.ALL, location.Current.Destination);
        Assert.IsNull(location.Current.Position);
    }

    [TestMethod]
    public void OneSwitchCanOnlyBeClaimedOnce()
    {
        var location = new MouseLocation();
        location.Publish(Remote, new Point(1234, 5678));
        var request = location.Current;
        int winners = 0;
        Parallel.For(0, 64, i =>
        {
            if (location.TryTake(request, Remote, out _)) Interlocked.Increment(ref winners);
        });

        Assert.AreEqual(1, winners);
        Assert.IsFalse(location.TryTake(location.Current, Remote, out _));
    }
}
