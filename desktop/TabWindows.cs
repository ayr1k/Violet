using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Runtime.InteropServices;

partial class Shell {
    // All windows run on the same WPF dispatcher. Only the manager owns the
    // inventory poll, tray, window list and persistent placement records.
    public sealed class WindowPin {
        public string Name {get;set;}
        public string Disk {get;set;}
        public string Group {get;set;}
        public double Left {get;set;}
        public double Top {get;set;}
        public double Width {get;set;}
        public double Height {get;set;}
    }
    readonly Shell manager;
    Shell Home {get{return manager??this;}}
    readonly List<Shell> detached=new List<Shell>();
    readonly List<string> tabs=new List<string>();
    readonly HashSet<string> pinned=new HashSet<string>();
    readonly Dictionary<string,string> identities=new Dictionary<string,string>();
    IEnumerable<Shell> Hosts {get{return new[]{Home}.Concat(Home.detached);}}
    string groupId="main";
    bool tabsReady,retiring;
    string shownName,shownRun,libraryRuns;
    string LibraryRuns(){return String.Join(";",Vms.Keys.Select(n=>n+":"+RunToken(n)));}
    string TabIdentity(string n){return DiskId(n)+"|"+Vms.Obj(n).S("avd")+"|"+Vms.Obj(n).S("kind");}
    string RunToken(string n){
        var r=Vms.Obj(n).Obj("run");
        return r==null?"off":r.S("born")+"/"+r.S("paused")+"/"+r.S("embedded");
    }
    Shell HostOf(string name){return Hosts.FirstOrDefault(w=>w.tabs.Contains(name));}
    bool Occupied {get{return busy||exchangeActive||androidBusy||jobBusy||exiting||!IsEnabled;}}
    bool CanChangeTab(){
        if((Occupied&&!refreshing)||Home.exiting||Home.exitApproved||retiring){
            message.Text="请等待当前任务完成。";return false;
        }
        if(recording!=null){message.Text="请先按 F9 结束录制。";return false;}
        return true;
    }
    Shell NewHost(Rect bounds,string group=null,bool activate=false){
        var child=new Shell(this){groupId=group??Guid.NewGuid().ToString("N"),
            WindowStartupLocation=WindowStartupLocation.Manual,Left=bounds.Left,Top=bounds.Top,
            Width=bounds.Width,Height=bounds.Height,Opacity=check?0:1,ShowInTaskbar=!check,ShowActivated=activate&&!check};
        child.LocationChanged+=(s,e)=>SchedulePlacement(child);
        child.SizeChanged+=(s,e)=>SchedulePlacement(child);
        detached.Add(child);
        return child;
    }
    DispatcherTimer placementTimer;
    void SchedulePlacement(Shell child){
        if(child.retiring||exitApproved||!child.tabs.Any(pinned.Contains))return;
        if(placementTimer==null){
            placementTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(450)};
            placementTimer.Tick+=(s,e)=>{placementTimer.Stop();if(!exitApproved)SavePins();};
        }
        placementTimer.Stop();placementTimer.Start();
    }
    Rect WindowBounds(Point position,double width=900,double height=620){
        // Restore only on a connected display. WPF positions use logical units.
        var dpi=PresentationSource.FromVisual(this);
        var toPixels=dpi==null?System.Windows.Media.Matrix.Identity:dpi.CompositionTarget.TransformToDevice;
        var fromPixels=toPixels;fromPixels.Invert();
        var p=toPixels.Transform(position);
        var work=System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)p.X,(int)p.Y)).WorkingArea;
        var area=new Rect(fromPixels.Transform(new Point(work.Left,work.Top)),fromPixels.Transform(new Point(work.Right,work.Bottom)));
        width=Math.Min(area.Width,Math.Max(480,width));height=Math.Min(area.Height,Math.Max(320,height));
        return new Rect(Math.Max(area.Left,Math.Min(area.Right-width,position.X)),
            Math.Max(area.Top,Math.Min(area.Bottom-height,position.Y)),width,height);
    }
    void RestorePins(){
        if(tabsReady)return;
        tabsReady=true;
        if(prefs.WindowPins==null)return;
        foreach(var pin in prefs.WindowPins){
            if(pin==null||String.IsNullOrEmpty(pin.Name)||!Vms.ContainsKey(pin.Name)||
                pin.Disk!=TabIdentity(pin.Name)||!pinned.Add(pin.Name))continue;
            var host=this;
            Guid id;
            if(Guid.TryParseExact(pin.Group,"N",out id)){
                host=detached.FirstOrDefault(w=>w.groupId==pin.Group);
                if(host==null)host=NewHost(WindowBounds(new Point(pin.Left,pin.Top),pin.Width,pin.Height),pin.Group);
            }
            host.tabs.Add(pin.Name);identities[pin.Name]=pin.Disk;
        }
    }
    void SavePins(){
        if(manager!=null){manager.SavePins();return;}
        if(!tabsReady||state==null||preferencesPath==null)return;
        if(pinned.Count==0&&(prefs.WindowPins==null||prefs.WindowPins.Count==0))return;
        var list=new List<WindowPin>();
        foreach(var w in Hosts){
            Rect bounds=w.RestoreBounds;
            if(bounds.IsEmpty||w.WindowState==WindowState.Normal)
                bounds=new Rect(w.Left,w.Top,w.Width,w.Height);
            foreach(string n in w.tabs.Where(pinned.Contains)){
                if(!Vms.ContainsKey(n))continue;
                var pin=new WindowPin{Name=n,Disk=TabIdentity(n),Group=w.groupId};
                if(w!=this){pin.Left=bounds.Left;pin.Top=bounds.Top;pin.Width=bounds.Width;pin.Height=bounds.Height;}
                list.Add(pin);
            }
        }
        prefs.WindowPins=list;SavePreferences();
    }
    void SyncTabs(Shell caller){
        RestorePins();
        bool changed=false;
        foreach(var w in Hosts.ToArray()){
            w.prefs=prefs;w.preferencesPath=preferencesPath;
            foreach(string n in w.tabs.ToArray()){
                if(!Vms.ContainsKey(n)||!identities.ContainsKey(n)||identities[n]!=TabIdentity(n)
                    ||(!Running(n)&&!pinned.Contains(n)&&!fedoraRestartWatchers.ContainsKey(DiskId(n)))){
                    w.tabs.Remove(n);identities.Remove(n);changed|=pinned.Remove(n);
                }
            }
        }
        foreach(string n in Vms.Keys.Where(Running)){
            if(!identities.ContainsKey(n)){tabs.Add(n);identities.Add(n,TabIdentity(n));}
        }
        foreach(var w in Hosts.ToArray()){
            if(w.manager!=null&&w.tabs.Count==0){w.Retire();continue;}
            if(w!=caller)w.UpdateTabView();
        }
        if(changed)SavePins();
    }
    void UpdateTabView(){
        if(retiring)return;
        if(page==1||manager!=null){
            if(!tabs.Contains(active))active=tabs.FirstOrDefault();
            if(active==null){RenderPage(0);return;}
            if(shownName!=active||shownRun!=RunToken(active)||(!sleepingDisplay&&viewer==null&&Vms.Obj(active).Obj("run").S("embedded")=="True")){
                RenderPage(1);
            }else RefreshStrip();
        }else if(page==0&&libraryRuns!=LibraryRuns()&&!busy)RenderPage(0);
        else RefreshStrip();
        if(manager!=null&&!IsVisible)Show();
    }
    void Go(int p){
        if(state==null||retiring)return;
        if(manager!=null&&p!=1){
            if(p==2)manager.disk=disk;
            if(p==6)manager.appVm=appVm;
            if(p==5)manager.jobName=jobName;
            manager.RestoreManager();manager.Go(p);return;
        }
        Home.LoadPreferences();
        Home.SyncTabs(this);
        if(retiring)return;
        if(p==1&&!tabs.Contains(active))active=tabs.FirstOrDefault();
        RenderPage(p==1&&active==null?0:p);
    }
    void SelectTab(string n){
        if(!tabs.Contains(n)||retiring)return;
        if(page!=1||active!=n||shownRun!=RunToken(n)){
            active=n;RenderPage(1);
        }
        FocusWindow();
    }
    int focusEpoch;
    [DllImport("user32.dll",SetLastError=true)]
    static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    IntPtr HandleOf(){return new WindowInteropHelper(this).Handle;}
    void FinishTransfer(string name,Shell source){
        FocusWindow();
        int ticket=Home.focusEpoch;
        // Restore normal Z order once, after any focus change caused by removing
        // the source tab. Never use Topmost, or reactivate over another app.
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(()=>{
            if(ticket!=Home.focusEpoch||retiring||inTray||Home.exiting||Home.exitApproved||
                !IsVisible||!IsEnabled||WindowState==WindowState.Minimized||page!=1||active!=name)return;
            var foreground=KeyboardCapture.GetForegroundWindow();
            var hwnd=HandleOf();
            if(!check&&foreground!=hwnd&&foreground!=Home.HandleOf()&&
                (source.retiring||foreground!=source.HandleOf()))return;
            const uint noSize=1,noMove=2,noActivate=16,noOwnerZOrder=512;
            SetWindowPos(hwnd,IntPtr.Zero,0,0,0,0,noSize|noMove|noActivate|noOwnerZOrder);
            if(!check&&!IsActive)Activate();
            if(IsActive&&screen!=null&&screen.IsEnabled)screen.Focus();
        }));
    }
    void FocusWindow(){
        Home.focusEpoch++;
        if(inTray)RestoreManager();
        if(!IsVisible)Show();
        if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
        if(!check)Activate();
        if(screen!=null&&screen.IsEnabled&&IsActive)screen.Focus();
    }
    void ShowInstance(string n){
        Home.LoadPreferences();Home.SyncTabs(null);
        var w=HostOf(n);
        if(w!=null){
            if(w.active!=n&&w.recording!=null){w.FocusWindow();w.message.Text="请先按 F9 结束录制，再切换标签。";return;}
            w.SelectTab(n);
        }
    }
    void ToggleLibraryPin(string n){
        if(!Vms.ContainsKey(n))return;
        if(HostOf(n)==null){tabs.Add(n);identities[n]=TabIdentity(n);}
        HostOf(n).TogglePin(n);
    }
    void TogglePin(string n){
        if(!tabs.Contains(n)||retiring||Home.exiting)return;
        if(!Home.pinned.Remove(n))Home.pinned.Add(n);
        Home.SyncTabs(null);Home.SavePins();
    }
    void Retire(){
        if(retiring||manager==null)return;
        retiring=true;manager.detached.Remove(this);Disconnect();Close();
    }
    void CloseGroup(object sender,System.ComponentModel.CancelEventArgs e){
        if(retiring||manager.exitApproved)return;
        e.Cancel=true;
        if(!CanChangeTab()||manager.exiting)return;
        // Closing a secondary window never stops a VM. Defer the actual close
        // until WPF has left its Closing event, preserving the group's order.
        Dispatcher.BeginInvoke(new Action(()=>{
            if(retiring||manager.exitApproved||!CanChangeTab()||manager.exiting)return;
            var current=active;
            Disconnect();
            manager.tabs.AddRange(tabs);tabs.Clear();Retire();
            manager.SavePins();manager.RefreshStrip();
            if(current!=null&&manager.recording==null&&(!manager.Occupied||manager.refreshing))manager.SelectTab(current);
            else manager.FocusWindow();
        }));
    }
    void MoveTab(string name,Shell target,int index=-1,Point? location=null,bool focus=true){
        if(!tabs.Contains(name)||retiring||(focus&&!CanChangeTab())||(!focus&&this!=Home&&Occupied)||recording!=null||
            (target!=null&&(target.retiring||target.Home!=Home||!target.CanChangeTab())))return;
        if(target==this){
            int original=tabs.IndexOf(name);
            if(index>original)index--;
            tabs.Remove(name);tabs.Insert(index<0?tabs.Count:Math.Min(index,tabs.Count),name);
            RefreshStrip();Home.SavePins();return;
        }
        if(target==null)target=Home.NewHost(WindowBounds(location??new Point(Left+48,Top+52)),null,focus);
        bool leaving=active==name&&page==1;
        int old=tabs.IndexOf(name);
        if(leaving)Disconnect();
        tabs.RemoveAt(old);
        target.tabs.Insert(index<0?target.tabs.Count:Math.Min(index,target.tabs.Count),name);
        if(leaving)active=tabs.Count==0?null:tabs[Math.Min(old,tabs.Count-1)];
        if(manager!=null&&tabs.Count==0)Retire();
        else UpdateTabView();
        target.active=name;target.RenderPage(1);
        if(!target.IsVisible&&!target.inTray)target.Show();
        if(focus)target.FinishTransfer(name,this);
        Home.SavePins();
    }
    void SleepDisplay(){
        if(page!=1||viewer==null||recording!=null||busy||androidBusy||exchangeActive)return;
        Disconnect();pane.Child=null;sleepingDisplay=true;
    }
    void WakeDisplay(){
        if(!sleepingDisplay||inTray||WindowState==WindowState.Minimized||retiring)return;
        sleepingDisplay=false;
        if(page==1&&viewer==null&&tabs.Contains(active))RenderPage(1);
    }
    void CloseGroups(){
        if(manager!=null)return;
        if(placementTimer!=null)placementTimer.Stop();
        foreach(var w in detached.ToArray())w.Retire();
    }
}
