using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;
[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly:AssemblyVersion("1.1.2.0")]
[assembly:AssemblyInformationalVersion("1.1.2")]
partial class Shell:Window {
    const string Purple="#663BE6", Ink="#201D33", Muted="#706D84", Soft="#F0ECFF", White="#FFFFFF";
    static Brush B(string s){var b=(SolidColorBrush)new BrushConverter().ConvertFromString(s);b.Freeze();return b;}
    static TextBlock T(string s,double size=15,string color=Ink,bool bold=false){
        return new TextBlock{Text=s,FontSize=size,Foreground=B(color),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
            VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
    }
    static TextBlock I(string glyph,double size=18,string color=Ink){
        var i=T(glyph,size,color);i.FontFamily=new FontFamily("Segoe MDL2 Assets");return i;
    }
    static StackPanel Row(params UIElement[] children){
        var p=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        foreach(var c in children)p.Children.Add(c);return p;
    }
    static StackPanel Col(params UIElement[] children){
        var p=new StackPanel();foreach(var c in children)p.Children.Add(c);return p;
    }
    static Grid Pair(FrameworkElement left,FrameworkElement right,double width=0){
        var g=new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=width>0?new GridLength(width):new GridLength(1,GridUnitType.Star)});
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=width>0?new GridLength(1,GridUnitType.Star):GridLength.Auto});
        Grid.SetColumn(right,1);g.Children.Add(left);g.Children.Add(right);return g;
    }
    static DockPanel StackTop(FrameworkElement top,FrameworkElement main){
        var g=new DockPanel();DockPanel.SetDock(top,Dock.Top);g.Children.Add(top);g.Children.Add(main);return g;
    }
    static Border Box(UIElement inner,string bg=White,int radius=14,int pad=0){
        return new Border{Background=B(bg),CornerRadius=new CornerRadius(radius),Child=inner,Padding=new Thickness(pad)};
    }
    static ScrollViewer Scroll(UIElement v){return new ScrollViewer{Content=v,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};}
    static Button Btn(string name,Action action,string icon="",bool primary=false,bool plain=false) {
        string fg=primary?White:plain?Ink:Purple;
        var content=Row();
        if(icon!="")content.Children.Add(I(icon,17,fg));
        if(name!="")content.Children.Add(T((icon==""?"":"  ")+name,15,fg,true));
        var b=new Button{Content=content,Background=B(primary?Purple:plain?"#00FFFFFF":Soft),HorizontalContentAlignment=HorizontalAlignment.Center};
        b.Click+=(s,e)=>action();return b;
    }
    static Button Tool(string title,string icon,Action action){
        var b=Btn("",action,icon,false,true);b.ToolTip=title;b.Width=42;b.Padding=new Thickness(3);System.Windows.Automation.AutomationProperties.SetName(b,title);return b;
    }
    static BitmapSource Resource(string n,int size=0){
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream(n)){
            var b=new BitmapImage();b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;
            if(size>0)b.DecodePixelWidth=size;
            b.StreamSource=stream;b.EndInit();b.Freeze();return b;
        }
    }
    static readonly BitmapSource art=Resource("Art");
    Image Pic(int index,double width,double height){
        int q=art.PixelWidth/2;
        var src=new CroppedBitmap(art,new Int32Rect(index%2*q+3,index/2*q+3,q-6,q-6));
        return new Image{Width=width,Height=height,Source=src,Stretch=Stretch.UniformToFill};
    }
    static FrameworkElement Dot(string label,bool active){
        var d=Box(null,active?"#2ABC56":"#AAA8B9",5);d.Width=10;d.Height=10;d.VerticalAlignment=VerticalAlignment.Center;
        return Row(d,T("  "+label,14,Muted));
    }
    static FrameworkElement Heading(string title,FrameworkElement right){
        var h=Pair(T(title,30,Ink,true),right);h.Margin=new Thickness(0,20,0,26);return h;
    }
    static FrameworkElement ResponsiveHeading(string title,FrameworkElement tools){
        var label=T(title,30,Ink,true);
        var natural=new Size(Double.PositiveInfinity,Double.PositiveInfinity);
        label.Measure(natural);tools.Measure(natural);
        double inlineWidth=Math.Ceiling(label.DesiredSize.Width+tools.DesiredSize.Width+16);
        var header=Pair(label,tools);
        header.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        header.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        header.Margin=new Thickness(0,20,0,26);
        tools.HorizontalAlignment=HorizontalAlignment.Right;
        header.SizeChanged+=(s,e)=>{
            if(!e.WidthChanged)return;
            bool stacked=e.NewSize.Width<inlineWidth;
            Grid.SetRow(tools,stacked?1:0);Grid.SetColumn(tools,stacked?0:1);
            Grid.SetColumnSpan(tools,stacked?2:1);Grid.SetColumnSpan(label,stacked?2:1);
            tools.Margin=new Thickness(0,stacked?10:0,0,0);
        };
        return header;
    }
    Map inventoryState;
    Map state{get{return Home.inventoryState;}set{Home.inventoryState=value;Home.QueueBootCheck();}}
    Map Vms{get{return state.Obj("instances");}}
    Map Vols{get{return state.Obj("volumes");}}
    bool Running(string id){return Vms.Obj(id).Obj("run")!=null;}
    int page;
    string active,disk;
    Viewer viewer;
    readonly Border pane=Box(null,"#FCFBFF",20,26);
    readonly TextBlock message=T("",14,Muted);
    readonly StackPanel nav=Col(),settingsNav=Col();
    readonly Grid root=new Grid();
    bool busy,full,check;
    string captures;
    readonly DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(4)};
    static void Png(BitmapSource img,string path){
        var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(img));using(var f=File.Create(path))enc.Save(f);
    }
    [STAThread]static int Main(string[] argv) {
        if(argv.Length==4&&argv[0]=="--prepare")return Media.Offline(argv);
        bool smoke=argv.Contains("--window-check");bool self=argv.Contains("--ui-check")||smoke;
        try{
            var app=new Application();
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Styles"))
                app.Resources=(ResourceDictionary)System.Windows.Markup.XamlReader.Load(stream);
            var win=new Shell();
            if(argv.Length>0&&argv[0]=="--launch"){
                if(argv.Length!=4)throw new ArgumentException("快捷方式参数不完整。");
                ValidateApp(argv[1],argv[2],argv[3]);win.pendingLaunch=argv;
            }
            if(smoke){
                win.Opacity=0;win.ShowInTaskbar=false;win.ShowActivated=false;win.check=true;
                var t=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
                int ticks=0,step=0;
                t.Tick+=(s,e)=>{
                    if(++ticks>120){app.Shutdown(3);return;}
                    if(win.state==null||win.busy)return;
                    if(step==0)win.Go(2);
                    else if(step==1)win.Go(3);
                    else if(step==2)win.Go(4);
                    else if(step==3)win.Go(5);
                    else if(step==4)win.Go(10);
                    else if(step==5)win.Go(0);
                    else{t.Stop();app.Shutdown(0);}
                    step++;
                };
                t.Start();return app.Run(win);
            }
            if(self){win.Test(argv);return 0;}
            return RunManager(app,win,argv);
        }catch(Exception e){
            if(self)Console.Error.WriteLine(e);
            else MessageBox.Show(e.Message,"Violet");
            return 1;
        }
    }
    Shell(Shell parent=null){
        manager=parent;
        if(parent!=null){check=parent.check;prefs=parent.prefs;preferencesPath=parent.preferencesPath;page=1;}
        Title="Violet";Width=1060;Height=724;MinWidth=790;MinHeight=585;WindowStartupLocation=WindowStartupLocation.CenterScreen;
        FontFamily=new FontFamily("Microsoft YaHei UI, Segoe UI");FontSize=15;
        UseLayoutRounding=true;TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        root.Background=Background=B("#F2EFFF"); Icon=Resource("Mark",96);
        var title=TitleStrip(this,true,true);
        DockPanel.SetDock(settingsNav,Dock.Bottom);
        var sidebar=new DockPanel{Margin=new Thickness(14,12,14,12)};sidebar.Children.Add(settingsNav);sidebar.Children.Add(Scroll(nav));
        pane.Margin=new Thickness(0,1,12,12);
        if(manager!=null){MinWidth=480;MinHeight=320;}
        root.Children.Add(StackTop(title,manager==null?(FrameworkElement)Pair(sidebar,pane,178):pane));Content=root;
        InstallMappingEvents();
        resourceTimer.Tick+=(s,e)=>SampleResources();
        sampleTimer.Tick+=(s,e)=>RecordTick();
        if(manager==null){
            Loaded+=(s,e)=>{if(!check)InstallTray();Refresh();timer.Start();};
            Closing+=OnClosing;
        }else Closing+=CloseGroup;
        Activated+=(s,e)=>Home.QueueBootCheck();
        StateChanged+=(s,e)=>{
            if(WindowState==WindowState.Minimized)SleepDisplay();
            else WakeDisplay();
        };
        Closed+=(s,e)=>{StopBootWatchers();timer.Stop();CancelDrag();CloseGroups();DisposeTray();Disconnect();};
        int idleTicks=0;
        timer.Tick+=(s,e)=>{
            if(state==null||exiting||Hosts.Any(w=>w.Occupied||w.dragButton!=null||w.draggingInstance))return;
            if(!Vms.Keys.Any(Running)&&(pinned.Count==0||++idleTicks<4))return;
            idleTicks=0;Refresh(true);
        };
        PreviewMouseDown+=(s,e)=>Home.focusEpoch++;
        PreviewKeyUp+=(s,e)=>{if(confined)e.Handled=true;};
        PreviewKeyDown+=(s,e)=>{
            Home.focusEpoch++;
            if(dragButton!=null&&e.Key==Key.Escape){CancelDrag();e.Handled=true;return;}
            if(confined){
                // Escape is the only local command in exclusive mode.
                if(e.Key==Key.Escape||e.SystemKey==Key.Escape)ReleaseCursor();
                e.Handled=true;return;
            }
            if(e.Key==Key.Tab&&(Keyboard.Modifiers&ModifierKeys.Control)!=0&&tabs.Count>0){
                e.Handled=true;
                if(!e.IsRepeat&&CanChangeTab()){
                    bool back=(Keyboard.Modifiers&ModifierKeys.Shift)!=0;
                    int at=page==1?tabs.IndexOf(active):back?0:-1;
                    SelectTab(tabs[(at+tabs.Count+(back?-1:1))%tabs.Count]);
                }
                return;
            }
            if(MappingShortcut(e)){e.Handled=true;return;}
            if(e.Key==Key.V && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift) &&
               page==1&&viewer!=null&&screen!=null&&screen.IsKeyboardFocused&&Persistent(active)&&!Paused(active)){
                e.Handled=true;
                if(e.IsRepeat||busy||androidBusy)return;
                try{
                    string clip=Clipboard.GetText(TextDataFormat.UnicodeText);
                    if(clip.Length==0){message.Text="剪贴板中没有文字。";return;}
                    if(clip.Length>16384){message.Text="剪贴板内容太长，请先选取较短的一段。";return;}
                    SetText(active,clip);
                }catch(Exception ex){Error(ex);}
                return;
            }
            if(e.Key==Key.F8&&Keyboard.Modifiers==ModifierKeys.None&&page==1&&viewer!=null){
                e.Handled=true;if(!e.IsRepeat)TogglePerformance();return;
            }
            if(e.Key==Key.F9&&page==1&&viewer!=null){e.Handled=true;ToggleRecord();}else if(e.Key==Key.F11&&page==1){e.Handled=true;if(!e.IsRepeat)Fullscreen();}else if(e.Key==Key.F5&&!full&&!androidBusy){e.Handled=true;Refresh();}};
    }
    Button NavButton(string label,string icon,int p){
        var b=Btn(label,()=>Go(p),icon,false,true);foreach(TextBlock tx in ((StackPanel)b.Content).Children)tx.FontSize=16;b.HorizontalContentAlignment=HorizontalAlignment.Left;
        if(p==11){
            var row=(StackPanel)b.Content;
            row.Children.RemoveAt(0);row.Children.Insert(0,VioLogo(19));
        }
        b.FocusVisualStyle=null;b.Tag="Navigation";
        b.Height=42;b.Margin=new Thickness(0,0,0,3);
        if(page==p||(page==7&&p==4)||(page==10&&p==0)){b.Background=B("#E3DBFF");foreach(var t in ((StackPanel)b.Content).Children.OfType<TextBlock>())t.Foreground=B(Purple);}
        return b;
    }
    void Disconnect(){
        redrawTools=null;StopMapping();mappingButton=captureButton=null;resourceTimer.Stop();EndRecording();
        if(full)Fullscreen();
        if(viewer!=null){viewer.Dispose();viewer=null;}
        screen=null;viewport=null;performancePanel=null;performanceText=null;
        displayMetrics=null;displayBirth=displayName=null;
    }
    void RenderPage(int p){
        if(state==null)return;
        if(page==9){
            mediaScroll=null;
            foreach(var job in mediaJobs.Values)job.Caption=null;
        }
        Disconnect();sleepingDisplay=false;page=p;message.Text="";
        if(p==0){libraryRuns=LibraryRuns();Home.QueueBootCheck();}
        shownName=p==1?active:null;shownRun=p==1&&active!=null?RunToken(active):null;
        pane.Padding=new Thickness(p==1?12:26);
        pane.Margin=new Thickness(manager==null?0:10,1,12,12);
        RefreshStrip();
        settingsNav.Children.Clear();settingsNav.Children.Add(NavButton("设置","\uE713",3));
        nav.Children.Clear();
        nav.Children.Add(T("工作区",12,Muted,true).Space(14,0,0,5));
        nav.Children.Add(NavButton("实例","\uE7F8",0));
        nav.Children.Add(NavButton("应用","\uE71D",6));
        nav.Children.Add(NavButton("VioDroid","\uE8EA",11));
        nav.Children.Add(T("资源",12,Muted,true).Space(14,10,0,5));
        nav.Children.Add(NavButton("虚拟磁盘","\uEDA2",2));
        nav.Children.Add(NavButton("镜像中心","\uE896",9));
        nav.Children.Add(NavButton("快照","\uE81C",4));
        nav.Children.Add(T("工具",12,Muted,true).Space(14,10,0,5));
        nav.Children.Add(NavButton("资源监控","\uE9D9",8));
        nav.Children.Add(NavButton("命令台","\uE756",5));
        var host=state.Obj("host");
        bool whp=Convert.ToBoolean(host["whp"]);
        var bar=Pair(Row(Dot(whp?"WHP 就绪":"WHP 不可用",whp)),Tool("刷新  F5","\uE72C",()=>Refresh()));
        var body=p==0?Library():p==1?ConsolePage():p==2?Storage():p==4?Checkpoints():p==5?Commands():p==6?AppPage():p==7?Backups():p==8?MonitorPage():p==9?MediaPage():p==10?MultiPage():p==11?VioPage():Settings();
        var layout=new DockPanel();DockPanel.SetDock(message,Dock.Bottom);DockPanel.SetDock(bar,Dock.Top);
        pane.Child=null;
        if(message.Parent!=null)((Panel)message.Parent).Children.Remove(message);
        layout.Children.Add(message);if(p!=1)layout.Children.Add(bar);layout.Children.Add(body);pane.Child=layout;
    }
    async void Refresh(bool quiet=false){
        if(busy||exiting||retiring||Hosts.Any(w=>w!=this&&w.busy))return;refreshing=busy=true;
        try{
            bool initial=state==null;
            var console=Hosts.FirstOrDefault(w=>w.IsActive&&w.page==1)??(page==1?this:null);
            string statusName=console==null?null:console.active;
            var next=await Task.Run(()=>Bridge.Call("inventory",statusName==null?null:new{name=statusName}));
            bool same=quiet&&page!=1&&state!=null&&new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(next)==new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(state);
            bool pauseChanged=page==1&&active!=null&&Paused(active)!=(next.Obj("instances").Obj(active).Obj("run").S("paused")=="True");
            state=next;
            if(page==0&&libraryRuns!=LibraryRuns())same=false;
            Home.LoadPreferences();Home.SyncTabs(this);
            if(retiring)return;
            RefreshStrip();
            if(!pauseChanged&&page==1&&viewer!=null&&SameDisplay(next)&&tabs.Contains(active)){
                if(!quiet)ReconnectDisplay();
            }else if(quiet&&page==1)UpdateTabView();
            else if(!(quiet&&(same||page==11))&&!(quiet&&page==5&&(jobBusy||Keyboard.FocusedElement is TextBox))){
                if(page==1&&!tabs.Contains(active))active=tabs.FirstOrDefault();
                RenderPage(page==1&&active==null?0:page);
            }
            if(initial&&!check&&prefs.AutoCheck)CheckUpdates(true);
        }catch(Exception e){if(state==null&&!check)RecoveryPage(e);else Error(e);}finally{refreshing=busy=false;}
        if(pendingLaunch!=null&&state!=null){
            var launch=pendingLaunch;pendingLaunch=null;OpenApp(launch[1],launch[2],launch[3]);
        }
    }
    void Error(Exception e){if(check)throw new Exception("UI validation failed",e);MessageBox.Show(this,e.Message,"Violet",MessageBoxButton.OK,MessageBoxImage.Warning);}
    async void Run(string op,object args,string note,int next=-1,string startName=null){
        if(busy||Home.exiting||Hosts.Any(w=>w!=this&&w.busy)){message.Text="正在刷新，请稍后重试。";return;}busy=true;message.Text=op=="volume_create"&&((Map)args).ContainsKey("ext4_iso")?"正在初始化新的 ext4 磁盘…":op=="instance_create"&&((Map)args).ContainsKey("profile")?"正在离线安装 Alpine，请稍候…":"正在处理…";pane.IsEnabled=false;
        try{
            var result=await Task.Run(()=>Bridge.Call(op,args));
            state=await Task.Run(()=>Bridge.Call("inventory"));
            if(op=="instance_start"&&startName!=null){
                var name=startName;
                var existing=HostOf(name);
                if(existing==null&&Running(name)&&!Home.identities.ContainsKey(name)){
                    tabs.Add(name);Home.identities[name]=TabIdentity(name);
                }
                ShowInstance(name);
                if(HostOf(name)!=this&&!retiring&&page!=1)Go(page);
            }else Go(next<0?page:next);
            string setup=result.S("linux_setup_notice");
            message.Text=setup!=""?"Linux 桌面集成未完成。":op=="host_probe"?"WHP 自检通过    AX = "+result.S("ax"):note;
            if(setup!=""&&!check)MessageBox.Show(this,setup,"Violet · Linux 桌面集成",MessageBoxButton.OK,MessageBoxImage.Information);
        }catch(Exception e){message.Text="操作未完成";Error(e);}
        finally{pane.IsEnabled=true;busy=false;}
    }
    string RootPath{get{return state.S("root");}}
    void Folder(string dir){
        try{Process.Start(new ProcessStartInfo(Path.Combine(RootPath,dir)){UseShellExecute=true});}catch(Exception e){Error(e);}
    }
    FrameworkElement Settings(){
        var v=Col(Heading("设置",T("Violet   1.1.2",14,Muted)));
        var close=new ComboBox{ItemsSource=new[]{"最小化到系统托盘","退出 Violet"},SelectedIndex=prefs.ExitOnClose?1:0,Width=202,VerticalAlignment=VerticalAlignment.Center};
        close.SelectionChanged+=(s,e)=>{prefs.ExitOnClose=close.SelectedIndex==1;SavePreferences();};
        v.Children.Add(T("窗口与操作",17,Ink,true).Space(0,0,0,10));
        v.Children.Add(Box(Pair(Col(T("点击关闭按钮时",16,Ink,true),T("托盘图标右键可打开实例或彻底退出",13,Muted).Space(0,4,0,0)),close),White,12,16).Space(0,0,0,8));
        var placement=new ComboBox{ItemsSource=new[]{"Mac 排布 · 左侧","Windows 排布 · 右侧"},SelectedIndex=prefs.WindowsButtons?1:0,Width=202,VerticalAlignment=VerticalAlignment.Center};
        placement.SelectionChanged+=(s,e)=>{prefs.WindowsButtons=placement.SelectedIndex==1;foreach(var w in Hosts)w.positionButtons(prefs.WindowsButtons);SavePreferences();};
        v.Children.Add(Box(Pair(Col(T("窗口控制按键",16,Ink,true),T("保留彩色圆钮，切换位置与顺序",13,Muted).Space(0,4,0,0)),placement),White,12,16).Space(0,0,0,8));
        v.Children.Add(Box(Pair(Col(T("运行窗口工具栏",16,Ink,true),T("选择常用按钮、位置和状态信息",13,Muted).Space(0,4,0,0)),Btn("自定义",CustomizeTools,"\uE713")),White,12,16).Space(0,0,0,8));
        v.Children.Add(T("运行环境",17,Ink,true).Space(0,16,0,10));
        v.Children.Add(new WrapPanel{Children={Btn("环境与镜像",()=>Go(9),"\uE896"),Btn("硬件自检",()=>Run("host_probe",null,"")).Space(8,0,8,0),Btn("版本更新",UpdateOptions,"\uE895"),Btn("故障诊断",Diagnostics,"\uE9D9").Space(8,0,0,0)}}.Space(0,0,0,12));
        foreach(var pair in new[]{"qemu","emulator","adb"}) {
            var s=state.Obj("host").S(pair);
            v.Children.Add(Box(Pair(T(pair.ToUpperInvariant(),15,Ink,true),T(s==""?"未配置":s,14,Muted),120),White,10,15).Space(0,0,0,8));
        }
        v.Children.Add(Box(Pair(Col(T("内嵌显示",16,Ink,true),T((prefs.Light?"轻量 16 位":prefs.DemandFrames?"兼容模式":prefs.Compact?"Android 13 · 长边 960":prefs.FullStream?"Android 13 · 原始分辨率":"Android 13 · 长边 1280")+"    ·    "+(prefs.Limit==0?"不限帧率":prefs.Limit+" 帧 / 秒"),13,Muted).Space(0,4,0,0)),Btn("显示设置",DisplayOptions,"\uE7F4")),White,10,15));
        v.Children.Add(T("本地工作区",18,Ink,true).Space(0,22,0,8));v.Children.Add(T(RootPath,14,Muted));
        v.Children.Add(Row(Btn("打开镜像目录",()=>Folder("images")),Btn("截图目录",()=>Folder("screens")).Space(10,0,10,0),Btn("录制目录",()=>{Directory.CreateDirectory(Path.Combine(RootPath,"recordings"));Folder("recordings");}).Space(0,0,10,0)).Space(0,18,0,12));
        v.Children.Add(T("运行窗口 → 文件互通，传文件夹或复制文本。Ctrl + Shift + V 预览并替换 Android 输入框文字。",14,Muted).Space(0,12,0,6));
        v.Children.Add(Btn("关闭全部实例并退出",QuitManager,"\uE7E8").Space(0,18,0,12));
        return Scroll(v);
    }
    void Capture(string name){
        root.Measure(new Size(Width,Height));root.Arrange(new Rect(0,0,Width,Height));root.UpdateLayout();
        if(captures==null)return;
        var bmp=new RenderTargetBitmap((int)Width,(int)Height,96,96,PixelFormats.Pbgra32);bmp.Render(root);
        Png(bmp,Path.Combine(captures,name+".png"));
    }
    void CaptureForm(Form f,string name){
        var body=(FrameworkElement)f.Content;
        int w=(int)f.Width;
        body.Measure(new Size(w,700));
        int h=(int)Math.Ceiling(body.DesiredSize.Height);
        if(h<100||h>700)throw new InvalidDataException("Unexpected dialog dimensions.");
        body.Arrange(new Rect(0,0,w,h));body.UpdateLayout();
        var bmp=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen())dc.DrawRectangle(f.Background,null,new Rect(0,0,w,h));
        bmp.Render(visual);bmp.Render(body);Png(bmp,Path.Combine(captures,name+".png"));
        f.Close();
    }
    void Test(string[] args){
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher));
        check=true;state=Bridge.Call("inventory");
        if(args.Length>1){captures=Path.GetFullPath(args[1]);Directory.CreateDirectory(captures);}
        Go(9);Capture("media");if(captures!=null)CreateInstance();Go(0);Capture("instances");prefs.ListView=!prefs.ListView;Go(0);Capture("list");prefs.ListView=!prefs.ListView;disk=Vols.Keys.FirstOrDefault(k=>Vols.Obj(k).S("kind")=="shared");Go(2);Capture("storage");Go(3);Capture("settings");Go(4);Capture("checkpoints");Go(7);Capture("backups");Go(5);Capture("commands");
        Go(8);
        for(int k=0;k<4;k++){if(k>0)System.Threading.Thread.Sleep(180);ShowResources(Bridge.Call("resource_usage"));}
        Capture("resources");
        active=args.Length>2?args[2]:null;
        if(active!=null&&Persistent(active)){
            appVm=active;Go(6);Capture("loading");
            var tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
            var appFrame=new DispatcherFrame();int attempts=0;
            tick.Tick+=(s,e)=>{if(!loadingCatalog||++attempts>=150){tick.Stop();appFrame.Continue=false;}};
            tick.Start();Dispatcher.PushFrame(appFrame);
            if(loadingCatalog||message.Text!="")throw new InvalidDataException("Catalog validation failed: "+message.Text);
            Capture("apps");
            if(args.Length>3&&captures!=null){
                using(var plan=PackagePlan.Inspect(new[]{args[3]}))CaptureForm(PackageDialog(active,plan,!Running(active)),"installer");
                CaptureForm(CompatibilityForm(active,Bridge.Call("android_info",new{name=active},active)),"compatibility");
                string[] paths=Bridge.Call("guest_files",new{name=active,if_disk_id=DiskId(active)},active).Items("paths").Cast<string>().ToArray();
                System.Collections.Generic.List<CheckBox> rows;CheckBox keep;TextBox manual;
                var picker=FileDialog(active,paths,out rows,out keep,out manual);
                if(rows.Count>0)rows[0].IsChecked=true;
                CaptureForm(picker,"receive");
            }
        }
        if(active!=null||!Vms.Keys.Any(Running))Go(1);
        if(active!=null){
            var frame=new DispatcherFrame();
            var delay=new DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
            delay.Tick+=(s,e)=>{delay.Stop();frame.Continue=false;};delay.Start();
            Dispatcher.PushFrame(frame);
            if(viewer==null||screen.Source==null||message.Text!="")throw new InvalidDataException("Display validation failed: "+message.Text);
        }
        if(page==1)Capture("viewer");
        if(captures!=null){
            CaptureForm(ToolbarForm(),"toolbar");
            if(Vms.Count!=0){
                Func<Map> collect;
                CaptureForm(MachineForm(active??Vms.Keys.First(),out collect),"machine");
            }
            if(redrawTools!=null){
                prefs.ToolsOnSide=true;redrawTools();Capture("viewer-side");
                prefs.ToolsOnSide=false;redrawTools();
            }
        }
        if(active!=null&&captures!=null){
            using(var recorder=new Recorder((BitmapSource)screen.Source,Path.Combine(captures,"check-"+Guid.NewGuid().ToString("N")+".avi"))){
                var frame=new DispatcherFrame();
                var tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(80)};
                int samples=0;
                tick.Tick+=(s,e)=>{if(!recorder.Sample((BitmapSource)screen.Source)||++samples>14){tick.Stop();frame.Continue=false;}};
                tick.Start();Dispatcher.PushFrame(frame);
            }
        }
        Disconnect();
        if(active!=null){
            prefs.Light=!prefs.Light;prefs.Limit=30;Go(1);
            var frame=new DispatcherFrame();
            var delay=new DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
            delay.Tick+=(s,e)=>{delay.Stop();frame.Continue=false;};delay.Start();
            Dispatcher.PushFrame(frame);
            if(viewer==null||screen.Source==null||message.Text!="")throw new InvalidDataException("Second pixel format validation failed: "+message.Text);
            Capture("viewer-alternate");Disconnect();
        }
        Width=790;Height=585;Go(0);Capture("compact");
    }
}
static class Layout {
    public static T Space<T>(this T e,double a,double b,double c,double d) where T:FrameworkElement {e.Margin=new Thickness(a,b,c,d);return e;}
}
