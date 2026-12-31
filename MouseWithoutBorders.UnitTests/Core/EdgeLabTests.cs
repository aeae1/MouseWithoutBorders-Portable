// Licensed under the MIT license.
using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class EdgeLabTests
{
    private static readonly MyRectangle Desktop = new() { Left = -1600, Top = -900, Right = 1920, Bottom = 1080 };
    private const ID Here = (ID)1, There = (ID)2, Other = (ID)3;
    private static readonly string[] Paths = ["local", "remote", "relative"];
    private static readonly (int X, int Y)[] Directions = [(-1, 0), (1, 0), (0, -1), (0, 1)];
    private EdgeProfile saved = null!;
    private EdgeLook savedLook = null!;

    [TestInitialize]
    public void Begin()
    {
        saved = EdgeLab.Current;
        savedLook = EdgeLook.Current;
        EdgeLab.Clear();
    }

    [TestCleanup]
    public void End()
    {
        EdgeLab.Current = saved;
        EdgeLook.Current = savedLook;
        EdgeLab.Clear();
    }

    // Same physical movement, two representations. The local hook receives a proposed
    // position, while a remote cursor can be clipped and has a separate signed delta.
    private sealed class Pointer(string path = "local", int dx = 1, int dy = 0)
    {
        private EdgePush push;

        public bool Move(long ms, int outward, int along = 0, ID to = There, int stable = 0)
        {
            int x = dx == 0 ? along : dx < 0 ? Desktop.Left : Desktop.Right - 1;
            int y = dy == 0 ? along : dy < 0 ? Desktop.Top : Desktop.Bottom - 1;
            var delta = new Point(dx * outward, dy * outward);
            if (path == "local" || to == ID.NONE)
            {
                x += delta.X;
                y += delta.Y;
            }
            return push.Allow(EdgeLab.Current, stable, Here, to, Desktop, x, y,
                path == "local" ? null : delta, ms, path);
        }

        public string? ExitSide => push.ExitSide;
        public void Back(long ms, int px) => Assert.IsFalse(Move(ms, -px, to: ID.NONE));
        public void Cancel() => push.Cancel();
    }

    [TestMethod]
    public void OriginalReproducesStableIncludingNoneAndFastFlicks()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Original);
        foreach (string path in Paths)
        {
            var p = new Pointer(path);
            // Fixed 1.4.9 expectations, independent of the new implementation.
            Assert.IsTrue(p.Move(0, 0, stable: 0));
            Assert.IsFalse(p.Move(1, 500, stable: 1));
            Assert.IsFalse(p.Move(2, 7, stable: 1));
            Assert.IsTrue(p.Move(2, 1, stable: 1));
            Assert.IsFalse(p.Move(10, 500, stable: 2));
            Assert.IsTrue(p.Move(18, 24, stable: 2));
            Assert.IsFalse(p.Move(20, 500, stable: 2));
            Assert.IsFalse(p.Move(21, 23, stable: 2));
            Assert.IsFalse(p.Move(202, 1, stable: 2), "181 ms without outward motion starts over.");
            Assert.IsFalse(p.Move(203, 23, stable: 2));
            Assert.IsTrue(p.Move(383, 1, stable: 2), "Exactly 180 ms retains the original credit.");
            Assert.IsFalse(p.Move(400, 500, stable: 2));
            Assert.IsFalse(p.Move(402, 23, stable: 2));
            Assert.IsFalse(p.Move(403, 1, stable: 1), "Changing the original strength cancels a push.");
            Assert.IsTrue(p.Move(404, 0, stable: 0));
        }
    }

    [TestMethod]
    public void DistanceCountsOnlyOutwardMotionAfterContactEvenOnADiagonal()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Distance);
        foreach (string path in Paths)
        foreach (var (dx, dy) in Directions)
        {
            var p = new Pointer(path, dx, dy);
            Assert.IsFalse(p.Move(0, 1000));
            Assert.IsFalse(p.Move(2, 99, 140));
            Assert.IsFalse(p.Move(8, 0, -150));
            Assert.IsTrue(p.Move(9, 1, -160));
            Assert.IsFalse(p.Move(10, 1000), "A completed push must not carry into a second crossing.");
        }
    }

    [TestMethod]
    public void FourThousandPixelPushKeepsOneMillisecondGapsButResetsAfterTwo()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Distance) with { Pixels = 4000, ResetMs = 1 };
        foreach (string path in Paths)
        {
            var p = new Pointer(path);
            Assert.IsFalse(p.Move(0, 4000));
            Assert.IsFalse(p.Move(1, 3999));
            var pending = EdgeLab.Read(2)[0];
            Assert.IsTrue(pending.Active);
            Assert.AreEqual(4000, pending.Goal);
            Assert.AreEqual(1, pending.ResetMs);
            Assert.AreEqual(99, pending.Progress);
            Assert.IsFalse(p.Move(3, 1), $"A 2 ms gap must discard the previous 3999 pixels on {path}.");
            var restarted = EdgeLab.Read(3);
            Assert.AreEqual(pending.Id, restarted[1].Id);
            Assert.AreEqual("Timed out", restarted[1].Reason);
            Assert.AreEqual(0, restarted[0].Distance);
            Assert.IsFalse(p.Move(4, 3999));
            Assert.IsTrue(p.Move(5, 1), $"Exactly 1 ms must retain pressure on {path}.");
            Assert.AreEqual(4000, EdgeLab.Read(5)[0].Distance);
        }
    }

    [TestMethod]
    public void GradualFirmSustainsOneMillisecondReportsAtMaximumDistance()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Firm) with { Pixels = 4000, DurationMs = 120, ResetMs = 1 };
        foreach (string path in Paths)
        {
            var p = new Pointer(path);
            Assert.IsFalse(p.Move(0, 4000));
            for (int ms = 1; ms < 120; ms++)
                Assert.IsFalse(p.Move(ms, 100), $"Gradual pressure opened early at {ms} ms on {path}.");
            Assert.AreEqual(99, EdgeLab.Read(119)[0].Progress);
            Assert.IsTrue(p.Move(120, 100), $"Sustained 1 ms reports should reach the 120 ms cap on {path}.");
            var done = EdgeLab.Read(120)[0];
            Assert.AreEqual(120, done.Reports);
            Assert.AreEqual(100, done.Progress);
        }
    }

    [TestMethod]
    public void TwinNeedsDistanceAndTimeAndAnOutwardReport()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Twin);
        foreach (string path in Paths)
        {
            var p = new Pointer(path);
            Assert.IsFalse(p.Move(0, 120));
            Assert.IsFalse(p.Move(50, 119));
            Assert.IsFalse(p.Move(150, 0, 50));
            Assert.IsTrue(p.Move(151, 1));
            Assert.IsFalse(p.Move(200, 1000));
            Assert.IsFalse(p.Move(349, 500));
            Assert.IsFalse(p.Move(360, 0));
            Assert.IsTrue(p.Move(365, 2));
        }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public void NoneIsImmediateRegardlessOfLegacyResistanceOrGlow(int legacy)
    {
        foreach (bool glow in new[] { false, true })
        {
            EdgeLab.ApplySettings(0, glow, 0x00CDB9);
            Assert.AreEqual(EdgeLab.Startup, EdgeLab.Current);
            Assert.AreEqual(0, EdgeLab.SelectedPreset);
            Assert.AreEqual(glow, EdgeLook.Current.Enabled);
            foreach (string path in Paths)
            foreach (var (dx, dy) in Directions)
            {
                var p = new Pointer(path, dx, dy);
                Assert.IsFalse(p.Move(0, 0, to: ID.NONE, stable: legacy));
                Assert.IsFalse(p.Move(1, 0, to: Here, stable: legacy));
                Assert.IsTrue(p.Move(2, 0, stable: legacy));
                Assert.AreEqual(dx < 0 ? "Left" : dx > 0 ? "Right" : dy < 0 ? "Top" : "Bottom", p.ExitSide);
                Assert.IsTrue(p.Move(3, 4000, stable: legacy));
            }
            Assert.AreEqual(0, EdgeLab.Read().Length);
        }
    }

    [TestMethod]
    public void ReplaysAndGlowEditsRetainPressureButChangingStrengthClearsIt()
    {
        EdgeLab.ApplySettings(1, true, 0x00CDB9);
        int epoch = EdgeLab.Epoch;
        var p = new Pointer();
        Assert.IsFalse(p.Move(0, 0));
        Assert.IsFalse(p.Move(10, 699));
        EdgeLab.ApplySettings(1, true, 0x002345);
        Assert.AreEqual(Color.FromArgb(0, 35, 69), EdgeLook.Current.Color);
        EdgeLab.ApplySettings(1, false, 0x002345);
        var applied = EdgeLook.Current;
        Assert.IsFalse(applied.Enabled);
        EdgeLab.ApplySettings(1, false, 0x002345);
        Assert.AreSame(applied, EdgeLook.Current);
        Assert.AreEqual(epoch, EdgeLab.Epoch);
        Assert.IsTrue(p.Move(11, 1));
        Assert.IsFalse(p.Move(20, 0));
        Assert.IsFalse(p.Move(30, 699));
        EdgeLab.ApplySettings(2, false, 0x002345);
        Assert.AreNotEqual(epoch, EdgeLab.Epoch);
        Assert.IsFalse(p.Move(40, 2000));
        Assert.IsFalse(p.Move(50, 1299));
        Assert.IsTrue(p.Move(51, 1));
    }

    [TestMethod]
    public void InvalidSettingsCannotChangeEitherSnapshot()
    {
        EdgeLab.ApplySettings(1, true, 0x123456);
        var look = EdgeLook.Current;
        int epoch = EdgeLab.Epoch;
        foreach (var (level, rgb) in new[] { (-1, 0), (4, 0), (0, -1), (3, 0x1000000) })
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => EdgeLab.ApplySettings(level, false, rgb));
        Assert.AreSame(look, EdgeLook.Current);
        Assert.AreEqual(epoch, EdgeLab.Epoch);
    }

    [TestMethod]
    public void ThreePresetsDifferOnlyInOutwardDistanceAndResetAfterFiftyMilliseconds()
    {
        CollectionAssert.AreEqual(new[] { "None", "Light", "Medium", "Strong" }, EdgeLab.PresetNames);
        Assert.AreEqual(new EdgeProfile(EdgeMode.None, 0, 0, 0), EdgeLab.Startup);
        EdgeMode[] modes = [EdgeMode.Light, EdgeMode.Firm, EdgeMode.Heavy];
        int[] distances = [700, 1300, 2000];
        for (int index = 0; index < modes.Length; ++index)
        {
            EdgeLab.ApplySettings(index + 1, true, 0x00CDB9);
            int distance = distances[index];
            Assert.AreEqual(new EdgeProfile(modes[index], distance, 10, 50), EdgeLab.Current);
            Assert.AreEqual(index + 1, EdgeLab.SelectedPreset);
            foreach (string path in Paths)
            foreach (var (dx, dy) in Directions)
            {
                var p = new Pointer(path, dx, dy);
                Assert.IsFalse(p.Move(0, 4000), "A fast first contact never counts.");
                Assert.IsFalse(p.Move(10, distance - 1));
                Assert.IsTrue(p.Move(60, 1), "Exactly 50 ms retains the push.");
                Assert.IsFalse(p.Move(70, 4000));
                Assert.IsFalse(p.Move(80, distance - 1));
                Assert.IsFalse(p.Move(131, 1), "A gap of 51 ms must start over.");
                Assert.AreEqual(0, EdgeLab.Read(131)[0].Progress);
                Assert.IsFalse(p.Move(140, 4000), "A 9 ms push is too short.");
                Assert.AreEqual(90, EdgeLab.Read(140)[0].Progress);
                Assert.IsTrue(p.Move(141, distance / 10));
            }
        }
    }

    [TestMethod]
    [DataRow(700, 10)]
    [DataRow(1300, 10)]
    [DataRow(2000, 10)]
    [DataRow(16, 60)]
    [DataRow(32, 120)]
    [DataRow(48, 180)]
    [DataRow(1250, 63)]
    [DataRow(1510, 10)]
    [DataRow(80, 1000)]
    public void GradualPresetsStayDistinctEvenAtHighSpeed(int pixels, int duration)
    {
        // Keep previous tunings in the timing sweep alongside all three new defaults.
        EdgeMode mode = pixels switch
        {
            700 or 16 => EdgeMode.Light, 1300 or 32 => EdgeMode.Firm, 80 => EdgeMode.Wall, _ => EdgeMode.Heavy,
        };
        EdgeLab.Current = EdgeProfile.Default(mode) with { Pixels = pixels, DurationMs = duration };
        Assert.AreEqual(pixels, EdgeLab.Current.Pixels);
        Assert.AreEqual(duration, EdgeLab.Current.DurationMs);
        foreach (string path in Paths)
        foreach (var (dx, dy) in Directions)
        foreach (int interval in new[] { 1, 8, 16 })
        {
            var p = new Pointer(path, dx, dy);
            Assert.IsFalse(p.Move(0, 800));
            int ms = interval;
            for (; ms < duration; ms += interval)
                Assert.IsFalse(p.Move(ms, Math.Max(120, pixels), ms / 2), $"{mode} opened early after {ms} ms at {interval} ms/report on {path}.");
            Assert.IsTrue(p.Move(ms, Math.Max(120, pixels), ms / 2), $"{mode} failed at {ms} ms on {path}.");
        }
    }

    [TestMethod]
    public void FirmCannotBankAnEarlyFlickOrAccumulateWhileResting()
    {
        EdgeLab.Current = new EdgeProfile(EdgeMode.Firm, 32, 120, 90);
        foreach (string path in Paths)
        {
            var p = new Pointer(path);
            Assert.IsFalse(p.Move(0, 900));
            for (int i = 0; i < 30; i++)
                Assert.IsFalse(p.Move(1, 500));
            Assert.IsFalse(p.Move(60, 1));
            Assert.IsFalse(p.Move(120, 1), "Early excess must be discarded, even with no timeout.");
            Assert.IsFalse(p.Move(150, 0, 50));
            Assert.IsFalse(p.Move(180, 0, 60));
            Assert.IsFalse(p.Move(270, 500), "A push after a pause starts fresh.");
            Assert.IsFalse(p.Move(275, 500));
        }
    }

    [TestMethod]
    public void GradualPushCannotUseStationaryTimeToSkipResistance()
    {
        EdgeLab.Current = new EdgeProfile(EdgeMode.Light, 16, 60, 90);
        foreach (string path in Paths)
        {
            var p = new Pointer(path);
            Assert.IsFalse(p.Move(0, 500));
            Assert.IsFalse(p.Move(50, 0, 80));
            Assert.IsFalse(p.Move(75, 500), "A single report after a rest cannot complete a 60 ms push.");
            Assert.IsFalse(p.Move(76, 500), "A back-to-back report cannot redeem unused time.");
            Assert.IsFalse(p.Move(77, 500));
        }
    }

    [TestMethod]
    public void SkyAllowsSpacedPushesButDiscardsEarlyExcess()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Sky);
        Assert.AreEqual(80, EdgeLab.Current.Pixels);
        Assert.AreEqual(180, EdgeLab.Current.DurationMs);
        Assert.AreEqual(300, EdgeLab.Current.ResetMs);
        foreach (string path in Paths)
        foreach (var (dx, dy) in Directions)
        {
            var p = new Pointer(path, dx, dy);
            Assert.IsFalse(p.Move(0, 500));
            Assert.IsFalse(p.Move(100, 40, 50));
            Assert.AreEqual(50, EdgeLab.Read(100)[0].Progress);
            Assert.IsTrue(p.Move(200, 40, 100));

            Assert.IsFalse(p.Move(210, 500));
            Assert.IsFalse(p.Move(222, 500));
            Assert.IsFalse(p.Move(410, 1), "A large early flick and a late nudge cannot finish a Sky push.");
            Assert.IsFalse(p.Move(420, 0, 25));
            Assert.IsFalse(p.Move(730, 500), "An expired attempt cannot contribute to the next push.");
            Assert.IsFalse(p.Move(900, 100));
            Assert.IsTrue(p.Move(910, 5));
        }
    }

    [TestMethod]
    public void FirmNeedsActualTravelAfterTheMinimumTime()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Firm);
        foreach (string path in Paths)
        {
            var p = new Pointer(path);
            Assert.IsFalse(p.Move(0, 900));
            for (int ms = 20; ms <= 180; ms += 20) Assert.IsFalse(p.Move(ms, 140, ms));
            Assert.IsFalse(p.Move(190, 39));
            Assert.IsTrue(p.Move(200, 1));
        }
    }

    [TestMethod]
    public void DoubleTapRequiresRetreatAndReturnToTheSameEdgeWithinTheWindow()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.DoubleTap);
        foreach (string path in Paths)
        foreach (var (dx, dy) in Directions)
        {
            var p = new Pointer(path, dx, dy);
            Assert.IsFalse(p.Move(0, 90));
            Assert.IsFalse(p.Move(20, 200, 12));
            p.Back(40, 11);
            Assert.IsFalse(p.Move(60, 8), "Edge jitter must not switch computers.");
            p.Back(130, 18);
            Assert.IsTrue(p.Move(210, 1));
            Assert.IsFalse(p.Move(230, 50));
            p.Back(260, 15);
            Assert.IsFalse(p.Move(300, 1, to: Other));
            p.Back(340, 20);
            Assert.IsFalse(p.Move(710, 1, to: Other), "The second contact arrived too late.");
        }
    }

    [TestMethod]
    public void AnInterruptedDragOrNewTargetMustStartFromZero()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Distance) with { Pixels = 40, ResetMs = 60 };
        foreach (string path in Paths)
        {
            var p = new Pointer(path);
            Assert.IsFalse(p.Move(0, 100));
            Assert.IsFalse(p.Move(5, 39));
            p.Cancel(); // Button, wheel, or routing change.
            Assert.IsFalse(p.Move(6, 50));
            Assert.IsFalse(p.Move(9, 39));
            p.Back(12, 10);
            Assert.IsFalse(p.Move(13, 70));
            Assert.IsFalse(p.Move(20, 39));
            Assert.IsFalse(p.Move(22, 60, to: Other));
            Assert.IsFalse(p.Move(25, 39, to: Other));
            Assert.IsFalse(p.Move(26, 40, to: ID.NONE));
            Assert.IsFalse(p.Move(27, 45, to: Other));
            Assert.IsFalse(p.Move(32, 39, to: Other));
            Assert.IsFalse(p.Move(100, 45, to: Other));
            Assert.IsFalse(p.Move(110, 39, to: Other));
            Assert.IsTrue(p.Move(115, 1, to: Other));
        }
    }

    [TestMethod]
    public void ChangingDistanceOrPresetWhilePushingDiscardsProgress()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Distance);
        var p = new Pointer();
        Assert.IsFalse(p.Move(0, 1));
        Assert.IsFalse(p.Move(10, 92));
        EdgeLab.Current = EdgeLab.Current with { Pixels = 25 };
        Assert.IsFalse(p.Move(11, 50));
        Assert.IsFalse(p.Move(12, 24));
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Light);
        Assert.IsFalse(p.Move(13, 200));
        Assert.IsFalse(p.Move(14, 200));
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Original);
        Assert.IsTrue(p.Move(15, 1, stable: 0));
    }

    [TestMethod]
    public void RepeatedShortArcsCannotCombineIntoASwitch()
    {
        // Each arc hits the same boundary at a different height, moves diagonally
        // past it and backs off within 40 ms. No timeouts between arcs.
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Light);
        foreach (string path in Paths)
        {
            var p = new Pointer(path);
            for (int arc = 0; arc < 10; ++arc)
            {
                int start = arc * 48;
                for (int step = 0; step <= 9; ++step)
                {
                    double angle = Math.PI * step / 9;
                    int along = arc * 25 - (int)Math.Round(64 * Math.Cos(angle));
                    int outward = (int)Math.Round(50 * Math.Sin(angle));
                    Assert.IsFalse(p.Move(start + step * 4, outward, along));
                }
                p.Back(start + 40, 3);
            }
            Assert.IsFalse(p.Move(480, 100));
            for (int i = 1; i <= 5; ++i) Assert.IsFalse(p.Move(480 + 10 * i, 139, i));
            Assert.IsTrue(p.Move(540, 5, 6));
        }
    }

    [TestMethod]
    public void ANewSideOrSourceMustNotBorrowPressureFromAnotherAttempt()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Distance);
        var first = new PacketWindow();
        var second = new PacketWindow();
        bool Step(PacketWindow peer, ID from, int x, int y, int dx, int dy, long ms) =>
            peer.RelativePush.Allow(EdgeLab.Current, 0, from, There, Desktop, x, y, new Point(dx, dy), ms, "relative");

        Assert.IsFalse(Step(first, Here, -1600, 0, -1, 0, 0));
        Assert.IsFalse(Step(first, Here, -1600, 1, -99, 1, 1));
        Assert.IsFalse(Step(second, Other, -1600, 0, -1, 0, 2));
        Assert.IsFalse(Step(second, Other, -1600, 1, -2, 1, 3));
        Assert.IsFalse(Step(first, Here, 0, -900, 0, -100, 4));
        Assert.IsFalse(Step(first, Here, 1, -900, 1, -99, 5));
        Assert.IsTrue(Step(first, Here, 2, -900, 1, -1, 6));
        Assert.IsTrue(Step(second, Other, -1600, 4, -98, 3, 7));
    }

    [TestMethod]
    public void ClearingAnActiveGestureCannotRepopulateHistoryWithItsStaleProgress()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Distance);
        var p = new Pointer();
        Assert.IsFalse(p.Move(0, 1));
        Assert.IsFalse(p.Move(2, 99));
        var active = EdgeLab.Read(2).Single();
        EdgeLab.Clear();
        Assert.IsFalse(p.Move(3, 1));
        Assert.AreNotEqual(active.Id, EdgeLab.Read(3).Single().Id);
        Assert.IsFalse(p.Move(4, 99));
        Assert.IsTrue(p.Move(5, 1));
    }

    [TestMethod]
    public void ReadingsShowProgressThenOneCompletedRecordPerAttempt()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Firm);
        var p = new Pointer("relative");
        Assert.IsFalse(p.Move(10, 50));
        for (int ms = 20; ms <= 70; ms += 10) Assert.IsFalse(p.Move(ms, 100));
        var live = EdgeLab.Read(70).Single();
        Assert.IsTrue(live.Active && !live.Allowed);
        Assert.AreEqual(EdgeMode.Firm, live.Mode);
        Assert.AreEqual(1300, live.Goal);
        Assert.AreEqual(60, live.ElapsedMs);
        Assert.IsTrue(live.Progress is > 0 and <= 50);
        Assert.IsTrue(live.Reports > 0 && live.Distance == 600);
        Assert.IsFalse(string.IsNullOrWhiteSpace(live.Side));
        Assert.IsFalse(string.IsNullOrWhiteSpace(live.Path));
        for (int ms = 80; ms < 130; ms += 10) Assert.IsFalse(p.Move(ms, 120));
        Assert.IsTrue(p.Move(130, 100));
        var done = EdgeLab.Read(130).Single();
        Assert.AreEqual(live.Id, done.Id);
        Assert.IsTrue(done.Allowed && !done.Active);
        Assert.AreEqual(100, done.Progress);
        Assert.IsFalse(string.IsNullOrWhiteSpace(done.Reason));
        Assert.IsFalse(p.Move(150, 10));
        var stopped = EdgeLab.Read(500);
        Assert.AreEqual(2, stopped.Length);
        Assert.IsFalse(stopped[0].Allowed || stopped[0].Active);
        Assert.IsFalse(string.IsNullOrWhiteSpace(stopped[0].Reason));
        Assert.AreEqual(done.Id, stopped[1].Id);
        EdgeLab.Clear();
        Assert.AreEqual(0, EdgeLab.Read(501).Length);
    }

    [TestMethod]
    public void LateClicksDoNotReplaceTimeoutsAndCancelledDragsLosePartialPressure()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Distance);
        var peer = new PacketWindow();
        bool Move(long ms, int dx) => peer.RelativePush.Allow(EdgeLab.Current, 0, Here, There, Desktop,
            Desktop.Right - 1, 10, new Point(dx, 0), ms, "relative");
        Assert.IsFalse(Move(0, 1));
        Assert.IsFalse(Move(10, 99));
        peer.RelativePush.Cancel("Drag cancelled", 11);
        Assert.AreEqual("Drag cancelled", EdgeLab.Read(11).Single().Reason);
        Assert.IsFalse(Move(12, 10));
        Assert.IsFalse(Move(13, 10));
        Assert.AreEqual("Timed out", EdgeLab.Read(500)[0].Reason);
        peer.RelativePush.Cancel("Button or wheel", 501);
        Assert.AreEqual("Timed out", EdgeLab.Read(502)[0].Reason);
    }

    [TestMethod]
    public void HistoryStaysBoundedAndNewestFirstAcrossRepeatedCrossings()
    {
        EdgeLab.Current = EdgeProfile.Default(EdgeMode.Original);
        var p = new Pointer();
        for (int i = 0; i < 100; ++i)
            Assert.IsTrue(p.Move(i, 10));
        var recent = EdgeLab.Read(100);
        Assert.IsTrue(recent.Length is > 0 and <= 32);
        Assert.IsTrue(recent.All(r => !r.Active && r.Allowed));
        for (int i = 1; i < recent.Length; i++) Assert.IsTrue(recent[i - 1].Id > recent[i].Id);
    }
}
