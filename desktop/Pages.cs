using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Shell {
    static bool IsAndroidIso(string image){
        return CoverIndex(image,false,false)==0;
    }
    static bool AlpineVirtMedia(string iso){
        return iso.Equals("alpine-virt.iso",StringComparison.OrdinalIgnoreCase)||
            (iso.StartsWith("alpine-virt-",StringComparison.OrdinalIgnoreCase)&&iso.EndsWith(".iso",StringComparison.OrdinalIgnoreCase));
    }
    bool Alpine(string n){return Vms.Obj(n).S("alpine")=="True";}
    bool LinuxFiles(string n){
        var vm=Vms.Obj(n);
        return vm.S("kind")=="linux"&&vm.S("desktop_files")=="True"&&vm.S("desktop_setup")=="ready";
    }
    Image screen;
    WindowState previous;
    Panel screenHost;
    Grid viewport;
    Border overlay,performancePanel;
    TextBlock performanceText;
    bool showPerformance;
    void TogglePerformance(){
        if(performancePanel==null)return;
        showPerformance=!showPerformance;
        performancePanel.Visibility=showPerformance?Visibility.Visible:Visibility.Collapsed;
        if(showPerformance&&viewer!=null&&viewer.HasFrame)performanceText.Text=viewer.PerformanceText??"正在统计画面…";
        screen.Focus();
    }
    Border inputHint;
    void UpdateInputHint(){
        if(inputHint!=null&&inputHint.Parent is Panel)((Panel)inputHint.Parent).Children.Remove(inputHint);
        inputHint=null;
        if(viewport==null||(!full&&!confined))return;
        string hint=confined?(full?"先按 Esc 释放键鼠，再按 F11 退出全屏":"全局捕获中 · 按 Esc 释放键鼠"):"按 F11 退出全屏";
        inputHint=Box(T(hint,13,White,true),"#D0241F3B",10);
        inputHint.Padding=new Thickness(14,8,14,8);inputHint.Margin=new Thickness(12);
        inputHint.HorizontalAlignment=HorizontalAlignment.Right;inputHint.VerticalAlignment=VerticalAlignment.Top;
        inputHint.IsHitTestVisible=false;Panel.SetZIndex(inputHint,3);viewport.Children.Add(inputHint);
    }
    void Fullscreen(){
        if(screen==null||viewer==null)return;
        SwitchFullscreen();
    }
    void SwitchFullscreen(){
        ReleaseCursor();
        if(!full){
            previous=WindowState;screenHost=(Panel)viewport.Parent;screenHost.Children.Remove(viewport);
            overlay=Box(viewport,"#090812",0);
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(overlay,true);
            root.Children.Add(overlay);WindowState=WindowState.Maximized;
        }else{
            overlay.Child=null;root.Children.Remove(overlay);screenHost.Children.Add(viewport);WindowState=previous;overlay=null;screenHost=null;
        }
        full=!full;UpdateInputHint();screen.Focus();
    }
    void Launch(string name){
        if(!Vms.ContainsKey(name)||busy||Home.exiting||retiring)return;
        if(Running(name)){ShowInstance(name);return;}
        if(BootStage(name)=="pending"&&Vms.Obj(name).Obj("boot").S("next")=="auto"){
            ReviewInstallation(name,true);return;
        }
        bool avd=Vms.Obj(name)["avd"]!=null;
        Run("instance_start",new{name,display=avd?"window":"embedded"},avd?"已启动 Android Emulator 独立窗口。":"",1,name);
    }
    bool Confirm(string note){return MessageBox.Show(this,note,"Violet",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)==MessageBoxResult.OK;}
    void Stop(string name){
        bool live=!Persistent(name)&&Vms.Obj(name).S("kind")=="android"&&Vms.Obj(name)["iso"]!=null;
        if(live&&!Confirm("结束 Android Live？此会话中的应用和数据会丢失。"))return;
        Run("instance_stop",new{name,if_birth=Vms.Obj(name).Obj("run").S("born")},live?"已请求退出。":Persistent(name)?"Android 正在保存数据并关机。":"已请求关机。");
    }
    string instanceFilter="";
    bool editingInstanceOrder;
    static bool ContainsQuery(string value,string query){
        return value!=null&&value.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
    }
    static Border SearchField(string prompt,string tooltip,string value,double width,out TextBox entry){
        var input=new TextBox{Text=value,Width=width,BorderThickness=new Thickness(0),Background=Brushes.Transparent,
            VerticalContentAlignment=VerticalAlignment.Center,ToolTip=tooltip};
        System.Windows.Automation.AutomationProperties.SetName(input,prompt);
        var placeholder=T(prompt,13,Muted);placeholder.IsHitTestVisible=false;
        Action update=()=>placeholder.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        update();input.TextChanged+=(s,e)=>update();
        input.KeyDown+=(s,e)=>{if(e.Key==Key.Escape){input.Clear();e.Handled=true;}};
        var field=new Grid();field.Children.Add(placeholder);field.Children.Add(input);
        var box=Box(Row(I("\uE721",15,Muted).Space(0,0,8,0),field),White,10,8);
        box.BorderThickness=new Thickness(1);box.BorderBrush=B("#E9E6F6");
        entry=input;return box;
    }
    FrameworkElement Library(){
        bool rows=prefs.ListView;
        var cards=new InstanceGrid(rows);
        var sc=Scroll(cards);
        TextBox find;
        var search=SearchField("搜索实例","按实例名、系统或镜像搜索",instanceFilter,105,out find);
        var mode=Tool(rows?"卡片视图":"列表视图",rows?"\uECA5":"\uE8FD",()=>{prefs.ListView=!rows;SavePreferences();Go(0);});
        editingInstanceOrder=editingInstanceOrder&&Vms.Count>1;
        bool editing=editingInstanceOrder;
        var edit=Btn(editing?"完成":"编辑顺序",()=>{editingInstanceOrder=!editing;Go(0);},"",editing);
        edit.IsEnabled=Vms.Count>1;
        search.Visibility=editing?Visibility.Collapsed:Visibility.Visible;
        var head=ResponsiveHeading("我的实例",Row(search,mode.Space(4,0,4,0),edit.Space(0,0,8,0),
            Btn("多开管理",()=>Go(10)).Space(0,0,8,0),Btn("新建实例",CreateInstance,"\uE710",true)));
        if(editing)head=Col(head,T("拖动实例调整位置，卡片和列表共用顺序。",13,Muted).Space(0,-10,0,14));
        string dragging=null;
        foreach(var key in OrderedInstances()){
            string n=key;Map i=Vms.Obj(n);bool live=Running(n),android=i.S("kind")=="android";
            string system=(i["iso"]??i.S("previous_iso")).ToString().ToLowerInvariant();
            if(system=="")system=n.ToLowerInvariant();
            int index=CoverIndex(system,android,Alpine(n));
            var cover=Box(null,White,14);
            cover.CornerRadius=new CornerRadius(14,14,0,0);cover.Height=186;
            cover.Background=new ImageBrush(CoverSource(index)){Stretch=Stretch.UniformToFill};
            RenderOptions.SetBitmapScalingMode(cover,BitmapScalingMode.HighQuality);
            var title=T(n,rows?17:19,Ink,true);title.ToolTip=n;
            FrameworkElement name=editing?Pair(title,I("\uE700",16,Purple).Space(8,0,0,0)):(FrameworkElement)title;
            var menu=Tool("更多操作","\uE712",()=>{});menu.Background=B(Soft);
            menu.Click+=(s,e)=>InstanceMenu(menu,n);
            var start=Btn(live?"打开":"启动",()=>Launch(n),live?"\uE8A7":"\uE768",live);
            var settings=Tool("实例设置","\uE713",()=>InstanceSettings(n));settings.Background=B(Soft);settings.Width=36;menu.Width=34;
            var actions=Pair(start.Space(0,0,6,0),Row(settings.Space(0,0,4,0),menu));
            var specs=T(i.S("cpu")+" 核   ·   "+(Convert.ToDouble(i["memory_mib"])/1024).ToString("0.##")+" GB",15,Muted);
            string os=Alpine(n)?(i.S("nat")=="True"?"Alpine · NAT":"Alpine · 持久化"):Persistent(n)?(Convert.ToBoolean(i["nat"])?"Android · NAT":"Android · 持久化"):android?(i["avd"]==null?"Android Live":"Android AVD"):"Linux";
            if(!android&&!Alpine(n))os=CoverName(index)+(BootStage(n)=="live"?" · Live":"");
            if(Persistent(n)&&system.Contains("bliss-v16."))os=i.S("nat")=="True"?"Android 13 · NAT":"Android 13";
            if(i.S("gpu")=="True")os+=" · GPU";
            if(Persistent(n)&&system.Contains("android-x86_64-9."))os=i.S("nat")=="True"?"Android 9 · NAT":"Android 9";
            var catalog=Media.Catalog.FirstOrDefault(x=>!x.Engine&&x.FileName.Equals(system,StringComparison.OrdinalIgnoreCase));
            if(catalog!=null&&catalog.Linux&&!Alpine(n))os=CoverName(index)+" · "+catalog.Purpose;
            if(Persistent(n)&&catalog!=null&&(catalog.Id=="Android12L"||catalog.Id=="Android81"))
                os=catalog.Title.Split('·')[0].Trim()+(i.S("nat")=="True"?" · NAT":"");
            string stage=BootStage(n);
            string statusText=Paused(n)?"已暂停":stage=="pending"?"待确认":stage=="installing"?"安装中":
                live?"运行中":stage=="waiting"&&i.S("iso")!=""?"待安装":"已停止";
            if(stage=="live"&&!os.Contains("Live"))os=CoverName(index)+" · Live";
            var status=Dot(statusText,live&&!Paused(n));
            Border card;
            if(rows){
                cover.Width=77;cover.Height=64;cover.CornerRadius=new CornerRadius(10);
                var details=Col(name,T(os+"   ·   "+specs.Text,13,Muted).Space(0,5,0,0));
                card=Box(Pair(Pair(cover,details,94),Row(status.Space(0,0,20,0),actions)),White,14,12);
                card.Margin=new Thickness(0,0,0,10);
            }else{
                var label=T(index==10?"SystemRescue":os,12,Purple,true);
                label.TextAlignment=TextAlignment.Right;label.ToolTip=os;
                var info=Col(name,Pair(status,label,68).Space(0,7,0,0),specs.Space(0,14,0,19),actions);
                info.Margin=new Thickness(13,14,13,14);
                card=Box(Col(cover,info));
                card.MaxWidth=InstanceCard.MaxWidth;
                card.Margin=new Thickness(0,0,InstanceCard.Gap,16);
            }
            card.BorderThickness=new Thickness(1);card.BorderBrush=B("#EBE8F7");
            card.ToolTip=os+"   ·   "+(i["avd"]??i["iso"]??"本地系统盘");
            if(GenericLinux(n))card.ToolTip+="\n"+BootLabel(stage)+"  ·  "+(i.S("iso")==""?"光驱为空":"已挂载 "+i.S("iso"));
            card.Tag=new InstanceCard(n,n+" "+os+" "+system+" "+i.S("kind"),cover);
            if(editing){
                actions.IsEnabled=false;
                EnableInstanceDrag(card,()=>dragging,id=>dragging=id);
            }else if(!Paused(n)&&(Persistent(n)||(live&&(Alpine(n)||LinuxFiles(n)))))AcceptFile(card,n);
            cards.Children.Add(card);
        }
        if(cards.Children.Count==0)return StackTop(head,Welcome());
        var nothing=T("没有匹配的实例",16,Muted);
        nothing.HorizontalAlignment=HorizontalAlignment.Center;
        var main=new Grid();main.Children.Add(sc);main.Children.Add(nothing);
        Action filter=()=>{
            instanceFilter=find.Text;
            int count=0;
            foreach(Border c in cards.Children){
                bool show=editing||ContainsQuery(((InstanceCard)c.Tag).SearchText,instanceFilter.Trim());
                if(show)count++;
                c.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            }
            nothing.Visibility=count==0?Visibility.Visible:Visibility.Collapsed;
        };
        find.TextChanged+=(s,e)=>filter();
        filter();
        return StackTop(head,main);
    }
    FrameworkElement Empty(string title,string intro,Action act,string label){
        var p=Col(T(title,22,Ink,true),T(intro,14,Muted).Space(0,12,0,20),Btn(label,act,"",true));
        p.HorizontalAlignment=HorizontalAlignment.Center;p.VerticalAlignment=VerticalAlignment.Center;return p;
    }
    FrameworkElement ConsolePage(){
        screen=null;
        string n=active;var run=Vms.Obj(n).Obj("run");
        if(run==null){
            var badge=Box(I("\uE718",24,Purple),Soft,18,16);
            badge.HorizontalAlignment=HorizontalAlignment.Center;
            var label=T(n,23,Ink,true);label.HorizontalAlignment=HorizontalAlignment.Center;
            var note=T("已关机  ·  已固定到此窗口",14,Muted);note.HorizontalAlignment=HorizontalAlignment.Center;
            var buttons=Row(Btn("启动实例",()=>Launch(n),"\uE768",true),Btn("实例设置",()=>InstanceSettings(n),"\uE713").Space(10,0,0,0));
            buttons.HorizontalAlignment=HorizontalAlignment.Center;
            var idle=Col(badge,label.Space(0,18,0,6),note,buttons.Space(0,24,0,0));
            idle.VerticalAlignment=VerticalAlignment.Center;idle.HorizontalAlignment=HorizontalAlignment.Center;
            return idle;
        }
        var title=Row(Dot(Paused(n)?"已暂停":"运行中",!Paused(n)));
        var stop=Tool("关机","\uE7E8",()=>Stop(n));
        stop.IsEnabled=!Paused(n);
        if(!Convert.ToBoolean(run["embedded"]))return StackTop(Pair(title,Row(Tool("实例设置","\uE713",()=>InstanceSettings(n)),stop)),Empty("实例在外部运行","独立窗口或无界面任务无法嵌入。下次从桌面启动 QEMU 可直接显示。",()=>Go(0),"返回实例"));
        screen=new Image{Stretch=Stretch.Uniform};
        var host=new Grid{Background=Brushes.Black};
        viewport=new Grid();host.Children.Add(viewport);viewport.Children.Add(screen);
        performanceText=T("正在统计画面…",13,White);
        performancePanel=Box(performanceText,"#DC171426",9,11);
        performancePanel.HorizontalAlignment=HorizontalAlignment.Left;
        performancePanel.VerticalAlignment=VerticalAlignment.Top;
        performancePanel.Margin=new Thickness(12);performancePanel.IsHitTestVisible=false;
        performancePanel.Visibility=showPerformance?Visibility.Visible:Visibility.Collapsed;
        Panel.SetZIndex(performancePanel,1);viewport.Children.Add(performancePanel);
        if(!Paused(n)&&(Persistent(n)||Alpine(n)||LinuxFiles(n)))AcceptFile(host,n);
        var layout=ConsoleLayout(n,title,host);
        displayBirth=run.S("born");displayName=n;
        if(inTray||WindowState==WindowState.Minimized)sleepingDisplay=true;
        else ConnectDisplay(true,true);
        return layout;
    }
    TextBlock displayMetrics;
    string displayBirth,displayName;
    bool SameDisplay(Map inventory){
        var run=inventory.Obj("instances").Obj(active).Obj("run");
        return page==1&&viewer!=null&&active==displayName&&displayBirth!=""&&run.S("born")==displayBirth
            &&run.S("embedded")=="True"&&run.S("paused")!="True";
    }
    void ConnectDisplay(bool focus,bool allowRetry,bool compatibility=false){
        string n=displayName;
        var image=screen;
        var metrics=displayMetrics;
        image.IsEnabled=false;
        image.LostKeyboardFocus+=(s,e)=>{if(image==screen)ReleaseCursor();};
        image.SizeChanged+=(s,e)=>{if(image==screen)ReleaseCursor();};
        metrics.Text=performanceText.Text="正在连接画面…";
        var vm=Vms.Obj(n);
        bool android=Persistent(n);
        bool virgl=vm.S("gpu")=="True";
        var diskId=DiskId(n);
        bool original=android&&prefs.OriginalResolutionDisks.Contains(diskId);
        bool light=prefs.Light&&!original;
        bool demand=(prefs.DemandFrames&&!original)||compatibility;
        bool direct=!virgl&&!light&&!demand&&HasAndroidCompositor(n);
        var run=vm.Obj("run");
        var birth=run.S("born");
        bool share=ClipboardEnabled(vm,android)&&diskId!=""&&birth!=""&&(android||vm.S("kind")=="linux"&&!Alpine(n));
        Func<string,string> clip=null;
        if(share){
            var op=android?"android_clipboard_":"linux_clipboard_";
            clip=value=>{
                var args=new Map{{"name",n},{"if_birth",birth},{"if_disk_id",diskId}};
                if(value==null)return Bridge.Call(op+"get",args,n).S("text");
                args["text"]=value;
                Bridge.Call(op+"set",args,n);
                return "";
            };
        }
        viewer=new Viewer(image,n,err=>{
            if(image!=screen)return;
            if(allowRetry&&SameDisplay(state))ReconnectDisplay(true,!virgl&&!direct);
            else if(!demand&&!light&&(direct||virgl)&&SameDisplay(state))ReconnectDisplay(true,true);
            else DisplayFailed(err);
        },light,prefs.Limit,label=>{
            metrics.Text=compatibility?"临时兼容模式 · F5 重试    "+label:label;
            if(showPerformance&&viewer!=null&&image==screen)performanceText.Text=viewer.PerformanceText??label;
        },virgl,demand,prefs.Compact&&!original,direct,()=>{
            if(compatibility)metrics.Text="临时兼容模式 · F5 重试";
            if(compatibility&&recording==null)message.Text="连续画面中断，已临时使用"+(virgl?"按需取帧":"RFB")+"。按 F5 重试原模式。";
            image.IsEnabled=!Paused(n);
            StartMapping();
            if(focus&&IsActive)image.Focus();
        },clip,android,note=>{
            if(image==screen&&recording==null)message.Text=note;
        },!prefs.FullStream&&!original&&run.S("balanced_stream")=="True",!compatibility);
    }
    void DisplayFailed(string err){
        StopMapping();
        screen.IsEnabled=false;
        viewer.Dispose();EndRecording();
        if(full)Fullscreen();
        displayMetrics.Text=performanceText.Text=err+"，点击重新连接或刷新。";
    }
    async void ReconnectDisplay(bool retry=false,bool compatibility=false){
        if(!SameDisplay(state)){Go(page);return;}
        // Keep the last complete frame while checking that the VM hasn't restarted.
        // An old asynchronous completion must never attach to another page or guest.
        StopMapping();
        if(!retry&&message.Text.StartsWith("连续画面中断"))message.Text="";
        var previousImage=screen;
        bool focus=screen.IsKeyboardFocused;
        viewer.Dispose();
        screen=new Image{Stretch=Stretch.Uniform,Source=previousImage.Source,IsEnabled=false};
        viewport.Children.Remove(previousImage);viewport.Children.Insert(0,screen);
        var pendingImage=screen;
        displayMetrics.Text=performanceText.Text=compatibility?"正在切换兼容画面…":retry?"连接中断，正在重试…":"正在重新连接画面…";
        try{
            if(retry)await Task.Delay(450);
            var latest=await Task.Run(()=>Bridge.Call("inventory"));
            if(pendingImage!=screen||viewer==null)return;
            if(!SameDisplay(latest)){state=latest;Go(page);return;}
            ConnectDisplay(focus,!retry,compatibility);
        }catch(Exception e){if(pendingImage==screen&&viewer!=null)DisplayFailed(e.Message);}
    }
    void SaveScreen(){
        var src=screen.Source as BitmapSource;
        if(src==null)return;
        try{var file=active+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+".png";Png(src,Path.Combine(RootPath,"screens",file));message.Text="截图已保存   "+file;}
        catch(Exception e){Error(e);}
    }
    static string TypeName(Map v){return v.S("kind")=="android"?"Android 数据盘":v.S("kind")=="system"?"系统盘":v.S("kind")=="shared"?"共享盘":"数据盘";}
    static string Bytes(Map v){
        if(v["allocated_bytes"]==null)return "未知";
        double bytes=Convert.ToDouble(v["allocated_bytes"]);
        if(bytes==0)return "0 B";
        if(bytes<1048576)return (bytes/1024).ToString("0.#")+" KiB";
        if(bytes<1073741824)return (bytes/1048576).ToString("0.#")+" MiB";
        return (bytes/1073741824).ToString("0.##")+" GiB";
    }
    static FrameworkElement Meter(Map v){
        var g=new Grid{Height=7,Background=B("#E9E5F8")};
        double ratio=Math.Min(1,Convert.ToDouble(v["allocated_bytes"])/1073741824/Convert.ToDouble(v["size_gib"]));
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(ratio,GridUnitType.Star)});
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1-ratio,GridUnitType.Star)});
        g.Children.Add(Box(null,Purple,4));return g;
    }
    static string Usage(Map v){return Bytes(v)+" / "+v.S("size_gib")+" GiB";}
    async System.Threading.Tasks.Task<long> CompactPass(string volume,string diskId,bool apply){
        long cursor=0,total=0,scanned=0;
        while(true){
            message.Text=(apply?"正在回收  ":"正在检查  ")+volume+"    ·    已扫描 "+(scanned/1048576)+" MiB";
            var r=await System.Threading.Tasks.Task.Run(()=>Bridge.Call("volume_compact",new{volume,disk_id=diskId,action=apply?"reclaim":"estimate",cursor}));
            total+=Convert.ToInt64(r[apply?"released_bytes":"zero_bytes"]);
            scanned+=Convert.ToInt64(r["scanned_bytes"]);
            if(r["next_cursor"]==null)return total;
            cursor=Convert.ToInt64(r["next_cursor"]);
            if(!IsLoaded)throw new OperationCanceledException();
        }
    }
    async void Compact(string volume){
        if(busy)return;
        busy=true;pane.IsEnabled=false;
        try{
            string id=Vols.Obj(volume).S("id");
            long available=await CompactPass(volume,id,false);
            if(available==0){message.Text="没有可回收的全零区块。";return;}
            message.Text="";
            if(!Confirm(string.Format("磁盘 {0} 预计可回收 {1:N1} MiB。只释放内容全部为零的区块，虚拟容量保持不变。继续吗？",volume,available/1048576.0)))return;
            long freed=await CompactPass(volume,id,true);
            state=await System.Threading.Tasks.Task.Run(()=>Bridge.Call("inventory"));
            Go(2);message.Text=string.Format("已回收 {0:N1} MiB 主机空间，磁盘容量保持不变。",freed/1048576.0);
        }catch(OperationCanceledException){}catch(Exception e){message.Text="回收中断，已处理的区块仍然有效。";Error(e);}
        finally{busy=false;pane.IsEnabled=true;}
    }
    FrameworkElement Storage(){
        var head=Heading("虚拟磁盘",Btn("新建磁盘",CreateDisk,"\uE710",true));
        if(disk==null||!Vols.ContainsKey(disk))disk=Vols.Keys.FirstOrDefault();
        if(disk==null)return StackTop(head,Empty("还没有磁盘","新建数据盘或共享盘，再挂载到已停止的 Linux 实例。",CreateDisk,"新建磁盘"));
        var list=Col();
        foreach(string key in Vols.Keys){
            string n=key;var d=Vols.Obj(n);
            var info=Col(T(n,17,Ink,true),T(Usage(d),13,Muted).Space(0,6,0,10),Meter(d));
            var b=Btn("",()=>{disk=n;Go(2);});
            b.Content=Pair(Pic(3,51,51),info,60);b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            b.Background=B(n==disk?"#EAE4FF":White);b.Padding=new Thickness(9,17,12,17);b.ToolTip=n+" · "+TypeName(d);
            list.Children.Add(b.Space(0,0,0,10));
        }
        string id=disk;var v=Vols.Obj(id);bool system=v.S("kind")=="system"||v.S("kind")=="android";
        var badge=Box(T(TypeName(v)+(v.S("ext4")=="True"?" · ext4":""),13,Purple,true),Soft,10,6);
        var infoPanel=Col(Pair(T(id,22,Ink,true),badge),Pic(3,148,128),T("主机已占用 / 虚拟容量",12,Muted).Space(0,0,0,6),T(Usage(v),18,Ink,true),Meter(v).Space(0,10,0,16));
        var btns=Row();
        if(!system)btns.Children.Add(Btn("挂载",()=>Attach(id),"\uE723",true).Space(0,0,9,0));
        btns.Children.Add(Btn("扩容",()=>Grow(id)));
        if(!system)btns.Children.Add(Tool("克隆为独立数据盘","\uE8C8",()=>Duplicate(id,true)).Space(6,0,0,0));
        if(!system)btns.Children.Add(Tool("删除未挂载的磁盘","\uE74D",()=>{if(Confirm("永久删除磁盘 "+id+" 及其全部内容？"))Run("volume_remove",new{volume=id,confirm=id},"磁盘已删除");}).Space(8,0,0,0));
        infoPanel.Children.Add(btns);
        var links=v.Obj("attachments");
        bool offline=links.Keys.All(n=>!Running(n));
        var reclaim=Btn("回收空间",()=>Compact(id),"\uE777");
        reclaim.IsEnabled=offline;
        var note=T(offline?"检查已分配的全零区块":"请先关闭所有关联实例",12,Muted);
        infoPanel.Children.Add(Pair(note,reclaim).Space(0,14,0,0));
        infoPanel.Children.Add(T(links.Count>0?"已挂载到":"尚未挂载",16,Ink,true).Space(0,19,0,8));
        foreach(var kv in links){
            string vm=kv.Key;
            var right=Row(Box(T(kv.Value.ToString()=="ro"?"只读":"读写",13,Purple),Soft,9,5));
            if(!system)right.Children.Add(Tool("卸载","\uE738",()=>Run("volume_detach",new{name=vm,volume=id},"已卸载，磁盘数据保留")));
            infoPanel.Children.Add(Pair(T(vm,15,Ink,true),right).Space(0,3,0,3));
        }
        var body=new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(43,GridUnitType.Star)});
        body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(57,GridUnitType.Star)});
        var detail=Box(Scroll(infoPanel),White,14,18);Grid.SetColumn(detail,1);
        body.Children.Add(Scroll(list).Space(0,0,16,0));body.Children.Add(detail);
        return StackTop(head,body);
    }
}
