// Licensed under the MIT license.
using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.PowerToys.Settings.UI.Library;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class B1SetupTests
{
    private static readonly SetupView Solo = new("LOCAL-PC", "aB2cx9KpQm74", ["LOCAL-PC", "", "", ""],
        false, [], 0, false, false, [], [], null, "", "", false, false, "", false, 1, []);
    private static readonly SetupView Group = Solo with { Slots = ["LOCAL-PC", "net", "studio", ""] };

    [TestMethod]
    public void KeyDraftIsAdvisoryButRejectsInvalidInputAndNeverSilentlyTruncates()
    {
        var draft = new SetupDraft(Solo);
        Assert.IsFalse(draft.CanApply);
        foreach (string invalid in new[] { "", "    ", "a b c", "123\u0005", "12345678901234567890123" })
        {
            draft.Key = invalid;
            Assert.IsFalse(draft.CanApply);
            Assert.IsTrue(draft.Problem.Length > 0);
        }
        foreach (string weak in new[] { "abcd", "123456789012", "passWord123!", "abcaabcaabca", "xP$5" })
        {
            draft.Key = weak;
            Assert.IsTrue(draft.CanApply);
            Assert.IsTrue(draft.Advice.Length > 0);
        }
        draft.Key = "vxB6 239kV qOp";
        Assert.AreEqual("", draft.Advice);
        Assert.AreEqual("vxB6239kVqOp", draft.Edit().NewKey);
        Assert.AreEqual("aB2cx9KpQm74", draft.View.Key);
        draft.UndoKey();
        Assert.IsFalse(draft.Dirty);
        draft.Other = "local-pc";
        Assert.IsFalse(draft.CanApply);
        foreach (var invalid in new[] { "Bad,Name", "name.with..dots", "net/work", "192.168.1.2", new string('x', 33) })
        {
            draft.Other = invalid;
            Assert.IsFalse(draft.CanApply);
        }
        draft.Other = "studio";
        Assert.IsTrue(draft.CanApply);
        Assert.AreEqual("studio", draft.Edit().JoinName);
        Assert.AreEqual(Solo.Key, draft.Edit().NewKey);
    }

    [TestMethod]
    public void PendingLeaveDoesNotBlockRemovalButDoesProtectTheNewKey()
    {
        var draft = new SetupDraft(Group);
        draft.Removed.Add("net");
        draft.Refresh(Group with { Leaving = ["net"] });
        Assert.IsTrue(draft.CanApply);
        Assert.IsNull(draft.Edit().NewKey);
        draft.Key = "secret2";
        Assert.IsTrue(draft.CanApply);
        Assert.IsFalse(draft.Edit().Slots.Contains("net"));
        draft.Removed.Clear();
        Assert.IsFalse(draft.CanApply);
        StringAssert.Contains(draft.Problem, "net");
        draft.Refresh(Group with { Slots = ["LOCAL-PC", "", "studio", ""] });
        Assert.IsTrue(draft.CanApply);
        Assert.AreEqual("secret2", draft.Edit().NewKey);
        Assert.IsFalse(draft.Edit().Slots.Contains("net"));
    }

    [TestMethod]
    public void LeaveAnywaySurvivesRemoteRemovalAndNormalLeaveKeepsTheKey()
    {
        var local = new SetupDraft(Group);
        local.ToggleLeave();
        Assert.IsTrue(local.CanApply && local.Edit().Leave);
        Assert.IsFalse(local.Edit().ResetKey);
        local.ToggleLeave();
        local.Refresh(Group with { LockedBy = "net" });
        Assert.IsFalse(local.CanEdit);
        local.ToggleLeave();
        Assert.IsTrue(local.CanApply && local.Edit().ResetKey);
        local.Refresh(Solo);
        Assert.IsTrue(local.CanApply && local.Edit().ResetKey);
        CollectionAssert.AreEqual(Solo.Slots, local.Edit().Slots);
        local.ToggleLeave();
        Assert.IsFalse(local.Dirty);
    }

    [TestMethod]
    public void ConcurrentDeparturePreservesDraftOrderAndRemovesStaleNames()
    {
        var draft = new SetupDraft(Group) { Slots = ["studio", "", "net", "LOCAL-PC"], TwoRows = true };
        draft.Removed.Add("net");
        draft.Refresh(Group with { Slots = ["LOCAL-PC", "", "studio", ""], Revision = 2 });
        CollectionAssert.AreEqual(new[] { "studio", "", "", "LOCAL-PC" }, draft.Edit().Slots);
        Assert.AreEqual(0, draft.Removed.Count);
        Assert.IsTrue(draft.CanApply && draft.Edit().TwoRows);
        draft.Reset(draft.View);
        Assert.IsFalse(draft.Dirty);
        Assert.IsFalse(draft.TwoRows);
    }

    // Deliberately omit the live network timer and global input handlers.
    private sealed class OfflineWindow : FrmMatrix
    {
        protected override void OnShown(EventArgs e) { }
        internal T Find<T>(string name) where T : Control => (T)Controls.Find(name, true).Single();
    }

    private static void Preview(OfflineWindow window, string name)
    {
        if (Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS") is not string dir || dir.Length == 0) return;
        Application.DoEvents();
        using var bitmap = new Bitmap(window.Width, window.Height);
        window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        bitmap.Save(Path.Combine(dir, "pairing-" + name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
    }

    private static void WithWindow(SetupView initial, Action<OfflineWindow> run)
    {
        var original = Setting.Values;
        string oldName = Common.MachineName;
        var folder = Directory.CreateTempSubdirectory("mwb-setup-");
        try
        {
            var path = Path.Combine(folder.FullName, "prefs.json");
            var document = new MouseWithoutBordersSettings();
            document.Properties.SecurityKey.Value = initial.Key;
            document.Properties.MachineMatrixString = initial.Slots.ToList();
            PortableSettingsStore.Write(path, JsonSerializer.Serialize(document, SettingsUtils.SerializerOptions));
            Common.MachineName = initial.Name;
            Setting.Values = new MouseWithoutBorders.Class.Settings(new SettingsUtils(path), false);
            Setting.Values.Username = "ui-test";
            using var form = new OfflineWindow();
            form.Show();
            Application.DoEvents();
            run(form);
            Assert.AreEqual(initial.Key, PortableSettingsStore.Read(path).Properties.SecurityKey.Value);
            CollectionAssert.AreEqual(initial.Slots, Setting.Values.MachineLayout);
        }
        finally
        {
            Common.MachineName = oldName;
            Setting.Values = original;
            folder.Delete(true);
        }
    }

    [STATestMethod]
    public void SoloFormStagesManualKeyAndNeverStartsVisible()
    {
        WithWindow(Solo, form =>
        {
            var key = form.Find<TextBox>("textBoxEnc");
            Preview(form, "solo");
            var apply = form.Find<Button>("buttonOK");
            Assert.IsFalse(key.Visible);
            Assert.AreNotEqual('\0', key.PasswordChar);
            Assert.AreEqual("LOCAL-PC", form.Find<Label>("localName").Text);
            Assert.AreEqual("Make this PC visible", form.Find<Button>("visibilityAction").Text);
            Assert.AreEqual("Find PCs", form.Find<Button>("find").Text);
            Assert.IsFalse(apply.Enabled);
            form.Find<Button>("manualSetup").PerformClick();
            Assert.IsTrue(key.Visible);
            key.Text = "a b c";
            Assert.IsFalse(apply.Enabled);
            StringAssert.Contains(form.Find<Label>("keyStatus").Text, "at least 4");
            key.Text = "1234";
            Preview(form, "custom");
            Assert.IsTrue(apply.Enabled);
            StringAssert.Contains(form.Find<Label>("keyStatus").Text, "Easy to guess");
            Assert.IsFalse(form.Find<Button>("find").Enabled);
            form.Find<Button>("buttonNewKey").PerformClick();
            Assert.AreEqual(12, key.TextLength);
            Assert.AreEqual(Solo.Key, Setting.Values.MyKey);
            form.Find<Button>("undoKey").PerformClick();
            Assert.AreEqual(Solo.Key, key.Text);
            Assert.IsFalse(apply.Enabled);
            form.Find<TextBox>("setupPeer").Text = "net";
            Assert.IsTrue(apply.Enabled);
            Assert.IsFalse(form.Find<Button>("buttonNewKey").Visible);
            form.Find<Button>("manualSetup").PerformClick();
            Assert.IsFalse(key.Visible);
            form.Find<Button>("undoKey").PerformClick();
            Assert.IsFalse(apply.Enabled);
            var mappings = form.Find<TextBox>("textBoxMachineName2IP");
            mappings.Text = "NET 192.168.1.9";
            Assert.IsTrue(apply.Enabled);
            apply.PerformClick();
            Assert.AreEqual(mappings.Text, Setting.Values.Name2IP);
            Assert.IsFalse(apply.Enabled);
        });
    }

    [STATestMethod]
    public void GroupLocksStageEmergencyLeaveWithUndoAfterRemoval()
    {
        WithWindow(Group, form =>
        {
            Button Button(string name) => form.Find<Button>(name);
            Assert.AreEqual("Leave group", Button("tileAction0").Text);
            Assert.AreEqual(Button("tileAction1").ForeColor, Button("tileAction0").ForeColor);
            Button("tileAction1").PerformClick();
            Assert.IsTrue(Button("buttonOK").Enabled);
            form.Setup.Refresh(Group with { Leaving = ["net"] });
            Assert.IsTrue(Button("buttonOK").Enabled);
            Button("undoChanges").PerformClick();
            form.Setup.Refresh(Group with { LockedBy = "net" });
            Preview(form, "locked");
            Assert.IsFalse(Button("tileAction1").Enabled);
            Assert.IsFalse(Button("tileAction0").Enabled);
            Assert.IsFalse(form.Find<CheckBox>("checkBoxTwoRow").Enabled);
            Button("leaveAnyway").PerformClick();
            Assert.IsTrue(Button("buttonOK").Enabled);
            Assert.IsTrue(form.Setup.Draft.Edit().ResetKey);
            form.Setup.Refresh(Solo);
            Assert.IsTrue(form.Setup.Draft.Edit().ResetKey);
            Assert.IsTrue(Button("buttonOK").Enabled);
            Button("tileAction0").PerformClick();
            Assert.IsFalse(Button("buttonOK").Enabled);
            Assert.IsFalse(Button("tileAction0").Visible);
        });
    }

    [STATestMethod]
    public void CompareRetainsSiblingsAndUsesAnExplicitSecondConfirmation()
    {
        WithWindow(Group, form =>
        {
            long until = Environment.TickCount64 + 120_000;
            form.Setup.Refresh(Group with { VisibleUntil = until });
            StringAssert.Contains(form.Find<Label>("visibility").Text, "Visible for ");
            Assert.AreEqual("Hide this PC", form.Find<Button>("visibilityAction").Text);
            var results = Group with
            {
                ShowResults = true,
                AlreadyIncluded = ["net"],
                Results = [new("laptop", Guid.NewGuid(), until, false, false), new("work", Guid.NewGuid(), until, true, false)],
            };
            form.Setup.Refresh(results);
            Preview(form, "found");
            Assert.IsFalse(form.Find<Label>("visibility").Visible);
            StringAssert.Contains(form.Find<Label>("included").Text, "net");
            StringAssert.Contains(form.Find<Label>("groupHelp").Text, "Leave group");
            Assert.IsTrue(form.Find<Button>("result0Choose").Enabled);
            var comparing = results with
            {
                Busy = true, Comparison = new("laptop", "012345", until, false, "Pairing gives laptop the group key."),
                Results = [results.Results[1]],
            };
            form.Setup.Refresh(comparing);
            Preview(form, "comparison");
            Assert.AreEqual("012 345", form.Find<Label>("compareDigits").Text);
            Assert.IsTrue(form.Find<Button>("confirm").Enabled);
            Assert.IsTrue(form.Find<Button>("reject").Enabled);
            Assert.AreEqual("work", form.Find<Label>("result0Name").Text);
            Assert.IsFalse(form.Find<Button>("result0Choose").Visible);
            Assert.IsFalse(form.Find<Button>("buttonOK").Enabled);
            form.Setup.Refresh(comparing with { Comparison = comparing.Comparison with { Confirmed = true } });
            Assert.IsFalse(form.Find<Button>("confirm").Visible);
            Assert.AreEqual("Cancel", form.Find<Button>("reject").Text);
            form.Setup.Refresh(results with { Results = [] });
            Assert.AreEqual("Already included in your layout", form.Find<Label>("resultsTitle").Text);
            form.Setup.Refresh(Group with { Slots = ["LOCAL-PC", "net", "studio", "laptop"] });
            Assert.IsFalse(form.Find<Button>("visibilityAction").Enabled);
            Assert.IsTrue(form.Find<Button>("find").Enabled);
        });
    }
}
