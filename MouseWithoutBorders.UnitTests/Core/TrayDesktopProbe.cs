// Licensed under the MIT license.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Text;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class TrayDesktopProbe
{
    [StructLayout(LayoutKind.Sequential)]
    private struct TrayKey { public int size; public IntPtr window; public uint id; public Guid guid; }
    [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref TrayKey key, out Rectangle bounds);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, IntPtr extra);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int cap);
    [DllImport("user32.dll")] private static extern int GetMessageTime();
    [DllImport("user32.dll")] private static extern uint GetMessagePos();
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
        var log = Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"mwb-settings-stage-realtray.txt");
        using var icon = TrayConnection.CreateIcon(16,true,false);
        using var notify = new NotifyIcon { Icon=icon, Text="" };
        using var hover = new TrayHover();
        int moves=0;
        notify.MouseDown+=(_,_)=>notes.Add("real mouse down");
        notify.MouseMove += (_,_) => { moves++; hover.Move();
            var name=new StringBuilder(96);
            var pt=Cursor.Position;
            GetClassName(GetAncestor(WindowFromPoint(pt),2),name,96);
            if(moves<20) notes.Add($"over {name}, age={Environment.TickCount-GetMessageTime()} ms, event={GetMessagePos():X}, cursor={pt}, armed={hover.Armed}"); };
        static void Pump(int ms)
        {
            var until = Environment.TickCount64+ms;
            do { Application.DoEvents(); Thread.Sleep(8); } while(Environment.TickCount64 < until);
        }
        try
        {
            Cursor.Position=new Point(screen.Bounds.Width/2, screen.Bounds.Height/2);
            Pump(120);
            notify.Visible = true;
            hover.Move();
            Pump(510);
            Assert.IsFalse(hover.Armed, "A startup callback armed the tooltip on the desktop.");
            Assert.IsFalse(hover.Poll(false));
            notes.Add("Ignored startup callback in screen center.");
            Pump(320);
            var fields=typeof(NotifyIcon).GetFields(BindingFlags.NonPublic|BindingFlags.Instance);
            notes.Add(string.Join(",",fields.Select(f=>f.Name)));
            var handle=fields.Select(f=>f.GetValue(notify)).OfType<NativeWindow>().FirstOrDefault();
            var iconId=fields.FirstOrDefault(f=>f.Name=="_id"||f.Name=="id");
            void Target()
            {
                if(handle==null||iconId==null)return;
                var key = new TrayKey {size=Marshal.SizeOf<TrayKey>(),window=handle.Handle,id=Convert.ToUInt32(iconId.GetValue(notify))};
                int hr=Shell_NotifyIconGetRect(ref key,out var b);
                notes.Add($"shell returned {hr} at {b}");
                if(hr!=0)return;
                var xy=new Point((b.X+b.Width)/2,(b.Y+b.Height)/2);
                if(screen.Bounds.Contains(xy))
                {
                    Cursor.Position=xy;
                    Pump(180);
                    notes.Add($"cursor after warp={Cursor.Position}, moves={moves}");
                    for(int n=0;n<6;n++) { mouse_event(1,n%2==0?2u:unchecked((uint)-2),0,0,IntPtr.Zero);Pump(70); }
                    notes.Add($"cursor after relative movement={Cursor.Position}, moves={moves}");
                }
            }
            Cursor.Position=new Point(300,300); Pump(350);
            var screenArea=screen.Bounds;
            notes.Add($"screen={screenArea} work={screen.WorkingArea} events={moves} pos={Cursor.Position}");
            if(moves==0)
            {
                const string script="""
                Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
                $ae=[System.Windows.Automation.AutomationElement]
                $scope=[System.Windows.Automation.TreeScope]
                $cond=[System.Windows.Automation.PropertyCondition]::new($ae::ClassNameProperty,'Shell_TrayWnd')
                $taskbar=$ae::RootElement.FindFirst($scope::Children,$cond)
                $barItems=$taskbar.FindAll($scope::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
                foreach ($el in $barItems){
                  $c=$el.Current
                  Write-Output "$($c.ClassName) $($c.AutomationId) $($c.Name) $($c.BoundingRectangle)"
                  if ($c.ClassName -eq "SystemTray.NormalButton" -and $c.Name -match '^Show hidden icons' -or $c.AutomationId -match 'Chevron' -or $c.ClassName -match 'ChevronIcon') {
                    $r=$c.BoundingRectangle
                    if($r.Width -gt 1 -and $r.Width -lt 150){ Write-Output ("HIT "+[int]($r.X+$r.Width/2)+" "+[int]($r.Y+$r.Height/2)); break }
                  }
                }
                """;
                using var proc=Process.Start(new ProcessStartInfo("powershell.exe","-NoProfile -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(script))){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true})!;
                var output=proc.StandardOutput.ReadToEnd();
                notes.Add(output);
                var hit=output.Split('\n').FirstOrDefault(l=>l.StartsWith("HIT "))?.Trim().Split(' ');
                if(hit!=null)
                {
                    var caret=new Point(int.Parse(hit[1]),int.Parse(hit[2]));
                    if(screenArea.Contains(caret))
                    {
                        Cursor.Position=caret;
                        Pump(110);
                        mouse_event(2,0,0,0,IntPtr.Zero);
                        Pump(100);
                        mouse_event(4,0,0,0,IntPtr.Zero);
                        Pump(600);
                        Target();
                        if (moves==0)
                        {
                            using var panel=new Bitmap(330,190);
                            using(var g=Graphics.FromImage(panel))g.CopyFromScreen(screen.Bounds.Right-330,screen.Bounds.Bottom-190,0,0,panel.Size);
                            panel.Save(Path.Combine(Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS")!,"tray-probe.png"));
                        }
                        notes.Add($"after target, armed={hover.Armed}, foreground={NativeMethods.GetForegroundWindow()}");
                        if (moves==0)
                        {
                            notify.Text="Windows tray diagnostic";
                            Pump(350);
                            Target();
                            notes.Add($"named tray, armed={hover.Armed} events={moves}");
                        }
                        for(int j=1;j<=6&&moves==0;j++)
                        for(int i=-7;i<=7&&moves==0;i++)
                        {
                            var pos=new Point(caret.X+20*i,screen.WorkingArea.Bottom-20*j);
                            if(screenArea.Contains(pos)){ Cursor.Position=pos; Pump(65); }
                        }
                    }
                }
            }
            Pump(550);
            notes.Add($"moves={moves} pos={Cursor.Position} armed={hover.Armed}");
            notes.Add("native text: "+notify.Text);
            Assert.IsTrue(moves>0,"No Explorer hover events after attempting to expose the icon.");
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
