// Licensed under the MIT license.
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class SelectionTrialTests
{
    [STATestMethod]
    public void MenuDefaultsToTextWithPreviewAndOnlyNotifiesAfterChanges()
    {
        static (bool, bool, bool) State() => (SelectionTrial.Enabled, SelectionTrial.Pictures, SelectionTrial.Preview);
        var changes = new List<(bool, bool, bool)>();
        using var menu = SelectionTrial.CreateMenu(() => changes.Add(State()));
        var options = menu.DropDownItems.OfType<ToolStripMenuItem>().ToArray();
        Assert.AreEqual(4, options.Length);
        Assert.IsTrue(menu.DropDown.ShowItemToolTips);
        Assert.IsTrue(options.All(option => !string.IsNullOrWhiteSpace(option.ToolTipText)));
        Assert.AreSame(options[1], options.Single(option => option.Checked));
        Assert.AreEqual((true, false, true), State());
        try
        {
            options[1].PerformClick();
            Assert.AreEqual(0, changes.Count);
            int count = 0;
            foreach (var (index, expected) in new[]
            {
                (0, (false, false, false)),
                (2, (true, false, false)),
                (3, (true, true, true)),
                (1, (true, false, true)),
            })
            {
                options[index].PerformClick();
                options[index].PerformClick();
                Assert.AreEqual(++count, changes.Count);
                Assert.AreEqual(expected, changes[^1]);
                Assert.AreEqual(expected, State());
                Assert.AreSame(options[index], options.Single(option => option.Checked));
                using var rebuilt = SelectionTrial.CreateMenu(() => Assert.Fail("Rebuilding the tray changed the mode."));
                Assert.AreEqual(options[index].Name,
                    rebuilt.DropDownItems.OfType<ToolStripMenuItem>().Single(option => option.Checked).Name);
            }
        }
        finally { options[1].PerformClick(); }
    }
}
