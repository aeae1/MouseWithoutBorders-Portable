// Licensed under the MIT license.
using System.Text.Json;
using Microsoft.PowerToys.Settings.UI.Library;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class ScreenEdgePreferenceTests
{
    [TestMethod]
    public void LoadHandlesNewOldIncompleteAndOutOfRangeDocuments()
    {
        var device = Guid.NewGuid();
        Assert.AreEqual(new EdgeOptions(0, false, 0x00CDB9), EdgeOptions.Load("", 0, device));
        Assert.AreEqual(1, EdgeOptions.Load("", 1, device).Level);
        Assert.AreEqual(3, EdgeOptions.Load("", 2, device).Level);
        Assert.AreEqual(EdgeOptions.Default, EdgeOptions.Load("", 3, device));
        foreach (string invalid in new[] { "{", "{}", "null", "[]",
            JsonSerializer.Serialize(EdgeOptions.Default with { Level = 4 }),
            JsonSerializer.Serialize(EdgeOptions.Default with { Rgb = -1 }),
            JsonSerializer.Serialize(EdgeOptions.Default with { ColorEdit = new(long.MaxValue, device) }) })
            Assert.AreEqual(EdgeOptions.Load("", 1, device), EdgeOptions.Load(invalid, 1, device));
    }

    [TestMethod]
    public void ExplicitNoneSurvivesLegacyUpgradeRestartAndWriteFailures()
    {
        string root = Directory.CreateTempSubdirectory("edge-prefs-").FullName;
        var file = Path.Combine(root, "MouseWithoutBorders.prefs.json");
        try
        {
            var state = SetupBook.Solo("office", "MyDesk78", Guid.NewGuid());
            var document = new MouseWithoutBordersSettings { AppMode = "Portable" };
            document.Properties.MachineMatrixString = state.Desk.Slots().ToList();
            document.Properties.SecurityKey.Value = state.Key;
            document.Properties.EdgeResistance = 2;
            PortableSettingsStore.Write(file, JsonSerializer.Serialize(document, SettingsUtils.SerializerOptions));
            var store = new MouseWithoutBorders.Class.Settings(new SettingsUtils(file), false);
            var prior = store.ReadEdges(state.Device);
            Assert.AreEqual(3, prior.Level);
            Assert.IsTrue(prior.Glow);
            store.SaveSetup(state, prior);
            var next = prior.Edit(state.Device, 50, level: 0, rgb: 0);
            Assert.IsFalse(next.Glow);
            store.SaveEdges(next);
            using (var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.ThrowsException<IOException>(() => store.SaveEdges(prior));
                Assert.ThrowsException<IOException>(() => store.SaveSetup(state, prior));
            }
            Assert.AreEqual(next, store.ReadEdges(state.Device));
            var restarted = new MouseWithoutBorders.Class.Settings(new SettingsUtils(file), false);
            Assert.AreEqual(next, restarted.ReadEdges(state.Device));
            Assert.AreEqual(state.Key, restarted.MyKey);
            Assert.AreEqual(store.PortableSetup, restarted.PortableSetup);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void ReplayOrderAndDuplicatesCannotChangeTheWinner()
    {
        var devices = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        var random = new Random(150);
        var edits = devices.Select(_ => EdgeOptions.Default).ToArray();
        var history = new List<EdgeOptions>();
        for (int i = 0; i < 1000; i++)
        {
            int n = random.Next(4);
            edits[n] = edits[n].Edit(devices[n], random.Next(1, 300),
                random.Next(4), random.Next(2) == 0, random.Next(0x1000000));
            history.Add(edits[n]);
        }
        var winner = edits.Aggregate((a, b) => a.Merge(b));
        for (int i = 0; i < 20; i++)
        {
            var actual = history.OrderBy(_ => random.Next()).Aggregate((a, b) => a.Merge(b));
            Assert.AreEqual(winner, actual);
            Assert.AreSame(actual, actual.Merge(winner));
        }
    }
}
