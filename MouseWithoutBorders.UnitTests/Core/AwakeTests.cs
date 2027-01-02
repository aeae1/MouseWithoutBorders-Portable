// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class AwakeTests
{
    [TestMethod]
    public void OnlyAnIdleActiveDesktopGetsOneZeroDistanceInput()
    {
        var logon = Common.RunOnLogonDesktop;
        var saver = Common.RunOnScrSaverDesktop;
        ulong inputs = Event.InputEventCount;
        try
        {
            Common.RunOnLogonDesktop = Common.RunOnScrSaverDesktop = false;
            Common.InitLastInputEventCount();
            var moves = new List<(int X, int Y)>();
            void Move(int x, int y) => moves.Add((x, y));

            Event.InputEventCount++;
            Common.HumanBeingDetected(() => true, Move);
            Common.HumanBeingDetected(() => false, Move);
            Common.RunOnLogonDesktop = true;
            Common.HumanBeingDetected(() => true, Move);
            Common.RunOnLogonDesktop = false;
            Common.RunOnScrSaverDesktop = true;
            Common.HumanBeingDetected(() => true, Move);
            Assert.AreEqual(0, moves.Count);

            Common.RunOnScrSaverDesktop = false;
            Common.HumanBeingDetected(() => true, Move);
            Assert.AreEqual(1, moves.Count);
            Assert.AreEqual((0, 0), moves[0]);
        }
        finally
        {
            Event.InputEventCount = inputs;
            Common.InitLastInputEventCount();
            Common.RunOnLogonDesktop = logon;
            Common.RunOnScrSaverDesktop = saver;
        }
    }
}
