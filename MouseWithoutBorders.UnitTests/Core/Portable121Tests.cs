// Licensed under the MIT license.
using System.Net;
using System.Reflection;
using Microsoft.PowerToys.Settings.UI.Library;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class Portable121Tests
{
    [TestMethod]
    public void PacingChargesBytesAndIsolatesSlowPeers()
    {
        const int full = 65536;
        var budget = new TransferPacing.Budget();
        Assert.AreEqual(0, budget.Reserve("slow", 100, full, 0));
        Assert.AreEqual(100, budget.Reserve("SLOW", 100, full, 0));
        Assert.AreEqual(0, budget.Reserve("fast", 4, full / 2, 0));
        Assert.AreEqual(2, budget.Reserve("FAST", 4, full / 2, 0));
        Assert.AreEqual(4, budget.Reserve("fast", 4, full, 0));
        Assert.AreEqual(0, budget.ReserveShared(full / 2, 0));
        Assert.AreEqual(2, budget.ReserveShared(full, 0));
        Assert.AreEqual(6, budget.ReserveShared(full / 2, 0));
        Assert.AreEqual(0, budget.Reserve("slow", 4, full, 255));
        Assert.AreEqual(50, budget.Reserve("slow", 4, full, 255));
        Assert.AreEqual(0, budget.Reserve("slow", 4, full, 2200));
        Assert.AreEqual(4, budget.Reserve("slow", 4, full, 2200));
    }

    [TestMethod]
    public void CheckEachAddressAgainstActualInterfacePrefixes()
    {
        static bool Matches(string a, string b, int bits) => SocketStuff.OnPrefix(IPAddress.Parse(a), IPAddress.Parse(b), bits);
        Assert.IsFalse(Matches("192.168.2.1", "192.168.1.100", 24));
        Assert.IsTrue(Matches("192.168.2.1", "192.168.1.100", 22));
        Assert.IsFalse(Matches("192.168.1.132", "192.168.1.100", 25));
        Assert.IsTrue(Matches("::ffff:10.2.2.1", "10.2.2.3", 24));
        Assert.IsTrue(Matches("2001:db8::a", "2001:db8::b", 64));
        Assert.IsFalse(Matches("2001:db8:1::a", "2001:db8::b", 64));
        Assert.IsFalse(Matches("fe80::a%2", "fe80::b%3", 64));
        Assert.IsFalse(Matches("10.1.1.1", "10.1.1.2", 32));
    }

    [TestMethod]
    public void TransientDnsFailuresExpireAndCanBeInvalidated()
    {
        var ip = IPAddress.Parse("192.0.2.32");
        SocketStuff.AddBadIP("work", ip, 1234);
        Assert.IsTrue(SocketStuff.IsBadIP("WORK", ip, 1235));
        Assert.IsFalse(SocketStuff.IsBadIP("WORK", IPAddress.Loopback, 1235));
        Assert.IsFalse(SocketStuff.IsBadIP("work", ip, 16234));
        SocketStuff.AddBadIP("work", ip, 18000);
        SocketStuff.ClearBadIPs();
        Assert.IsFalse(SocketStuff.IsBadIP("work", ip, 18001));
    }

    [TestMethod]
    public void LongSourcesKeepTheLeafWithoutChangingClipboardFraming()
    {
        foreach (var name in new[] { "text", "image", "example.txt", "圖紙.pdf" })
        {
            string path = @"D:\" + string.Concat(Enumerable.Repeat(@"longer path\", 55)) + name;
            var encoded = TransferHeader.EncodeFile(31, path);
            Assert.AreEqual(1024, encoded.Length);
            var header = TransferHeader.Parse(encoded);
            Assert.AreEqual(31L, header.Length);
            Assert.IsFalse(header.IsClipboard);
            Assert.AreEqual(name, Path.GetFileName(header.Name));
        }
        Assert.AreEqual(@"C:\file.txt", TransferHeader.Parse(TransferHeader.EncodeFile(0, @"C:\file.txt")).Name);
    }

    [TestMethod]
    public void InputReadsDoNotWaitForStorageAndFailedEditsStayUnpublished()
    {
        string folder = Directory.CreateTempSubdirectory("mwb-flags-").FullName;
        try
        {
            string path = Path.Combine(folder, "prefs.json");
            PortableApplication.SaveInitialSettings(path, PortableApplication.AppModePortable);
            var settings = new MouseWithoutBorders.Class.Settings(new SettingsUtils(path), false);
            settings.PauseInstantSaving = true;
            settings.MoveMouseRelatively = true;
            settings.EasyMouse = 2;
            settings.DrawMouse = false;
            var gate = (System.Threading.Lock)typeof(MouseWithoutBorders.Class.Settings)
                .GetField("_loadingSettingsLock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(settings)!;
            using var held = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            var blocked = Task.Factory.StartNew(() =>
            {
                lock (gate) { held.Set(); release.Wait(TimeSpan.FromSeconds(5)); }
            }, TaskCreationOptions.LongRunning);
            try
            {
                Assert.IsTrue(held.Wait(TimeSpan.FromSeconds(3)));
                Assert.IsTrue(settings.MoveMouseRelatively);
                Assert.AreEqual(2, settings.EasyMouse);
                Assert.IsFalse(settings.DrawMouse);
                Assert.IsFalse(settings.EmergencyReturnEnabled);
                Assert.IsTrue(settings.LiteUdp);
                Assert.IsFalse(blocked.IsCompleted);
            }
            finally { release.Set(); blocked.GetAwaiter().GetResult(); }
            using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.ThrowsException<IOException>(() => settings.SetEmergencyReturnEnabled(true));
            Assert.IsFalse(settings.EmergencyReturnEnabled);
        }
        finally { Directory.Delete(folder, true); }
    }
}
