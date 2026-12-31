// Licensed under the MIT license.
using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class EdgeLiveTests
{
    private const ID Here = (ID)17, There = (ID)22;

    [TestMethod]
    [DataRow(2, 1)]
    [DataRow(3, 2)]
    public void RemoteArrivalReleaseAndStationaryRepressFollowOnlyTheController(int mode, int required)
    {
        var saved = Setting.Values;
        var refresh = EdgeMotion.Refresh;
        var observe = EdgeMotion.Observe;
        string dir = Directory.CreateTempSubdirectory("edge-hold-").FullName;
        try
        {
            string prefs = Path.Combine(dir, "prefs.json");
            PortableApplication.SaveInitialSettings(prefs, PortableApplication.AppModePortable);
            Setting.Values = new MouseWithoutBorders.Class.Settings(
                new Microsoft.PowerToys.Settings.UI.Library.SettingsUtils(prefs), false);
            Setting.Values.PauseInstantSaving = true;
            Setting.Values.MachineId = (int)Here;
            Setting.Values.EasyMouse = mode;
            using var socket = new TcpSk(true, null, SocketStatus.Connected, "Lab") { MachineId = (uint)There };
            var link = new LiteLink(null, socket, new PacketWindow(), 0);
            var remote = new EdgeMotion(new Point(99, 250), true, 10) { Controller = There };
            var mailbox = new EdgeMailbox();
            var cursor = remote.Position;
            var look = EdgeLook.Default with { Enabled = true };
            var bounds = new MyRectangle { Left = 0, Right = 1100, Top = 0, Bottom = 650 };
            var hover = new EdgeHover(() => cursor, (sample, style, _) =>
                sample.Eligible([link]) ? sample.Project(bounds, EdgeMotion.Sides.Left, style.Approach) : null);
            void Send(MOUSEDATA data, ID src = There, ID dest = Here)
            {
                var frame = new DATA { Type = PackageType.Hi, Md = data, Src = src, Des = dest };
                link.Control(new DATA(frame.Bytes));
            }
            EdgeCue? Drain(long now)
            {
                mailbox.Drain(new EdgeMailbox.Entry[4], out var sample);
                Assert.IsTrue(mailbox.SleepIfEmpty());
                return hover.Update(sample, look, now);
            }
            Send(EdgeAccess.Announcement, src: Here);
            Send(EdgeAccess.Announcement, dest: ID.ALL);
            Assert.IsFalse(link.EdgeKeysCapable);
            Send(EdgeAccess.Snapshot(mode, required));
            Assert.IsFalse(remote.Eligible([link]));
            Send(EdgeAccess.Announcement);
            Assert.IsTrue(link.EdgeKeysCapable);
            Send(EdgeAccess.Snapshot(mode, required));
            Assert.IsFalse((remote with { Controller = (ID)23 }).Eligible([link]));
            Assert.IsTrue(mailbox.Observe(remote));
            Assert.IsNotNull(Drain(10), "Modifier held before crossing");
            Send(EdgeAccess.Snapshot(mode, 0));
            Assert.IsTrue(mailbox.Recheck(There, 20));
            Assert.IsNull(Drain(20), "Release with no pointer motion");
            Assert.IsFalse(mailbox.Recheck(ID.NONE, 21));
            Assert.IsFalse(mailbox.Recheck((ID)23, 22));
            Send(EdgeAccess.Snapshot(mode, 3 - required));
            mailbox.Recheck(There, 25);
            Assert.IsNull(Drain(25), "Other modifier");
            Send(EdgeAccess.Snapshot(mode, required));
            mailbox.Recheck(There, 30);
            Assert.IsNotNull(Drain(30), "Re-press on a stationary desktop");
            cursor.X += 20;
            mailbox.Recheck(There, 40);
            Assert.IsNull(Drain(40), "A warp must not revive the old hint");
            mailbox.Observe(default);
            Assert.IsNull(Drain(50));
            Assert.IsFalse(mailbox.Recheck(ID.ALL, 60));
        }
        finally
        {
            EdgeMotion.Refresh = refresh;
            EdgeMotion.Observe = observe;
            Setting.Values = saved;
            Directory.Delete(dir, true);
        }
    }
}
