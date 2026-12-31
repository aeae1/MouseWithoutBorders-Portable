// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class EdgeAccessTests
{
    private const int Always = (int)EasyMouseOption.Enable, Ctrl = (int)EasyMouseOption.Ctrl, Shift = (int)EasyMouseOption.Shift;
    private static readonly Guid A = new("00000001-0000-0000-0000-000000000000");
    private static readonly Guid B = new("00000002-0000-0000-0000-000000000000");
    private static readonly int[] Modes = [Always, Ctrl, Shift];

    private static bool Matches(int mode, int keys) =>
        mode == Always || (mode == Ctrl && keys is 1 or 3) || (mode == Shift && keys is 2 or 3);

    private static MOUSEDATA RoundTrip(MOUSEDATA data) =>
        new DATA(new DATA { Type = PackageType.Hi, Md = data }.Bytes).Md;

    private static MOUSEDATA Keys(int sequence, int mode, int keys) =>
        new() { dwFlags = EdgeAccess.KeysTag, X = keys, Y = mode, WheelDelta = sequence };

    [TestMethod]
    public void RemoteGlowAndRelativePressureRequireBothPCsRulesDuringAnEdit()
    {
        foreach (int controller in Modes)
        foreach (int desktop in Modes)
        for (int keys = 0; keys <= 3; keys++)
        {
            var peer = new PeerEdgeKeys();
            var data = RoundTrip(EdgeAccess.Snapshot(controller, keys));
            Assert.IsTrue(peer.Update(new object(), data, 10));
            bool expected = Matches(controller, keys) && Matches(desktop, keys);
            string detail = $"controller={controller}, desktop={desktop}, keys={keys}";
            Assert.AreEqual(Matches(controller, keys), EdgeAccess.Allows(controller, keys), detail);
            Assert.AreEqual(expected, peer.Allows(desktop, 11), detail);
            Assert.AreEqual(expected, peer.Allows(desktop, 11, relative: true), detail);
        }
        Assert.IsFalse(EdgeAccess.Allows(0, 3));
        Assert.IsFalse(EdgeAccess.Allows(4, 3));
    }

    [TestMethod]
    public void HoldingReleasingAndChangingModifierWithoutMovingUpdatesTheGate()
    {
        var peer = new PeerEdgeKeys();
        var stream = new object();
        Assert.IsTrue(peer.Update(stream, Keys(1, Ctrl, 1), 10));
        Assert.IsTrue(peer.Allows(Ctrl, 10));
        Assert.IsTrue(peer.Update(stream, Keys(2, Ctrl, 0), 15));
        Assert.IsFalse(peer.Allows(Ctrl, 16));
        Assert.IsTrue(peer.Update(stream, Keys(3, Ctrl, 2), 20));
        Assert.IsFalse(peer.Allows(Ctrl, 21));
        Assert.IsTrue(peer.Update(stream, Keys(4, Shift, 2), 25));
        Assert.IsTrue(peer.Allows(Shift, 26));
        Assert.IsTrue(peer.Update(stream, Keys(5, Shift, 0), 30));
        Assert.IsFalse(peer.Allows(Shift, 31));
    }

    [TestMethod]
    public void OnlyFreshHeartbeatsExtendAStationaryHoldWithoutAnotherRepaint()
    {
        var peer = new PeerEdgeKeys();
        var stream = new object();
        Assert.IsTrue(peer.Allows(Always, 10));
        Assert.IsFalse(peer.Allows(Ctrl, 10));
        Assert.IsTrue(peer.Allows(Shift, 10, relative: true), "Legacy peers must be able to request a return.");
        Assert.IsTrue(peer.Update(stream, Keys(1, Shift, 2), 100));
        Assert.IsFalse(peer.Update(stream, Keys(2, Shift, 2), 1100));
        Assert.IsFalse(peer.Update(stream, Keys(2, Shift, 2), 2800));
        Assert.IsTrue(peer.Allows(Shift, 2899));
        Assert.IsFalse(peer.Allows(Shift, 2900));
        Assert.IsTrue(peer.Allows(Always, 2900));
        Assert.IsTrue(peer.Allows(Shift, 2900, relative: true));
        Assert.IsTrue(peer.Update(stream, Keys(3, Shift, 2), 2901), "An expired hold needs a fresh wake.");
    }

    [TestMethod]
    public void SwitchingRoutesAndSequenceWrapCannotRestoreReleasedKeys()
    {
        var peer = new PeerEdgeKeys();
        var first = new object();
        var second = new object();
        Assert.IsTrue(peer.Update(first, Keys(int.MaxValue, Ctrl, 1), 1));
        Assert.IsFalse(peer.Update(second, Keys(int.MinValue, Ctrl, 1), 2));
        Assert.IsFalse(peer.Clear(first), "The old link may close after the replacement has taken over.");
        Assert.IsTrue(peer.Allows(Ctrl, 3));
        Assert.IsTrue(peer.Update(second, Keys(int.MinValue + 1, Ctrl, 0), 4));
        Assert.IsFalse(peer.Update(first, Keys(int.MaxValue, Ctrl, 1), 5));
        Assert.IsFalse(peer.Allows(Ctrl, 6));
        Assert.IsTrue(peer.Update(second, Keys(int.MinValue + 2, Ctrl, 1), 7));
        Assert.IsTrue(peer.Clear(second));
        Assert.IsFalse(peer.Clear(second));
        Assert.IsFalse(peer.Update(first, Keys(int.MinValue + 2, Ctrl, 1), 8));
        Assert.IsFalse(peer.Allows(Ctrl, 9));
        Assert.IsTrue(peer.Update(first, Keys(int.MinValue + 3, Ctrl, 1), 10));
        Assert.IsTrue(peer.Allows(Ctrl, 11));
    }

    [TestMethod]
    public void BadKeyReportsCannotReplaceAValidHoldOrAdvanceTheSequence()
    {
        var peer = new PeerEdgeKeys();
        var stream = new object();
        Assert.IsTrue(peer.Update(stream, Keys(1, Ctrl, 1), 0));
        Assert.IsFalse(peer.Update(null!, Keys(2, Ctrl, 0), 5));
        foreach (var bad in new[]
        {
            EdgeAccess.Announcement, Keys(2, 0, 0), Keys(2, 4, 0), Keys(2, Shift, -1), Keys(2, Shift, 4),
            new MOUSEDATA { dwFlags = EdgeAccess.EditTag, X = 2, Y = Shift, WheelDelta = 2 },
        })
            Assert.IsFalse(peer.Update(stream, RoundTrip(bad), 10));
        Assert.IsTrue(peer.Allows(Ctrl, 11));
        Assert.IsTrue(peer.Update(stream, Keys(2, Ctrl, 0), 12));
        Assert.IsFalse(peer.Allows(Ctrl, 13));
    }

    private static EdgeOptions Mode(int mode, long ticks, Guid author) =>
        EdgeOptions.Default with { Activation = mode, ActivationEdit = new EdgeVersion(ticks, author) };

    private static EdgeNotice? Read(EdgeOptions edit, EdgeOptions saved, EdgeNotice? prior = null, long now = 100) =>
        EdgeNotice.Read(RoundTrip(EdgeAccess.Notice(edit)), edit.ActivationEdit.Author, saved, prior!, now);

    [TestMethod]
    public void ANoticeCanTightenButNeverRelaxTheSavedRuleAndExpiresWithoutASave()
    {
        // Exercise a negative low word of the timestamp in a real Hi frame.
        const long ticks = 0x01234567_FEDCBA98L;
        foreach (int local in Modes)
        foreach (int requested in Modes)
        {
            var saved = Mode(local, ticks - 1, A);
            var edit = Mode(requested, ticks, B);
            var notice = Read(edit, saved);
            Assert.IsNotNull(notice);
            Assert.AreEqual(edit.ActivationEdit, notice.Version);
            for (int keys = 0; keys <= 3; keys++)
            {
                bool allowed = EdgeAccess.Allows(saved.Activation, keys);
                Assert.AreEqual(Matches(local, keys) && Matches(requested, keys),
                    allowed && notice.Permits(saved, keys, 2099));
                Assert.IsTrue(notice.Permits(saved, keys, 2100), "A missed settings exchange cannot trap the pointer.");
                Assert.IsTrue(notice.Permits(edit, keys, 101), "The durable setting has taken over.");
                Assert.IsTrue(notice.Permits(Mode(Always, ticks + 1, A), keys, 101));
            }
        }
    }

    [TestMethod]
    public void RapidCtrlShiftAndAlwaysEditsSupersedeOnlyEarlierRestrictions()
    {
        var saved = EdgeOptions.Default;
        var ctrl = Mode(Ctrl, 100, A);
        var shift = Mode(Shift, 101, A);
        var always = Mode(Always, 102, A);
        var first = Read(ctrl, saved);
        Assert.IsNotNull(first);
        Assert.IsFalse(first.Permits(saved, 0, 101));
        var second = Read(shift, saved, first, 102);
        Assert.IsNotNull(second);
        Assert.IsFalse(second.Permits(saved, 1, 103));
        Assert.IsTrue(second.Permits(saved, 2, 103));
        Assert.IsNull(Read(ctrl, saved, second, 104));
        Assert.IsNull(Read(shift, saved, second, 105), "A duplicate cannot refresh the notice.");
        var final = Read(always, saved, second, 106);
        Assert.IsNotNull(final);
        Assert.IsTrue(final.Permits(saved, 0, 107));
        Assert.IsNull(Read(shift, saved, final, 108));
        Assert.IsNull(Read(ctrl, always));
        Assert.IsNull(Read(always, always));
        Assert.IsNotNull(Read(Mode(Ctrl, 103, A), always, final, 109));
    }

    [TestMethod]
    public void EqualTimestampNoticesFollowTheSameOrderingAsSavedPreferences()
    {
        var saved = Mode(Ctrl, 101, A);
        foreach (var edit in new[] { Mode(Always, 101, A), Mode(Shift, 101, A), Mode(Always, 101, B), Mode(Shift, 100, B) })
        {
            var merged = saved.Merge(edit);
            bool wins = merged.ActivationEdit == edit.ActivationEdit && merged.Activation == edit.Activation;
            Assert.AreEqual(wins, Read(edit, saved) != null);
            var previous = Read(saved, EdgeOptions.Default);
            Assert.IsNotNull(previous);
            Assert.AreEqual(wins, Read(edit, EdgeOptions.Default, previous) != null);
        }
    }

    [TestMethod]
    public void InvalidModeNoticesNeverEstablishARestriction()
    {
        var saved = EdgeOptions.Default;
        foreach (var bad in new[]
        {
            Mode(Ctrl, 1, Guid.Empty), Mode(Ctrl, 0, A), Mode(Shift, -1, B),
            Mode(0, 100, A), Mode(4, 100, B), Mode(Ctrl, DateTime.UtcNow.AddDays(2).Ticks, A),
            Mode(Ctrl, DateTime.MaxValue.Ticks, A),
        })
            Assert.IsNull(Read(bad, saved));
        Assert.IsNull(EdgeNotice.Read(EdgeAccess.Snapshot(Shift, 2), A, saved, null!, 1));
    }
}
