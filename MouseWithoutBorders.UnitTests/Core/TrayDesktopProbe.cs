// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class TrayDesktopProbe
{
    [STATestMethod]
    public void ExplorerDeliversHoverWithEmptyNativeTipAndFocusStaysPut()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires the disposable Windows runner's active console.");

        var screen = Screen.PrimaryScreen!;
        var before = Cursor.Position;
        var notes = new List<string>();
        var log = Path.Combine(Path.GetTempPath(),"mwb-settings-stage-realtray.txt");
        using var icon = TrayConnection.CreateIcon(16,true,false);
        using var notify = new NotifyIcon { Icon=icon, Text="" };
        using var hover = new TrayHover();
        int moves=0;
        notify.MouseMove += (_,_) => { moves++; hover.Move(); };
        static void Pump(int ms)
        {
            var until = Environment.TickCount64+ms;
            do { Application.DoEvents(); Thread.Sleep(8); } while(Environment.TickCount64 < until);
        }
        try
        {
            notify.Visible = true;
            Pump(320);
            int y=screen.Bounds.Bottom-18;
            notes.Add($"screen={screen.Bounds} work={screen.WorkingArea} y={y}");
            for(int x=screen.Bounds.Right-8; x>screen.Bounds.Right-460 && moves==0; x-=8)
            {
                Cursor.Position=new Point(x,y);
                Pump(60);
            }
            Pump(550);
            notes.Add($"moves={moves} pos={Cursor.Position} armed={hover.Armed}");
            Assert.IsTrue(moves>0,"The runner did not expose the test icon in its primary taskbar.");
            Assert.IsTrue(hover.Poll(false),"Expected a hover from Explorer");
            var foreground=NativeMethods.GetForegroundWindow();
            var desk=new TrayDesk("net",["lenovo","net"],false,["lenovo"]);
            hover.Present(desk,TransferActivitySnapshot.Empty,false);
            Pump(180);
            var card=Application.OpenForms.OfType<TrayPopup>().Single();
            notes.Add($"visible={card.Visible} bounds={card.Bounds} focus={foreground==NativeMethods.GetForegroundWindow()}");
            Assert.IsTrue(card.Visible);
            Assert.AreEqual(foreground,NativeMethods.GetForegroundWindow());
            int bottom=card.Bottom;
            notify.Icon=TrayConnection.CreateIcon(16,true,false,TransferSignal.Active);
            var activity=new TrayActivitySampler().Summarize([new("a","lenovo",true,"Transferring",100000,20000,1000)],0);
            hover.Present(desk,activity,false);
            Pump(280);
            notes.Add($"active={card.Bounds} hover={hover.Armed} moves={moves}");
            Assert.AreEqual(bottom,card.Bottom);
            Assert.AreEqual(foreground,NativeMethods.GetForegroundWindow());
            Assert.IsTrue(hover.Poll(false));
            Cursor.Position=new Point(170,110);
            Pump(210);
            Assert.IsFalse(hover.Poll(false));
            Assert.IsTrue(card.IsDisposed);
            notes.Add("Dismissed after leaving icon");
        }
        finally
        {
            notify.Visible=false;
            notify.Icon?.Dispose();
            Cursor.Position=before;
            File.WriteAllLines(log,notes);
        }
    }
}
