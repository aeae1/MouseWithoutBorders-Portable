// Licensed under the MIT license.
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class CursorTrayTests
{
    [STATestMethod]
    public void EveryChoiceSelectsExactlyOneModeAndSurvivesMenuRecreation()
    {
        CursorMode[] modes = [CursorMode.Standard, CursorMode.Early, CursorMode.Edge4,
            CursorMode.Edge16, CursorMode.Freeze, CursorMode.Hybrid];
        var original = CursorTrial.Mode;
        try
        {
            using var menu = FrmScreen.CursorTestMenu();
            var choices = menu.DropDownItems.OfType<ToolStripMenuItem>().ToArray();
            Assert.AreEqual(modes.Length, choices.Length);
            Assert.IsTrue(menu.DropDown.ShowItemToolTips);
            for (int i = 0; i < choices.Length; i++)
            {
                var item = choices[i];
                Assert.IsTrue(item.Text!.StartsWith($"{(char)('A' + i)} · ", StringComparison.Ordinal));
                Assert.IsFalse(string.IsNullOrWhiteSpace(item.ToolTipText));
                item.PerformClick();
                Assert.AreEqual(modes[i], CursorTrial.Mode);
                Assert.AreSame(item, choices.Single(c => c.Checked));
                Assert.AreEqual(CursorTrial.Stats, menu.DropDownItems["cursorTestStats"]!.Text);
                using var reopened = FrmScreen.CursorTestMenu();
                Assert.AreEqual(item.Name, reopened.DropDownItems.OfType<ToolStripMenuItem>().Single(c => c.Checked).Name);
            }

            choices[0].PerformClick();
            Assert.AreEqual(CursorMode.Standard, CursorTrial.Mode);
            Assert.AreSame(choices[0], choices.Single(c => c.Checked));
        }
        finally { CursorTrial.Mode = original; }
    }
}
