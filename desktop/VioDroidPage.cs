using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using Map=System.Collections.Generic.Dictionary<string,object>;

// The manager owns the Android disk, process and clipboard. Violet only reads
// its last catalog and forwards user gestures to the local versioned API.
partial class Shell {
    static VioContract.Request ApiAction(string args){
        if(args=="")return VioContract.Request.Make("show");
        if(args=="--start"||args=="--stop"||args=="--install-picker")return VioContract.Request.Make(args.Substring(2));
        string[] a=args.Split(' ');
        if(a.Length==3&&(a[0]=="--open"||a[0]=="--shortcut"))return VioContract.Request.Make(a[0].Substring(2),a[1],a[2]);
        throw new ArgumentException("未知的 VioDroid 操作。");
    }
    static readonly System.Windows.Media.Imaging.BitmapSource VioMark=Resource("VioMark",64);
    static Image VioLogo(int size){return new Image{Source=VioMark,Width=size,Height=size};}
    bool vioPending;
    async void ChangeVioLogin(bool enabled,bool online,Action redraw){
        if(vioPending){redraw();return;}
        vioPending=true;
        try{
            if(online){
                var req=VioContract.Request.Make(enabled?"startup-on":"startup-off");
                var r=await Task.Run(()=>VioContract.Send(req));
                if(r==null||r.code!="accepted"||r.startup!=enabled)
                    throw new IOException(r!=null&&r.code=="busy"?"管理器正忙，请稍后再试。":"请在 VioDroid 1.1 管理器中检查开机自启动设置。");
            }else{
                string path=prefs.VioPath,digest=prefs.VioDigest;
                await Task.Run(()=>VioLocal.VerifyStartup(path,digest));
                if(exiting||path!=prefs.VioPath||digest!=prefs.VioDigest)return;
                VioStartup.Set(path,enabled);
            }
        }catch(Exception e){Error(e);}
        finally{vioPending=false;redraw();}
    }
    async void VioRequest(string args,TextBlock feedback){
        if(vioPending)return;
        vioPending=true;
        try{
            var req=ApiAction(args);
            if(VioContract.Validate(req)!=null)throw new InvalidDataException("无效的应用标识。");
            var r=await Task.Run(()=>VioContract.Send(req));
            if(r==null){
                string exe=prefs.VioPath,expected=prefs.VioDigest;
                var start=await Task.Run(()=>VioLocal.ColdStart(exe,expected,req));
                if(exiting||exe!=prefs.VioPath||expected!=prefs.VioDigest)return;
                using(var process=Process.Start(start)){
                    if(req.action=="shortcut"){
                        if(process==null||!await Task.Run(()=>process.WaitForExit(10000)))throw new IOException("创建快捷方式超时，请检查桌面。");
                        if(process.ExitCode!=0)throw new IOException(process.ExitCode==2?"应用列表已过期，请启动并同步。":"无法创建快捷方式，请检查桌面目录和写入权限。");
                    }
                }
            }else if(r.code!="accepted"){
                throw new IOException(r.code=="shortcut-error"?"无法创建快捷方式，请检查桌面目录和写入权限。":r.code=="busy"?"VioDroid 正在处理其他任务，请稍后重试。":
                    r.code=="stale-disk"||r.code=="not-found"?"应用列表已过期，请启动并同步。":"本地接口不兼容，请核对 VioDroid 版本。");
            }
            if(req.action=="shortcut"){
                feedback.Text="桌面快捷方式已就绪";
                ResetVioFeedback(feedback);
            }
        }catch(Exception e){Error(e);}
        finally{vioPending=false;}
    }
    const string RefreshHint="每 5 秒自动刷新";
    static async void ResetVioFeedback(TextBlock label){
        await Task.Delay(4000);
        label.Text=RefreshHint;
    }
    async void ChooseVio(){
        if(vioPending)return;
        var picker=new Microsoft.Win32.OpenFileDialog{Title="选择本地 VioDroid 程序",Filter="VioDroid 管理器|VioDroid.exe",CheckFileExists=true,Multiselect=false};
        if(picker.ShowDialog(this)!=true)return;
        vioPending=true;
        try{
            string exe=Path.GetFullPath(picker.FileName);
            string hash=await Task.Run(()=>VioLocal.Digest(exe));
            if(exiting||page!=11)return;
            if(!Confirm("关联此本地程序？\n\n"+exe+"\n\n以后打开应用时，Violet 可以启动它。请只选择可信的程序。"))return;
            vioNote=null;prefs.VioPath=exe;prefs.VioDigest=hash;SavePreferences();Go(11);
        }catch(Exception e){Error(e);}
        finally{vioPending=false;}
    }
    void ConnectVioSession(){
        if(vioPending)return;
        // Null enables discovery, an empty path records an explicit disconnect.
        vioNote=null;prefs.VioPath=null;prefs.VioDigest=null;SavePreferences();Go(11);
    }
    void UnlinkVio(){
        if(vioPending)return;
        vioNote=null;prefs.VioPath="";prefs.VioDigest=null;SavePreferences();Go(11);
    }
    static string VioState(VioContract.Reply r){
        if(r==null)return "管理器未连接   ·   可点击启动";
        if(!VioLocal.Compatible(r))return "组件版本不匹配";
        if(r.busy)return "正在处理请求…";
        switch(r.state){
            case "ready":return "运行中   ·   "+r.windows+" / 3 个窗口";
            case "unconfigured":return "尚未配置   ·   点击启动以设置";
            case "upgrade-required":return "需要升级系统";
            case "loading":case "starting":return "正在启动";
            case "paused":return "已暂停   ·   打开应用后唤醒";
            case "faulted":return "启动检查未通过，请打开管理器";
            case "stopped":return "已停止";
            case "exiting":return "正在退出";
            default:return "状态未知";
        }
    }
    static FrameworkElement VioWelcome(Action install,Action choose,Action attach,string hint){
        var glyph=Box(VioLogo(40),"#EAF4FF",14,16);
        glyph.HorizontalAlignment=HorizontalAlignment.Left;
        var title=T("在 Windows 上运行 Android 应用",22,Ink,true);
        var intro=T("首次下载管理器、QEMU 和 Android 13，约 2.4 GiB。新环境默认断网。\n请先安装 7-Zip，并预留至少 6 GiB 空间。",14,Muted);
        intro.TextWrapping=TextWrapping.Wrap;
        var buttons=Row(Btn("一键下载并配置",install,"\uE896",true),Btn("选择本地程序",choose,"\uE8B7").Space(10,0,0,0));
        var connect=Btn("连接运行中的管理器",attach,"\uE701",false,true);
        connect.HorizontalAlignment=HorizontalAlignment.Left;
        var hintText=T(hint,13,Muted);hintText.TextWrapping=TextWrapping.Wrap;
        var body=Box(Col(glyph,title.Space(0,20,0,8),intro,buttons.Space(0,24,0,12),connect,hintText.Space(0,12,0,0)),White,18,28);
        return StackTop(Heading("VioDroid",T("1.1.8  ·  OS R5",13,Purple,true)),Scroll(Col(body)));
    }
    FrameworkElement VioPage(){
        return VioPage(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VioDroid"),
            ()=>VioContract.Send(VioContract.Request.Make("status")));
    }
    FrameworkElement VioPage(string root,Func<VioContract.Reply> readStatus){
        MediaJob setup;
        if(mediaJobs.TryGetValue(VioJobId,out setup))return StackTop(Heading("VioDroid",T("1.1.8  ·  OS R5",13,Purple,true)),Scroll(VioProgress(setup)));
        var container=new Grid();
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(5)};
        bool checking=false,linked=!string.IsNullOrEmpty(prefs.VioPath);
        bool probe=prefs.VioPath!="";
        string stamp=null;
        Action poll=null;
        Action<VioContract.Reply,string> paint=(r,problem)=>{
            bool online=VioLocal.Compatible(r);
            string version=linked||online?ReadRevision(root):"";
            bool? login=r==null&&linked?VioStartup.State(prefs.VioPath):r==null?null:r.startup;
            string current=login+"|"+problem+"|"+VioState(r)+"|"+version+"|"+(r==null?"":r.disk+"|"+r.catalog+"|"+string.Join(",",r.capabilities??new string[0]));
            if(current==stamp)return;
            var oldBody=container.Children.OfType<DockPanel>().FirstOrDefault();
            var oldScroll=oldBody==null?null:oldBody.Children.OfType<ScrollViewer>().FirstOrDefault();
            double offset=oldScroll==null?0:oldScroll.VerticalOffset;
            stamp=current;container.Children.Clear();
            if(!linked&&!online){
                string hint=problem??(r!=null?"本地接口不兼容，需要 VioDroid 1.x。":
                    probe?"已安装？选择 VioDroid.exe 即可关联，原有应用和数据将保留。":"已解除关联。VioDroid 和应用数据均已保留。");
                container.Children.Add(VioWelcome(StartVioInstall,ChooseVio,ConnectVioSession,vioNote??hint));
                return;
            }
            var status=T(problem??VioState(r),13,Muted);
            string location=linked?prefs.VioPath:"仅连接当前会话，未指定启动路径";
            var path=T(location,12,Muted);path.ToolTip=location;
            var actions=Row(Btn(linked?"更换程序":"选择程序",ChooseVio,"",false,true),
                Btn("解除关联",UnlinkVio,"",false,true));
            var bar=Col(Pair(path,actions));
            if(!online){
                var setupButton=Btn("一键下载并配置",StartVioInstall,"\uE896",false,true);
                setupButton.HorizontalAlignment=HorizontalAlignment.Left;
                bar.Children.Add(setupButton);
            }
            if(!string.IsNullOrEmpty(vioNote)){
                var note=T(vioNote,12,Muted);note.TextWrapping=TextWrapping.Wrap;
                bar.Children.Add(note);
            }
            Action refresh=()=>{stamp=null;poll();};
            var feedback=T(RefreshHint,12,Muted);
            var view=BuildVioBody(root,args=>VioRequest(args,feedback),refresh,status,bar,r,problem==null,login,
                enabled=>ChangeVioLogin(enabled,online,refresh),feedback);
            container.Children.Add(view);
            var scroll=((DockPanel)view).Children.OfType<ScrollViewer>().FirstOrDefault();
            if(scroll!=null&&offset>0)scroll.ScrollToVerticalOffset(offset);
        };
        poll=()=>{
            if(checking||!container.IsVisible||page!=11||exiting||WindowState==WindowState.Minimized||!probe)return;
            checking=true;
            Task.Run(()=>{
                VioContract.Reply response=null;
                string problem=null;
                try{response=readStatus();}
                catch(Exception){problem="本地管理器响应异常，请检查程序版本或稍后重试。";}
                container.Dispatcher.BeginInvoke(new Action(()=>{
                    checking=false;
                    if(!exiting&&page==11&&container.IsVisible&&WindowState!=WindowState.Minimized)paint(response,problem);
                }));
            });
        };
        paint(null,null);
        timer.Tick+=(s,e)=>poll();
        container.IsVisibleChanged+=(s,e)=>{if(container.IsVisible&&probe){timer.Start();poll();}else timer.Stop();};
        container.Unloaded+=(s,e)=>timer.Stop();
        return container;
    }
    static string ReadRevision(string root){
        try{
            string path=Path.Combine(root,"catalog-index.json");
            return File.Exists(path)&&new FileInfo(path).Length<1024?
                new JavaScriptSerializer().Deserialize<Map>(File.ReadAllText(path)).S("revision"):"";
        }catch(Exception){return "";}
    }
    static FrameworkElement BuildVioBody(string root,Action<string> request,Action refresh,TextBlock status,FrameworkElement bar,VioContract.Reply r,bool available,bool? login=null,Action<bool> changeLogin=null,TextBlock feedback=null){
        Func<string,bool> can=op=>available&&(r==null?op!="stop":VioLocal.Compatible(r)&&r.capabilities.Contains(op)&&(op=="show"||!r.busy));
        var install=Btn("安装 APK",()=>request("--install-picker"),"\uE896");
        var show=Btn("打开管理器",()=>request(""),"\uE8A7",true);
        install.IsEnabled=can("install-picker");show.IsEnabled=can("show");
        var head=Heading("VioDroid",Row(install,show.Space(8,0,0,0)));
        var sync=Btn("启动并同步",()=>request("--start"),"\uE768");
        var stop=Btn("停止环境",()=>request("--stop"),"\uE71A");
        sync.IsEnabled=can("start");stop.IsEnabled=can("stop")&&r!=null&&r.state!="stopped"&&r.state!="unconfigured";
        var controls=Row(sync,stop.Space(8,0,0,0));
        var toggle=VioStartup.Toggle("开机自启动");
        toggle.IsEnabled=available&&login.HasValue&&changeLogin!=null&&(r==null||can("startup-on")&&can("startup-off"));
        toggle.IsChecked=login==true;
        toggle.Click+=(s,e)=>{
            bool desired=toggle.IsChecked==true;
            toggle.IsEnabled=false;
            changeLogin(desired);
        };
        var loginText=T(r!=null&&!login.HasValue?"需要 VioDroid 1.1 或更高版本":"登录 Windows 后在托盘启动 VioDroid",12,Muted);
        var loginRow=Pair(loginText,toggle);
        var summary=Box(Col(Pair(Col(T("本地运行环境",17,Ink,true),status.Space(0,5,0,0)),controls),bar.Space(0,8,0,0),loginRow.Space(0,10,0,4)),White,14,16);
        var cards=Col();
        var title=Pair(T("上次同步的应用",17,Ink,true),Row(feedback??T(RefreshHint,12,Muted),Tool("重新读取列表","\uE72C",refresh).Space(6,0,0,0)));
        try{
            string index=Path.Combine(root,"catalog-index.json");
            var json=new JavaScriptSerializer{MaxJsonLength=16777216};
            if(File.Exists(index)&&new FileInfo(index).Length<1024){
                var header=json.Deserialize<Map>(File.ReadAllText(index));
                if(header.S("schema")!=""&&header.S("schema")!="1")throw new InvalidDataException();
                string disk=header.S("disk");
                if(!Regex.IsMatch(disk,@"\A[0-9a-f]{32}\z"))throw new InvalidDataException();
                if(r!=null&&r.disk!=disk){
                    cards.Children.Add(T("环境已更换，请启动并同步应用列表。",14,Muted));
                    return StackTop(Col(head,summary,title.Space(0,20,0,12)),Scroll(cards));
                }
                string cache=Path.Combine(root,"apps-"+disk+".json");
                if(new FileInfo(cache).Length>16777216)throw new InvalidDataException();
                foreach(var item in json.Deserialize<Map[]>(File.ReadAllText(cache))){
                    string pkg=item.S("Package"),label=item.S("Label");
                    if(pkg.Length>220||!Regex.IsMatch(pkg,@"\A[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z][A-Za-z0-9_]*)+\z"))continue;
                    var icon=AppBitmap(new Map{{"icon_png",item.S("Icon")}});
                    FrameworkElement logo=icon==null?(FrameworkElement)Box(I("\uE71D",21,Purple),Soft,9,10):new Image{Source=icon};
                    logo.Width=logo.Height=40;logo.HorizontalAlignment=HorizontalAlignment.Left;
                    var left=Pair(logo,Col(T(label,16,Ink,true),T(pkg,12,Muted).Space(0,4,0,0)),54);
                    var button=Btn("打开",()=>request("--open "+pkg+" "+disk),"\uE768");
                    button.IsEnabled=can("open")&&item.S("Launchable")=="True";
                    var shortcut=Btn("添加到桌面",()=>request("--shortcut "+pkg+" "+disk),"\uE7F4");
                    shortcut.IsEnabled=can("shortcut")&&item.S("Launchable")=="True";
                    shortcut.ToolTip=r!=null&&(r.capabilities==null||!r.capabilities.Contains("shortcut"))?"请升级到 VioDroid 1.1.8 或更高版本":"创建带 VioDroid 角标的桌面快捷方式";
                    ToolTipService.SetShowOnDisabled(shortcut,true);
                    cards.Children.Add(Box(Pair(left,Row(shortcut,button.Space(8,0,0,0))),White,14,14).Space(0,0,0,10));
                }
            }
            if(cards.Children.Count==0)cards.Children.Add(T("打开管理器安装 APK，或在同步完成后刷新此列表。",14,Muted));
        }catch(Exception){cards.Children.Clear();cards.Children.Add(T("应用缓存暂不可读，请在 VioDroid 中重新同步。",14,Muted));}
        return StackTop(Col(head,summary,title.Space(0,20,0,12)),Scroll(cards));
    }
}
