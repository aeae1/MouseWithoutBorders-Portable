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
            JsonSerializer.Serialize(EdgeOptions.Default with { Activation = 0 }),
            JsonSerializer.Serialize(EdgeOptions.Default with { Activation = 4 }),
            JsonSerializer.Serialize(EdgeOptions.Default with { WrapEdit = new(1, Guid.Empty) }),
            JsonSerializer.Serialize(EdgeOptions.Default with { CornersEdit = new(-1, device) }),
            JsonSerializer.Serialize(new { Level = 2, Glow = true, Rgb = 1, Activation = 2, Wrap = true }),
            JsonSerializer.Serialize(EdgeOptions.Default with { ColorEdit = new(long.MaxValue, device) }) })
            Assert.AreEqual(EdgeOptions.Load("", 1, device), EdgeOptions.Load(invalid, 1, device));
    }

    [TestMethod]
    [DataRow(0, 1)]
    [DataRow(1, 1)]
    [DataRow(2, 2)]
    [DataRow(3, 3)]
    public void LegacyRoutingIsImportedOnceWithoutRestampingExistingEdits(int legacyMode, int expected)
    {
        var device = Guid.NewGuid();
        var old = EdgeOptions.Default.Edit(device, 90, level: 2, rgb: 0).Edit(device, 91, glow: false);
        // Exact fields supplied by 1.5.0 in its prefs file or an older pairing proposal.
        string json = JsonSerializer.Serialize(new
        {
            old.Level, old.Glow, old.Rgb, old.ResistanceEdit, old.GlowEdit, old.ColorEdit,
        });
        Assert.AreEqual(old, JsonSerializer.Deserialize<EdgeOptions>(json));
        var migrated = EdgeOptions.Load(json, 2, device, legacyMode, wrap: true, corners: true);
        var first = new EdgeVersion(1, device);
        Assert.AreEqual(old with
        {
            Activation = expected, ActivationEdit = expected == 1 ? default : first,
            Wrap = true, Corners = true, WrapEdit = first, CornersEdit = first,
        }, migrated);
        var earlier = EdgeOptions.Load("", 2, device, legacyMode, wrap: true, corners: true);
        Assert.AreEqual(3, earlier.Level);
        Assert.AreEqual(expected, earlier.Activation);
        Assert.IsTrue(earlier.Wrap && earlier.Corners);
        // Stale copies of the previous options cannot revive them on restart.
        var off = migrated.Edit(device, 200, activation: 1, wrap: false, corners: false);
        Assert.AreEqual(off, EdgeOptions.Load(JsonSerializer.Serialize(off), 2, device, 3, true, true));
        Assert.AreEqual(EdgeOptions.Default, EdgeOptions.Load(JsonSerializer.Serialize(EdgeOptions.Default), 2, device, 3, true, true));
    }

    [TestMethod]
    public void NewFieldsRejectInvalidUpdatesAndIgnoreClockRollback()
    {
        var device = Guid.NewGuid();
        var baseline = EdgeOptions.Default.Edit(device, 100, activation: 2, wrap: true, corners: true);
        Assert.AreSame(baseline, baseline.Edit(device, 200, activation: 2, wrap: true, corners: true));
        var later = baseline.Edit(device, 50, activation: 3, wrap: false);
        Assert.AreEqual(new EdgeVersion(101, device), later.ActivationEdit);
        Assert.AreEqual(new EdgeVersion(101, device), later.WrapEdit);
        Assert.AreEqual(baseline.CornersEdit, later.CornersEdit);
        Assert.AreEqual(later, later.Merge(baseline));
        foreach (int mode in new[] { -1, 0, 4, int.MaxValue })
        {
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => baseline.Edit(device, 200, activation: mode));
            Assert.ThrowsException<InvalidDataException>(() => baseline.Merge(later with { Activation = mode }));
        }
        var future = new EdgeVersion(DateTime.UtcNow.AddDays(2).Ticks, device);
        foreach (var suspect in new[]
        {
            later with { ActivationEdit = future },
            later with { WrapEdit = future },
            later with { CornersEdit = future },
        })
        {
            Assert.IsFalse(suspect.Acceptable());
            Assert.AreEqual(suspect, EdgeOptions.Load(JsonSerializer.Serialize(suspect), 0, device));
        }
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
    [DataRow(0, 1)]
    [DataRow(2, 2)]
    [DataRow(3, 3)]
    public void InputUsesOnlyCommittedEdgesIncludingDuringMigrationAndPairing(int legacy, int expected)
    {
        string root = Directory.CreateTempSubdirectory("edge-input-").FullName;
        string path = Path.Combine(root, "MouseWithoutBorders.prefs.json");
        try
        {
            var state = SetupBook.Solo("office", "MyDesk78", Guid.NewGuid());
            var doc = new MouseWithoutBordersSettings { AppMode = "Portable" };
            doc.Properties.SecurityKey.Value = state.Key;
            doc.Properties.MachineMatrixString = state.Desk.Slots().ToList();
            doc.Properties.EasyMouse.Value = legacy;
            doc.Properties.WrapMouse = true;
            doc.Properties.BlockMouseAtScreenCorners = false;
            doc.Properties.ScreenEdges = JsonSerializer.Serialize(new { Level = 1, Glow = true, Rgb = 7 });
            PortableSettingsStore.Write(path, JsonSerializer.Serialize(doc, SettingsUtils.SerializerOptions));
            var settings = new MouseWithoutBorders.Class.Settings(new SettingsUtils(path), false);
            Assert.AreEqual(expected, settings.EasyMouse);
            var original = settings.ReadEdges(state.Device);
            Assert.AreEqual(expected, original.Activation);
            Assert.IsTrue(original.Wrap && !original.Corners && original.Glow && original.Level == 1 && original.Rgb == 7);

            var joined = original.Edit(state.Device, 100, activation: 3, wrap: false, corners: true);
            settings.SaveSetup(state, joined);
            Assert.IsTrue(settings.EasyMouse == 3 && !settings.MatrixCircle && settings.BlockMouseAtCorners);
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.ThrowsException<IOException>(() => settings.SaveEdges(original));
                Assert.ThrowsException<IOException>(() => settings.SaveSetup(state, original));
                Assert.IsTrue(settings.EasyMouse == 3 && !settings.MatrixCircle && settings.BlockMouseAtCorners);
            }
            Assert.AreEqual(joined, settings.ReadEdges(state.Device));
            var changed = joined.Edit(state.Device, 200, activation: 2, wrap: true, corners: false);
            settings.SaveEdges(changed);
            Assert.IsTrue(settings.EasyMouse == 2 && settings.MatrixCircle && !settings.BlockMouseAtCorners);
            Assert.ThrowsException<ArgumentException>(() => settings.SaveEdges(changed with { Activation = 0 }));
            var reopened = new MouseWithoutBorders.Class.Settings(new SettingsUtils(path), false);
            Assert.IsTrue(reopened.EasyMouse == 2 && reopened.MatrixCircle && !reopened.BlockMouseAtCorners);
            Assert.AreEqual(changed, reopened.ReadEdges(state.Device));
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
                random.Next(4), random.Next(2) == 0, random.Next(0x1000000),
                random.Next(1, 4), random.Next(2) == 0, random.Next(2) == 0);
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
