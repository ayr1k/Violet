using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using System.Windows.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

sealed partial class Viewer {
    // A memory-backed transport exercises the actual decoder and WPF upload
    // without connecting to an instance or acquiring desktop input.
    Viewer(Stream source){
        input=source;surface=new Image();bpp=4;
        report=s=>{};fault=s=>{throw new Exception(s);};
    }
    internal static void VerifyRegions(){
        using(var source=new MemoryStream()){
            var v=new Viewer(source);
            v.Size(3840,2160);
            source.SetLength(3840*2160*4);
            v.Paint(0,0,3840,2160);v.FlushPixels();
            source.Position=0;
            var colors=new byte[]{10,20,30,0,40,50,60,0,70,80,90,0};
            source.Write(colors,0,colors.Length);source.Position=0;
            v.Paint(0,0,1,1);v.Paint(3838,2159,2,1);v.FlushPixels();
            var result=new byte[12];
            v.bitmap.CopyPixels(new Int32Rect(0,0,1,1),result,4,0);
            v.bitmap.CopyPixels(new Int32Rect(3838,2159,2,1),result,8,4);
            if(!result.SequenceEqual(colors)||v.FrameNumber!=2||v.SurfaceLimit!=2)throw new Exception("partial 4K upload");
            Console.WriteLine("PASS 4K RFB frame and two partial rectangles at opposite corners");
            const int samples=120;
            var timer=System.Diagnostics.Stopwatch.StartNew();
            for(int j=0;j<samples;j++)v.Present(v.previous);
            timer.Stop();
            var full=timer.Elapsed.TotalMilliseconds;
            timer.Restart();
            for(int j=0;j<samples;j++){
                source.Position=0;v.Paint(23,51,64,64);v.FlushPixels();
            }
            timer.Stop();
            var patch=timer.Elapsed.TotalMilliseconds;
            var block=new byte[4];v.bitmap.CopyPixels(new Int32Rect(23,51,1,1),block,4,0);
            if(!block.SequenceEqual(colors.Take(4))||v.FrameNumber!=2+samples*2)throw new Exception("dirty region frame count or content");
            Console.WriteLine("PASS {0} offscreen updates on 3840x2160: full upload {1:F2} ms, 64x64 patch {2:F2} ms, {3} bitmap(s)",samples,full,patch,v.SurfaceCount);
            // Hold the dispatcher still. The decoder must accept every update
            // without performing a synchronous UI call or losing a dirty pixel.
            var before=v.FrameNumber;
            var producer=Task.Run(()=>{
                for(int k=0;k<120;k++){
                    source.Position=0;v.Paint(k,2,1,1);v.FlushPixels();
                }
            });
            if(!producer.Wait(4000)||v.FrameNumber!=before||v.ReplacedFrames!=119)
                throw new Exception("decoder blocked behind UI or unbounded submissions");
            v.SubmitRegions();
            var row=new byte[480];v.bitmap.CopyPixels(new Int32Rect(0,2,120,1),row,480,0);
            for(int j=0;j<120;j++)if(row[j*4]!=10||row[j*4+2]!=30)throw new Exception("lost increment");
            if(v.FrameNumber!=before+1)throw new Exception("presentation backlog");
            Console.WriteLine("PASS 120 queued RFB updates merged into one submission, every pixel retained");
            Task.Run(()=>{source.Position=0;v.Paint(0,0,1,1);v.FlushPixels();}).Wait();
            v.Size(23,17);v.SubmitRegions();
            if(v.bitmap!=null||v.regionPending||v.previous.Length!=23*17*4)throw new Exception("stale resize");
            source.Position=0;v.Paint(22,16,1,1);v.FlushPixels();
            v.bitmap.CopyPixels(new Int32Rect(22,16,1,1),block,4,0);
            if(block[0]!=10)throw new Exception("resize lost final update");
            Console.WriteLine("PASS resize discards previous generation and submits final idle frame");
            v.stats.Stop();
        }
    }
}

partial class Shell {
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr hwnd,uint command);
    static bool Above(Shell first,Shell second){
        var hwnd=first.HandleOf();
        for(int i=0;i<1024&&hwnd!=IntPtr.Zero;i++){
            hwnd=GetWindow(hwnd,2); // GW_HWNDNEXT walks down the native Z order.
            if(hwnd==second.HandleOf())return true;
        }
        return false;
    }
    async Task CheckTransfer(){
        WindowState=WindowState.Maximized;await Task.Delay(120);
        var point=root.PointToScreen(new Point(324,183));
        QueueDrop("office",point);Home.focusEpoch++;
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Pass(HostOf("office")==this,"new input cancels queued drop");
        SelectTab("office");QueueDrop("office",point);
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
        var other=HostOf("office");
        Pass(other!=null&&other!=this&&other.IsVisible,"mouse-up creates detached host after source release");
        // Reproduce a late raise of the maximized source. These test HWNDs
        // remain fully transparent and never request activation.
        SetWindowPos(HandleOf(),IntPtr.Zero,0,0,0,0,0x213);
        Pass(Above(this,other),"injected maximized source above destination");
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Pass(Above(other,this)&&!other.Topmost&&WindowState==WindowState.Maximized,"detached host recovers normal Z order over maximized manager");
        var grid=new Grid();other.screen=new Image();other.viewport=new Grid();
        other.viewport.Children.Add(other.screen);grid.Children.Add(other.viewport);other.pane.Child=grid;
        other.SwitchFullscreen();await Task.Delay(100);
        Pass(other.full&&Above(other,this)&&!other.Topmost,"F11 destination stays above manager");
        other.SwitchFullscreen();
        other.FinishTransfer("office",this);Home.focusEpoch++;
        SetWindowPos(HandleOf(),IntPtr.Zero,0,0,0,0,0x213);
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Pass(Above(this,other),"later user action wins over deferred focus");
        other.MoveTab("office",this,2);WindowState=WindowState.Normal;Go(0);await Task.Delay(110);
    }
    static Map External(string id){return new Map{{"born",id},{"paused",false},{"embedded",false}};}
    async Task ExerciseTabs(string dir){
        while(busy||state==null)await Task.Delay(30);
        timer.Stop();
        if(!String.Equals(Path.GetFullPath(RootPath),Path.Combine(dir,"home"),StringComparison.OrdinalIgnoreCase)||Vms.Count!=0)
            throw new Exception("Test needs an empty disposable home");
        string[] names={"android-13","alpine-dev","office","mobile","studio"};
        int serial=0;
        foreach(string n in names){
            bool android=n=="android-13"||n=="mobile";
            Vms.Add(n,new Map{{"kind",android?"android":"linux"},{"cpu",4},{"memory_mib",4096},
                {"iso",android?"bliss-v16.iso":n=="alpine-dev"?"alpine-virt.iso":"debian.iso"},{"avd",null},{"nat",true},
                {"alpine",n=="alpine-dev"},{"disks",new Map{{n+"-os","rw"}}},{"run",External((++serial).ToString())}});
            Vols.Add(n+"-os",new Map{{"id","disk-"+n}});
        }
        Go(0);await Task.Delay(100);
        Pass(tabs.SequenceEqual(names)&&tabRow.Children.Count==5&&tabBar.IsVisible,"running instances appear above library");
        var button=(Button)tabRow.Children[1];
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pass(page==1&&active==names[1]&&!Parts<ComboBox>(pane).Any(),"one-click selection, no instance dropdown");
        Go(0);await Task.Delay(100);
        await CheckTransfer();
        DropTab("studio",root.PointToScreen(new Point(250,180)));await Task.Delay(120);
        var other=HostOf("studio");
        Pass(other!=null&&other!=this&&other.IsVisible&&other.active=="studio"&&tabs.Count==4,"drag down tears off a window");
        other.Top=Top+110;other.Left=Left+80;other.Width=810;other.Height=516;await Task.Delay(100);
        DropTab("mobile",other.root.PointToScreen(new Point(640,24)));await Task.Delay(100);
        Pass(other.tabs.SequenceEqual(new[]{"studio","mobile"})&&other.active=="mobile"&&tabs.Count==3,"cross-window drop groups two tabs");
        other.DropTab("mobile",other.root.PointToScreen(new Point(20,24)));
        Pass(other.tabs.SequenceEqual(new[]{"mobile","studio"}),"same-window drag reorders");
        other.TogglePin("mobile");other.TogglePin("studio");
        Vms.Obj("mobile")["run"]=null;Vms.Obj("studio")["run"]=null;
        SyncTabs(null);Go(0);await Task.Delay(100);
        Pass(other.IsVisible&&other.tabs.Count==2&&other.active=="mobile"&&Parts<TextBlock>(other.pane).Any(t=>t.Text.Contains("已固定到此窗口")),"shutdown retains pinned group");
        Shot(root,Path.Combine(dir,"library"));Shot(other.root,Path.Combine(dir,"group"));
        ShotWindows(this,other,dir);
        Vms.Obj("studio")["run"]=External("22");ShowInstance("studio");
        Pass(libraryRuns==LibraryRuns(),"library status follows detached start");
        Pass(other.active=="studio"&&other.shownRun.StartsWith("22/")&&HostOf("studio")==other,"restart targets original pinned window");
        InstallTray();HideManager();await Task.Delay(60);
        Pass(!IsVisible&&other.IsVisible,"independent group survives manager tray");
        RestoreManager();DisposeTray();await Task.Delay(80);
        other.MoveTab("studio",this);
        Pass(other.tabs.Count==1&&HostOf("studio")==this&&pinned.Contains("studio"),"pin follows explicit transfer");
        MoveTab("studio",other);await Task.Delay(80);
        other.Close();await Task.Delay(130);
        Pass(detached.Count==0&&active=="studio"&&Running("studio")&&tabs.Count==5&&tabs.Distinct().Count()==5,"closing group docks all, keeps VM running");
        MoveTab("studio",null);other=HostOf("studio");MoveTab("mobile",other);
        other.Width=740;other.Height=465;await Task.Delay(100);
        SavePins();string id=other.groupId;
        CloseGroups();tabs.Clear();identities.Clear();pinned.Clear();tabsReady=false;
        prefs=new Preferences();preferencesPath=null;
        Vms.Obj("studio")["run"]=null;
        Go(0);await Task.Delay(100);
        other=HostOf("studio");
        Pass(other!=this&&other.groupId==id&&other.tabs.SequenceEqual(new[]{"studio","mobile"})&&
            Math.Abs(other.Width-Math.Min(740,SystemParameters.WorkArea.Width))<2,"group, order and bounds reloaded from disk");
        other.TogglePin("mobile");
        Pass(HostOf("mobile")==null&&detached.Count==1,"unpin stopped tab removes it");
        Vols.Obj("studio-os")["id"]="a-replacement";
        SyncTabs(null);
        Pass(!pinned.Contains("studio")&&detached.Count==0,"replacement disk cannot inherit placement");
        ToggleLibraryPin("mobile");Pass(tabs.Contains("mobile")&&pinned.Contains("mobile"),"pin stopped VM from library");
        ToggleLibraryPin("mobile");
        SelectTab("office");Vms.Obj("office")["run"]=null;SyncTabs(null);
        Pass(active!="office"&&HostOf("office")==null&&page==1,"stopped unpinned active tab selects a neighbor");
        Go(10);busy=true;ArrangeTabs(new[]{"android-13","alpine-dev"});busy=false;await Task.Delay(100);
        Pass(detached.Count==2&&tabs.Count==0,"batch arrangement uses tab hosts");
        Go(0);Pass(detached.Count==2,"navigation preserves groups");
        var moved=HostOf("android-13");
        moved.Top=Top+86;await Task.Delay(90);
        moved.DropTab("android-13",root.PointToScreen(new Point(32,20)));
        Pass(tabs.Count==1&&HostOf("android-13")==this&&detached.Count==1,"drop on empty main title bar");
        MoveTab("android-13",null);
        foreach(var w in detached.ToArray())w.Close();
        for(int i=0;i<60&&detached.Count!=0;i++)await Task.Delay(50);
        if(detached.Count!=0||tabs.Count!=2)Console.WriteLine("close state "+String.Join(" | ",Hosts.Select(w=>w.groupId+" "+w.Occupied+" "+String.Join(",",w.tabs)+" "+w.message.Text)));
        Pass(detached.Count==0&&tabs.Distinct().Count()==2&&tabs.Count==2,"concurrent close keeps unique ownership");
        for(int i=0;i<12;i++){
            MoveTab("android-13",null);
            HostOf("android-13").MoveTab("android-13",this);
        }
        Pass(detached.Count==0&&tabs.Count==2&&Application.Current.Windows.OfType<Shell>().Count()==1,"12 tear-off and merge cycles, no orphan windows");
        Pass(ResolutionOptions.Length==9&&ResolutionOptions.Last().Contains("3840"),"nine resolution choices");
        Viewer.VerifyRegions();
    }
    static void ShotWindows(Shell main,Shell child,string dir){
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen()){
            dc.DrawRectangle(B("#DAD6EC"),null,new Rect(0,0,1480,852));
            int i=0;
            foreach(var w in new[]{main,child}){
                var r=new Rect(i==0?32:630,i==0?30:302,w.root.ActualWidth,w.root.ActualHeight);
                for(int j=12;j>0;j--)dc.DrawRoundedRectangle(B("#05281E50"),null,new Rect(r.X-j,r.Y-j+5,r.Width+2*j,r.Height+2*j),12,12);
                dc.DrawRoundedRectangle(new VisualBrush(w.root),null,r,10,10);i++;
            }
        }
        var bmp=new RenderTargetBitmap(1480,852,96,96,PixelFormats.Pbgra32);bmp.Render(visual);
        Png(bmp,Path.Combine(dir,"preview.png"));
    }
    [STAThread]public static int TabMain(string[] args){
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        using(var stream=System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Styles"))
            app.Resources=(ResourceDictionary)System.Windows.Markup.XamlReader.Load(stream);
        var win=new Shell{Opacity=0,ShowInTaskbar=false,ShowActivated=false,check=true};
        win.Loaded+=async (s,e)=>{
            try{await win.ExerciseTabs(args[0]);app.Shutdown(0);}
            catch(Exception ex){Console.WriteLine(ex);app.Shutdown(1);}
        };
        return app.Run(win);
    }
}
static class TabCheck {
    [STAThread]static int Main(string[] args){return Shell.TabMain(args);}
}