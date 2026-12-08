using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

partial class Shell {
    sealed class ForegroundApp {
        public string Package;
        public int Width,Height;
        public static ForegroundApp Read(string name,string disk){
            var status=Bridge.Call("app_foreground",new{name,if_disk_id=disk,details="keymap"},name);
            if(status.S("touch")!="True")throw new InvalidOperationException("请关停并重新启动 Android 实例，以加载多点触控服务。");
            string pkg=status.S("package");
            if(string.IsNullOrEmpty(pkg))throw new InvalidOperationException("请打开要设置键位的应用，再按 F7。");
            ValidateApp(name,pkg,disk);
            string[] size=status.S("size").Split('x');
            int w,h;
            if(size.Length!=2||!int.TryParse(size[0],out w)||!int.TryParse(size[1],out h)||w<1||h<1||w>8192||h>8192)
                throw new InvalidDataException("无法读取 Android 逻辑分辨率。");
            return new ForegroundApp{Package=pkg,Width=w,Height=h};
        }
    }
    readonly DispatcherTimer mappingTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(1100)};
    bool mappingBusy,editing,confined;
    int mappingEpoch;
    string appliedKey;
    ForegroundApp foreground;
    Button mappingButton,captureButton;
    string ProfileFolder(){return Path.Combine(RootPath,"keymaps",DiskId(active));}
    string ProfileFile(string pkg){
        // Package strings never become filesystem components.
        using(var sha=SHA256.Create()){
            string token=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(pkg))).Replace("-","");
            return Path.Combine(ProfileFolder(),token+".json");
        }
    }
    bool CanMap(){return page==1&&viewer!=null&&viewer.HasFrame&&screen!=null&&screen.IsEnabled&&Persistent(active)&&!Paused(active);}
    void InstallMappingEvents(){
        captureWatch.Tick+=(s,e)=>{
            if(!confined||!IsActive||!CanCapture()||!screen.IsKeyboardFocused||
                KeyboardCapture.GetForegroundWindow()!=new System.Windows.Interop.WindowInteropHelper(this).Handle)ReleaseCursor();
        };
        mappingTimer.Tick+=(s,e)=>PollMappings();
        Activated+=(s,e)=>PollMappings();
        Deactivated+=(s,e)=>{
            ReleaseCursor();if(viewer!=null)viewer.ReleaseInput();
            if(!editing&&appliedKey!=null){mappingEpoch++;ApplyMapping(null,null);}
        };
        LocationChanged+=(s,e)=>ReleaseCursor();
        SizeChanged+=(s,e)=>ReleaseCursor();
        StateChanged+=(s,e)=>ReleaseCursor();
    }
    void StartMapping(){
        if(!CanMap()||!Directory.Exists(ProfileFolder()))return;
        try{if(!Directory.EnumerateFiles(ProfileFolder(),"*.json").Any())return;}catch(IOException){return;}catch(UnauthorizedAccessException){return;}
        mappingTimer.Start();PollMappings();
    }
    void StopMapping(){
        mappingEpoch++;mappingTimer.Stop();ReleaseCursor();
        appliedKey=null;foreground=null;
    }
    void ApplyMapping(ForegroundApp app,KeyProfile profile){
        foreground=app;appliedKey=app==null?null:app.Package;
        bool on=profile!=null&&profile.Enabled&&profile.Items.Count>0;
        if(viewer!=null)viewer.Bind(on?profile:null,app==null?0:app.Width,app==null?0:app.Height);
        if(mappingButton!=null){
            mappingButton.Background=B(on?"#DCD1FF":Soft);
            mappingButton.ToolTip="键鼠映射  ·  F7 编辑  ·  F6 开关"+(app==null?"":"\n"+app.Package+"   "+(on?"已启用":"未启用"));
        }
    }
    async void PollMappings(){
        if(confined||!mappingTimer.IsEnabled||!CanMap()||(!IsActive&&!check)||editing||busy||mappingBusy||androidBusy||exchangeActive)return;
        mappingBusy=true;
        string name=active,id=DiskId(name);int version=mappingEpoch;
        try{
            var app=await Task.Run(()=>ForegroundApp.Read(name,id));
            if(version!=mappingEpoch||!CanMap()||editing||confined)return;
            if(appliedKey!=app.Package||foreground.Width!=app.Width||foreground.Height!=app.Height){
                ReleaseCursor();ApplyMapping(app,KeyProfile.Load(ProfileFile(app.Package)));
            }
        }catch(Exception){
            // Unknown foreground (including the lock screen) must not inherit a game's controls.
            if(version==mappingEpoch&&appliedKey!=null){ReleaseCursor();ApplyMapping(null,null);}
        }finally{mappingBusy=false;}
    }
    async void EditMapping(bool toggle){
        if(editing||androidBusy||busy||exchangeActive)return;
        if(!CanMap()){message.Text="请等待 Android 画面就绪。";return;}
        editing=true;ReleaseCursor();viewer.ReleaseInput();
        string name=active,id=DiskId(active);int version=++mappingEpoch;
        try{
            while(mappingBusy&&version==mappingEpoch)await Task.Delay(25);
            if(version!=mappingEpoch)return;
            var app=await Task.Run(()=>ForegroundApp.Read(name,id));
            if(version!=mappingEpoch||!CanMap())return;
            string file=ProfileFile(app.Package);
            var profile=KeyProfile.Load(file);
            if(toggle){
                if(profile.Items.Count==0){message.Text="此应用还没有映射，按 F7 添加。";return;}
                profile.Enabled=!profile.Enabled;
            }else{
                var dialog=new KeyEditor(this,app.Package,profile,(BitmapSource)screen.Source,app.Width,app.Height);
                if(dialog.ShowDialog()!=true)return;
            }
            if(version!=mappingEpoch||!CanMap())return;
            profile.Save(file);
            ApplyMapping(null,null);
            var current=await Task.Run(()=>ForegroundApp.Read(name,id));
            if(version!=mappingEpoch||!CanMap())return;
            ApplyMapping(current,current.Package==app.Package?profile:KeyProfile.Load(ProfileFile(current.Package)));
            message.Text=app.Package+"   ·   "+(profile.Items.Count==0?"已清空键位":profile.Enabled?"已启用 "+profile.Items.Count+" 个键位，F6 暂停":"映射已关闭，F6 启用");
        }catch(Exception e){if(version==mappingEpoch)Error(e);}
        finally{
            editing=false;
            if(version==mappingEpoch&&CanMap()){screen.Focus();StartMapping();}
        }
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct CursorBounds{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll",EntryPoint="ClipCursor")]
    static extern bool RestrictCursor(ref CursorBounds rect);
    [DllImport("user32.dll",EntryPoint="ClipCursor")]
    static extern bool FreeCursor(IntPtr empty);
    internal static CursorBounds CursorRect(Point a,Point b){
        return new CursorBounds{Left=(int)Math.Ceiling(a.X),Top=(int)Math.Ceiling(a.Y),
            Right=(int)Math.Floor(b.X),Bottom=(int)Math.Floor(b.Y)};
    }
    static bool ClipWindow(CursorBounds? area){
        if(!area.HasValue)return FreeCursor(IntPtr.Zero);
        var rect=area.Value;return RestrictCursor(ref rect);
    }
    Func<CursorBounds?,bool> applyClip=ClipWindow;
    KeyboardCapture keyboardCapture;
    bool clipped;
    readonly DispatcherTimer captureWatch=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
    bool CanCapture(){return page==1&&viewer!=null&&viewer.HasFrame&&screen!=null&&screen.IsEnabled&&!Paused(active);}
    void ReleaseCursor(){
        if(!confined&&!clipped)return;
        captureWatch.Stop();
        if(keyboardCapture!=null){keyboardCapture.Dispose();keyboardCapture=null;}
        confined=false;
        if(captureButton!=null)captureButton.Background=B(Soft);
        if(viewer!=null)viewer.ReleaseInput();
        UpdateInputHint();
        if(clipped&&!applyClip(null)){
            message.Text="键盘已释放，正在重试释放鼠标。";captureWatch.Start();return;
        }
        clipped=false;
        if(recording==null)message.Text="已释放键鼠";
    }
    void ToggleCursor(){
        if(confined||clipped){ReleaseCursor();return;}
        if(!CanCapture()||!IsActive||editing||!screen.Focus()||!screen.IsKeyboardFocused)return;
        var src=(BitmapSource)screen.Source;
        var r=KeyProfile.Fit(screen.ActualWidth,screen.ActualHeight,src.PixelWidth,src.PixelHeight);
        CaptureArea(CursorRect(screen.PointToScreen(r.TopLeft),screen.PointToScreen(r.BottomRight)));
    }
    void CaptureArea(CursorBounds rect){
        if(confined||clipped||!CanCapture()||rect.Right<=rect.Left||rect.Bottom<=rect.Top)return;
        viewer.ReleaseInput();mappingEpoch++;
        var target=viewer;
        if(!check){
            var handle=new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if(!IsActive||!screen.IsKeyboardFocused||KeyboardCapture.GetForegroundWindow()!=handle)return;
            KeyboardCapture session=null;
            session=new KeyboardCapture(handle,target.CapturedScan,()=>Dispatcher.BeginInvoke(DispatcherPriority.Send,
                new Action(()=>{if(keyboardCapture==session)ReleaseCursor();})));
            if(!session.Start()){session.Dispose();message.Text="无法捕获键盘，未锁定鼠标。";return;}
            keyboardCapture=session;
        }
        if(!applyClip(rect)){
            if(keyboardCapture!=null){keyboardCapture.Dispose();keyboardCapture=null;}
            target.ReleaseInput();message.Text="无法限制鼠标，已释放键盘。";return;
        }
        clipped=confined=true;
        if(!check)captureWatch.Start();
        if(captureButton!=null)captureButton.Background=B("#DCD1FF");
        UpdateInputHint();
        if(recording==null)message.Text="全局捕获已开启，按 Esc 释放键鼠。";
    }
    bool MappingShortcut(KeyEventArgs e){
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        if(confined&&key==Key.Escape){ReleaseCursor();return true;}
        if(page!=1||viewer==null||Keyboard.Modifiers!=ModifierKeys.None)return false;
        if(key==Key.F10){if(!e.IsRepeat)ToggleCursor();return true;}
        if(!Persistent(active)||(key!=Key.F6&&key!=Key.F7))return false;
        if(!e.IsRepeat)EditMapping(key==Key.F6);
        return true;
    }
}
