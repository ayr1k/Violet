using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Shell {
    string appVm;
    int catalogGeneration;
    bool loadingCatalog;
    static string AppLabel(string pkg){
        switch(pkg){
            case "com.android.settings":return "设置";
            case "com.android.contacts":return "联系人";
            case "com.android.documentsui":return "文件";
            case "com.android.gallery3d":return "图库";
            case "com.android.deskclock":return "时钟";
            case "com.android.messaging":return "短信";
            case "com.android.dialer":return "电话";
            case "com.android.calculator2":case "yetzio.yetcalc":return "计算器";
            case "com.android.camera2":case "org.lineageos.aperture":return "相机";
            case "com.termux":return "Termux";
            case "com.aurora.store":return "Aurora Store";
            case "org.violet.probe":return "Violet Probe";
            case "com.google.android.gms":return "Google 服务设置";
            case "com.machiav3lli.fdroid":return "Neo Store";
            case "org.eu.droid_ng.jellyfish":return "浏览器";
            case "com.amaze.filemanager":return "Amaze";
            case "com.farmerbb.taskbar.support":return "Bliss 桌面";
        }
        string last=pkg.Split('.').Last();
        return last.Length==0?pkg:char.ToUpperInvariant(last[0])+last.Substring(1);
    }
    void AppAction(string name,string package,string op){
        if(op=="app_remove"&&!Confirm("卸载 "+package+" 并删除应用数据？"))return;
        var args=new Map{{"name",name},{"package",package}};
        if(op=="app_remove")args.Add("confirm",package);
        AndroidAction(name,"正在处理 "+AppLabel(package)+"…",()=>Bridge.Call(op,args,name),r=>{
            if(op=="app_start"){ShowInstance(name);}
            else if(op=="app_remove"){prefs.Pins.Remove(name+"/"+package);SavePreferences();Go(6);}
            else message.Text="已请求停止 "+package;
        });
    }
    FrameworkElement AppPage(){
        int gen=++catalogGeneration;
        loadingCatalog=false;
        var names=Vms.Keys.Where(Persistent).OrderByDescending(n=>Running(n)&&!Paused(n)).ToArray();
        if(names.Length==0)return StackTop(Heading("应用",T("Android",14,Muted)),Empty("没有可连接的 Android","创建一个持久化 Android 实例，在这里打开应用。",()=>Go(0),"查看实例"));
        if(!names.Contains(appVm))appVm=names.Contains(active)?active:names[0];
        string name=appVm;
        var chooser=new ComboBox{ItemsSource=names,SelectedItem=name,MinWidth=128,MaxWidth=202};
        chooser.SelectionChanged+=(s,e)=>{if(chooser.SelectedItem!=null)Apps(chooser.SelectedItem.ToString());};
        bool online=Running(name)&&!Paused(name);
        var install=Btn("安装应用",()=>SelectFile(name,true),"\uE896",true);
        install.ToolTip="选择 APK、APKS、XAPK 或 APKM，也可直接拖入。";
        var action=online?install:
            Btn(Paused(name)?"恢复实例":"启动实例",()=>{if(Paused(name))TogglePause(name);else Launch(name);},"\uE768",true);
        var buttons=Row(chooser,action.Space(12,0,0,0));
        if(!Running(name))buttons.Children.Add(install.Space(8,0,0,0));
        var head=Heading("应用",buttons);
        var search=new TextBox{ToolTip="按名称或包名搜索",VerticalContentAlignment=VerticalAlignment.Center};
        var filter=new ComboBox{ItemsSource=new[]{"全部应用","已收藏","第三方","系统应用"},SelectedIndex=0,Width=126};
        var count=T("正在连接 Android…",13,Muted);
        var cards=new WrapPanel();
        var sc=Scroll(cards);
        var hint=T("搜索",14,Muted);
        var tools=Pair(Pair(hint,search,48),Row(filter.Space(12,0,6,0),Tool("刷新应用","\uE72C",()=>Apps(name))));
        var body=StackTop(Col(head,tools,count.Space(0,16,0,12)),sc);
        if(!Paused(name))AcceptFile(body,name);
        sc.SizeChanged+=(s,e)=>{
            double width=sc.ActualWidth-20;
            if(width<100)return;
            foreach(FrameworkElement item in cards.Children)item.Width=Math.Floor(width/Math.Max(1,(int)(width/244)))-12;
        };
        loadingCatalog=true;
        LoadCatalog(name,gen,cards,sc,search,filter,count);
        return body;
    }
    async void LoadCatalog(string name,int gen,WrapPanel cards,ScrollViewer sc,TextBox search,ComboBox filter,TextBlock count){
        try{
            string path=CatalogPath(name);
            bool online=Running(name)&&!Paused(name);
            var catalog=await Task.Run(()=>online?Bridge.Call("app_catalog",new{name,details="icons"},name):CachedApps(path));
            if(page!=6||gen!=catalogGeneration)return;
            if(catalog==null){count.Text="还没有应用记录。启动实例后在此刷新，即可离线查看应用。";return;}
            if(online)await Task.Run(()=>CacheApps(path,catalog));
            if(page!=6||gen!=catalogGeneration)return;
            var apps=(catalog.Items("apps")).Cast<Map>().ToList();
            if(check&&captures!=null&&online){
                var sample=apps.FirstOrDefault(m=>m.S("package")=="com.android.settings");
                if(sample!=null)WriteShortcut(captures,name,sample);
            }
            Action render=null;
            render=()=>{
                string term=search.Text.Trim();
                cards.Children.Clear();
                foreach(Map app in apps.OrderByDescending(m=>prefs.Pins.Contains(name+"/"+m.S("package"))).ThenBy(m=>m.S("system")).ThenBy(m=>DisplayLabel(m))){
                    string pkg=app.S("package"),label=DisplayLabel(app),key=name+"/"+pkg;
                    bool system=app.S("system")=="True",pinned=prefs.Pins.Contains(key),launch=app.S("launchable")=="True";
                    if(filter.SelectedIndex==1&&!pinned||filter.SelectedIndex==2&&system||filter.SelectedIndex==3&&!system)continue;
                    if((label+" "+AppLabel(pkg)+" "+pkg).IndexOf(term,StringComparison.OrdinalIgnoreCase)<0)continue;
                    var letter=T(label.Substring(0,1),18,system?"#45679F":Purple,true);
                    letter.HorizontalAlignment=HorizontalAlignment.Center;
                    var icon=Box(letter,system?"#EAF2FF":Soft,11);icon.Height=icon.Width=42;
                    var logo=AppBitmap(app);
                    if(logo!=null){icon.Child=new Image{Source=logo};icon.Background=B(White);}
                    var pin=Tool(pinned?"取消收藏":"收藏",pinned?"\uE735":"\uE734",()=>{
                        if(pinned)prefs.Pins.Remove(key);else prefs.Pins.Add(key);
                        SavePreferences();render();
                    });
                    var start=Btn("打开",()=>OpenApp(name,pkg,DiskId(name)),"\uE768");
                    start.IsEnabled=launch&&!Paused(name);
                    var more=Tool("管理 "+pkg,"\uE712",()=>{});
                    more.Click+=(s,e)=>{
                        var menu=new ContextMenu{PlacementTarget=more};
                        if(launch){
                            var shortcut=new MenuItem{Header="创建桌面快捷方式"};
                            shortcut.Click+=(o,a)=>DesktopLink(name,app);menu.Items.Add(shortcut);
                        }
                        var detail=new MenuItem{Header="应用详情"};detail.Click+=(o,a)=>AndroidAction(name,"正在读取应用信息…",
                            ()=>Bridge.Call("app_info",new{name,package=pkg},name),r=>{
                                string abi=r.S("primary_abi");
                                MessageBox.Show(this,pkg+"\n\n版本    "+r.S("version")+"    ·    "+r.S("version_code")+"\n目标 SDK    "+r.S("target_sdk")+
                                "\n原生架构    "+(abi==""?"未声明":abi)+"\nAPK 数量    "+r.S("apk_count")+"\n主进程    "+(r.S("process_running")=="True"?"运行中":"未运行")+
                                (r.S("warning")==""?"":"\n\nAndroid 9 可能无法加载 ARM 库。建议使用 Android 13 或 x86 版本。"),label);
                            });menu.Items.Add(detail);
                        var stop=new MenuItem{Header="停止应用"};stop.Click+=(o,a)=>AppAction(name,pkg,"app_stop");menu.Items.Add(stop);
                        if(!system){var remove=new MenuItem{Header="卸载应用…"};remove.Click+=(o,a)=>AppAction(name,pkg,"app_remove");menu.Items.Add(remove);}
                        if(!online)foreach(MenuItem item in menu.Items)item.IsEnabled=launch&&item==menu.Items[0];
                        menu.IsOpen=true;
                    };
                    var sub=T(pkg,12,Muted);sub.ToolTip=pkg;
                    var title=T(label,16,Ink,true);title.ToolTip=label;
                    var card=Box(Col(Pair(Pair(icon,Col(title,sub.Space(0,4,0,0)),54),pin),Pair(T(system?"系统应用":"第三方",12,Muted),Row(start,more)).Space(0,14,0,0)),White,14,14);
                    card.Width=Math.Max(184,Math.Floor((sc.ActualWidth-20)/Math.Max(1,(int)((sc.ActualWidth-20)/244)))-12);
                    cards.Children.Add(card.Space(0,0,12,12));
                }
                count.Text=cards.Children.Count==0?"没有匹配的应用":"共 "+cards.Children.Count+" 个应用    ·    "+(online?"已收藏的应用排在前面":Paused(name)?"上次同步的列表，恢复后可打开应用":"上次同步的列表，打开应用会自动启动实例");
            };
            search.TextChanged+=(s,e)=>render();filter.SelectionChanged+=(s,e)=>render();render();
        }catch(Exception e){
            if(page==6&&gen==catalogGeneration){count.Text="暂时无法连接。等 Android 启动完成后，点击刷新。";count.ToolTip=e.Message;if(check)message.Text=e.Message;}
        }finally{if(gen==catalogGeneration)loadingCatalog=false;}
    }
}
