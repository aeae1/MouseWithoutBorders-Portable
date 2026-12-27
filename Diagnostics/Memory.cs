// Licensed under the MIT license.
// Instrumented Windows-only harness, never part of the application build.
// Use only synthetic text and images, no hooks, no remote peers and no user files.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MouseWithoutBorders;
using MouseWithoutBorders.Core;
using MouseWithoutBorders.Class;
using Clip = MouseWithoutBorders.Core.Clipboard;
using Win = System.Windows.Forms.Clipboard;
using Rpc = StreamJsonRpc.JsonRpc;
using Step = MouseWithoutBorders.Core.ClipboardBattery.Step;

internal static class Benchmark
{
    static string role;
    static int retries;
    static readonly Stopwatch clock=Stopwatch.StartNew();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetGuiResources(IntPtr process, uint flags);
    static readonly List<WeakReference> buffers = new();
    static long high;
    static double MiB(long value) => value / 1048576d;
    static long previous;
    static void Record(string step)
    {
        using var p = Process.GetCurrentProcess();
        var info = GC.GetGCMemoryInfo();
        long alloc = GC.GetTotalAllocatedBytes(true);
        Console.WriteLine(FormattableString.Invariant($"MEM {role} {step} WS={MiB(p.WorkingSet64):F1} Peak={MiB(p.PeakWorkingSet64):F1} Private={MiB(p.PrivateMemorySize64):F1} GCused={MiB(GC.GetTotalMemory(false)):F1} Commit={MiB(info.TotalCommittedBytes):F1} Heap={MiB(info.HeapSizeBytes):F1} Frag={MiB(info.FragmentedBytes):F1} AllocDelta={MiB(alloc-previous):F1} G2={GC.CollectionCount(2)} Alive={buffers.Count(w=>w.IsAlive)} Count={buffers.Count} Handles={p.HandleCount} Gdi={GetGuiResources(p.Handle,0)} Retry={retries} ms={clock.ElapsedMilliseconds}"));
        previous = alloc;
    }
    static void Collect()
    {
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, true, true);
    }
    static void Check(bool ok, string note) { if (!ok) throw new Exception(note); }
    static Process Child(string name)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute=false, RedirectStandardInput=true };
        start.ArgumentList.Add(name);
        var child = Process.Start(start);
        child.StandardInput.AutoFlush = true;
        return child;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Capture(IClipboardHelper proxy, uint seq, int token, string mode, bool image)
    {
        Check(Clip.GetClipboardSequenceNumber()==seq,"Changed sequence");
        for(int attempt=0; ;attempt++)
        {
            if(attempt>0)
            {
                retries++;
                Console.WriteLine($"BLOCK retry current={Clip.GetClipboardSequenceNumber()==seq} id={token} mode={mode} attempt={attempt}");
                System.Threading.Thread.Sleep(attempt*10);
                Check(Clip.GetClipboardSequenceNumber()==seq, "Changed sequence on retry");
            }
            var d = new ClipboardCapture(mode, ProbeHistory.Clock);
            var content = FormHelper.ReadContent(ref d, out var snapshot);
            if (!image)
            {
                if(content!=ClipboardMMHelper.SharedContent.Text && attempt<3) { Console.WriteLine($"BLOCK no-text-class id={token} type={content}"); continue; }
                Check(content == ClipboardMMHelper.SharedContent.Text, $"No text at {token} type {content}");
                string wire = FormHelper.GetClipboardText(snapshot,ref d);
                if(string.IsNullOrEmpty(wire) && attempt<3) { Console.WriteLine($"BLOCK no-text-read id={token} length={wire?.Length??-1}"); continue; }
                Check(ClipboardTrial.TrySample(wire, out var s, false) && s.Token==token, $"Wrong text id={token} length={wire?.Length ?? -1} seqMatch={Clip.GetClipboardSequenceNumber()==seq} mode={mode}");
                FormHelper.SendCapturedText(proxy,seq,wire,d);
            }
            else
            {
                if(content!=ClipboardMMHelper.SharedContent.Image && attempt<3) continue;
                Check(content == ClipboardMMHelper.SharedContent.Image, "No image");
                using var picture = FormHelper.ReadImage(ref d, out double at);
                if(picture==null && attempt<3) continue;
                Check(picture is System.Drawing.Bitmap b && ClipboardPicture.TrySample(b,out var s) && s.Token==token,"Wrong image");
                using var ms = new MemoryStream();
                picture.Save(ms,System.Drawing.Imaging.ImageFormat.Png);
                proxy.PackedImageTimed(seq,ms.ToArray(),token,at,ProbeHistory.Clock-at,ProbeHistory.Clock,mode,d.ToArray());
            }
            return;
        }
    }
    // The alternate framing is scoped to the two generated-data benchmark processes.
    static bool Binary => Environment.GetEnvironmentVariable("MWB_PROBE_PACK")=="1";
    static StreamJsonRpc.IJsonRpcMessageHandler Format(Stream pipe) =>
        new StreamJsonRpc.LengthHeaderMessageHandler(pipe,pipe,new StreamJsonRpc.MessagePackFormatter());

    static Rpc BinaryService(Stream pipe, ClipboardHelper target)
    {
        var rpc=new Rpc(Format(pipe));
        rpc.AddLocalRpcTarget(target);
        rpc.StartListening();
        return rpc;
    }
    static void Helper(string pipe)
    {
        role="helper";
        using var conn = new NamedPipeClientStream(".",pipe,PipeDirection.InOut,PipeOptions.Asynchronous);
        conn.Connect(15000);
        IpcChannel<object>.VerifyServerOwner(conn);
        LocalSelection.VerifyServer(conn);
        var proxy=Task.Run(()=>Binary ? Rpc.Attach<IClipboardHelper>(Format(conn)) : Rpc.Attach<IClipboardHelper>(conn)).GetAwaiter().GetResult();
        using var disposable=(IDisposable)proxy;
        while (Console.ReadLine() is string line)
        {
            if(line=="exit") return;
            string[] f=line.Split(' ');
            if(f[0]=="mark")
            {
                if(f[1].StartsWith("gc")) Collect();
                Record(f[1]);
            }
            else Capture(proxy,uint.Parse(f[0]),int.Parse(f[1]),f[2],f[3]=="img");
        }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Send(Process child, IClipboardHelper proxy, int id, Step step)
    {
        var sample = new ClipboardSample(id,step.Characters,step.Pattern,step.Unicode);
        bool image=step.Pattern>=3;
        uint seq;
        if(image)
        {
            using var bitmap=ClipboardPicture.Generate(sample);
            seq=Clip.CopyTestImage(bitmap,sample,0,null,step.Route);
        }
        else seq=Clip.CopyTestText(sample.Generate(),sample,0,null,step.Route,step.Compression,step.Mode);
        Check(seq!=0,"Local write");
        high=Math.Max(high,Environment.WorkingSet);
        if(child==null) Capture(proxy,seq,id,step.Mode,image);
        else child.StandardInput.WriteLine($"{seq} {id} {step.Mode} {(image ? "img":"txt")}");
        bool done=SpinWait.SpinUntil(()=>{Application.DoEvents();return Clip.Published?.Test==id || child?.HasExited==true;},15000);
        Check(done && Clip.Published?.Test==id,"Publication failed at "+id);
        buffers.Add(new WeakReference(Clip.Published.Bytes));
        ClipboardTrial.Confirm(id,step.Characters,"Synthetic",0);
    }
    static void SendBlocks(bool pipe)
    {
        var target = new ClipboardHelper();
        var name="MWB-Memory-"+Guid.NewGuid().ToString("N");
        using var server=pipe ? IpcChannel<object>.CreateServer(name) : null;
        var ready=server?.WaitForConnectionAsync();
        using var child=pipe ? Child(name) : null;
        if(pipe)
        {
            ready.WaitAsync(TimeSpan.FromSeconds(25)).GetAwaiter().GetResult();
            LocalSelection.VerifyClient(server,true);
        }
        using var service=pipe ? Task.Run(()=>Binary ? BinaryService(server,target) : Rpc.Attach(server,target)).GetAwaiter().GetResult() : null;
        void Mark(string note)
        {
            child?.StandardInput.WriteLine("mark "+note);
            if(note.StartsWith("gc")) Collect();
            Record(note);
        }
        var steps=ClipboardPlan.Thorough();
        if(role=="small") steps=ClipboardPlan.Endurance();
        if(role=="images") steps=steps.Where(s=>s.Pattern>=3).ToArray();
        if(role=="text") steps=steps.Where(s=>s.Pattern<3).ToArray();
        int id=900;
        Send(child,target,++id,new Step(128));
        Mark("warm");
        for(int round=1;round<=(role=="small" ? 1 : 3);round++)
        {
            high=0;
            string phase="";
            foreach(var s in steps)
            {
                if(role=="small" && (id-901)%1000==0) Mark("at"+(id-901));
                if(role!="small" && phase!=s.Phase && phase!="") Mark(round+"-"+phase.Replace(" ","_"));
                phase=s.Phase;
                if(s.ReplaceMs>=0) Send(child,target,++id,new Step(1_000_000));
                Send(child,target,++id,s);
                if(pipe) System.Threading.Thread.Sleep(role=="small" ? 1 : 4);
            }
            Mark(round+"-end");
            Console.WriteLine($"BLOCK {role} {round} send-sample-high-MiB={MiB(high):F1}");
            if(round==1)
            {
                System.Threading.Thread.Sleep(10000);
                Mark("idle10");
            }
            if(round!=2) Mark("gc"+round);
        }
        Clip.ClearOldOffer();
        ClipboardTrial.Clear();
        Mark("gc-cleared");
        if(child!=null)
        {
            child.StandardInput.WriteLine("exit");
            Check(child.WaitForExit(10000) && child.ExitCode==0,"Helper error");
        }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Receive(IntPtr owner,byte[] packed,ClipboardSample sample)
    {
        var expected=Clip.GetClipboardSequenceNumber();
        string wire=ClipboardTextDecoder.Decode(packed);
        string text=wire.Substring(3,wire.Length-3-Clip.TEXT_TYPE_SEP.Length);
        Check(Clip.TryWritePlain(owner,text,expected,out var seq),"Receiver write");
        if(role=="plain") return;
        var result=ClipboardVerification.ReadAsync(sample,seq,CancellationToken.None);
        Check(SpinWait.SpinUntil(()=>{Application.DoEvents();return result.IsCompleted;},15000),"Verify timeout");
        Check(result.GetAwaiter().GetResult().Issue==0,"Readback failed");
    }
    static void Receiver(IntPtr owner)
    {
        var sample=new ClipboardSample(73,8000000,1);
        byte[] packed=Clip.CompressText("TXT"+sample.Generate()+Clip.TEXT_TYPE_SEP,true);
        Collect(); Record("warm");
        for(int round=1;round<=3;round++)
        {
            for(int i=0;i<10;i++) Receive(owner,(byte[])packed.Clone(),sample);
            Record(round+"-received10x8M");
            if(round!=2) { Collect(); Record("gc"+round); }
        }
    }
    static void History()
    {
        using var ui=(ClipboardTestForm)Activator.CreateInstance(typeof(ClipboardTestForm),true);
        _=ui.Handle;
        var plan=ClipboardPlan.Endurance();
        Collect(); Record("warm");
        for(int i=0;i<plan.Length;i++)
        {
            var s=plan[i];
            ClipboardTrial.Store(new ClipboardTrial(i+1,s.Characters,s.Pattern,299,"Inline","Received",12)
                {Row=i+1,Validation="Verified",Direction=i%2==0?"A to B":"B to A",Phase=s.Phase,Mode=s.Mode});
            if((i+1)%10==0) { ui.Display(ClipboardTrial.Recent(1024)); Application.DoEvents(); }
            if((i+1)%500==0)
            {
                string csv=ClipboardBattery.Csv(ClipboardTrial.Snapshot().Select(ClipboardReport.SafeRow).ToArray());
                Check(csv.Length>i,"CSV generation");
                if((i+1)%2500==0) Record("rows"+(i+1));
            }
        }
        ui.Display(ClipboardTrial.Snapshot());
        Record("showAll");
        Collect(); Record("gcAll");
        ClipboardTrial.Clear(); ui.Display(ClipboardTrial.Snapshot());
        Collect(); Record("gcCleared");
    }
    // Split image operations on a disposable runner. No app changes. Compare the
    // WinForms writer and reader with CF_BITMAP for generated opaque RGB only.
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool CloseClipboard();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EmptyClipboard();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint type, IntPtr data);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint type);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);

    static void Open(IntPtr window)
    {
        for(int i=0; i<8; i++)
        {
            if(OpenClipboard(window)) return;
            System.Threading.Thread.Sleep(12);
        }
        throw new Exception("Clipboard busy");
    }
    static void WritePixels(IntPtr window, System.Drawing.Bitmap pixels)
    {
        var handle=pixels.GetHbitmap();
        Check(handle!=IntPtr.Zero,"No bitmap");
        try
        {
            Open(window);
            try
            {
                Check(EmptyClipboard() && SetClipboardData(2,handle)!=IntPtr.Zero,"Write failed");
                handle=IntPtr.Zero;
            }
            finally { CloseClipboard(); }
        }
        finally { if(handle!=IntPtr.Zero) DeleteObject(handle); }
    }
    static System.Drawing.Bitmap ReadPixels(IntPtr owner)
    {
        Open(owner);
        try
        {
            var handle=GetClipboardData(2);
            Check(handle!=IntPtr.Zero,"No image handle");
            return System.Drawing.Image.FromHbitmap(handle);
        }
        finally { CloseClipboard(); }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ImageCase(IntPtr owner, int i, ClipboardSample sample)
    {
        if(role!="img-read" || i==0)
        {
            using var pic=ClipboardPicture.Generate(sample);
            if(role=="img-gen") return;
            if(role=="img-write" || role=="img-normal" || role=="img-altread")
                Check(Clip.CopyTestImage(pic,sample,0,null,"Auto")!=0,"Image write failed");
            else WritePixels(owner,pic);
        }
        if(role=="img-write") return;
        using var result=(role=="img-altread" || role=="img-both") ? ReadPixels(owner) : Win.GetImage();
        Check(result is System.Drawing.Bitmap b && ClipboardPicture.Matches(b,sample),"Pixel mismatch at "+i);
    }
    static void Images(IntPtr owner)
    {
        int count=0;
        for(int round=0;round<=3;round++)
        {
            for(int i=0;i<(round==0?2:24);i++)
            {
                int pattern=role=="img-read" ? 4 : 3+i%4;
                var sample=new ClipboardSample(role=="img-read" ? 999 : 999+count,ClipboardBattery.Picture(pattern).Characters,pattern);
                ImageCase(owner,count++,sample);
                Application.DoEvents();
            }
            Collect(); Record("pass"+round);
        }
    }
    [STAThread]
    static int Main(string[] args)
    {
        if(Environment.GetEnvironmentVariable("MWB_MEMORY_HOST")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Process.GetCurrentProcess().SessionId!=NativeMethods.WTSGetActiveConsoleSessionId()) return 7;
        role=args[0];
        try
        {
            if (role.StartsWith("MWB-Memory-")) { Helper(role); return 0; }
            string path=Path.Combine(Directory.CreateTempSubdirectory("mwb-memory-").FullName,"test.json");
            PortableApplication.SaveInitialSettings(path,PortableApplication.AppModePortable);
            Setting.Values=new MouseWithoutBorders.Class.Settings(new Microsoft.PowerToys.Settings.UI.Library.SettingsUtils(path),false);
            Setting.Values.PauseInstantSaving=true;
            Setting.Values.MachineId=71;
            Setting.Values.ShareClipboard=true;
            Common.Sk=null;
            using var form = new FrmScreen();
            _=form.Handle;
            Common.MainForm=form;
            Common.UIThreadID=Environment.CurrentManagedThreadId;
            ClipboardTrial.Open=true;
            Win.SetText("Synthetic start");
            Record("start");
            if(role.StartsWith("img-")) Images(form.Handle);
            else if(role=="history") History();
            else if(role=="receive" || role=="plain") Receiver(form.Handle);
            else SendBlocks(role=="pipe" || role=="small");
            Win.Clear();
            Collect(); Record("empty");
            Console.WriteLine("FINISHED "+role);
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine("PROBE ERROR "+e);return 1;}
    }
}
