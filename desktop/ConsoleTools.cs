using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

partial class Shell {
    sealed class ConsoleTool {
        public string Id,Group,Title,Glyph;
        public Action Invoke;
        public bool Enabled;
        public Button Button;
    }
    static List<string> DefaultToolbar(){return new List<string>{"back","home","recent","share","fullscreen"};}
    Action redrawTools;
    List<ConsoleTool> ConsoleActions(string n){
        bool all=n==null,android=all||Persistent(n),files=android||Alpine(n)||LinuxFiles(n),paused=!all&&Paused(n);
        bool qemu=all||Vms.Obj(n)["avd"]==null;
        var items=new List<ConsoleTool>();
        string group="Android 操作";
        Action<string,string,string,Action,bool,bool> add=(id,label,glyph,action,visible,enabled)=>{
            if(!visible)return;
            var item=new ConsoleTool{Id=id,Title=label,Glyph=glyph,Group=group,Invoke=action,Enabled=enabled};
            if(!all){
                item.Button=Tool(label,glyph,action);item.Button.IsEnabled=enabled;
                item.Button.MinHeight=34;item.Button.Height=36;item.Button.Width=36;
                if(id=="record")recordButton=item.Button;
                if(id=="map")mappingButton=item.Button;
                if(id=="capture")captureButton=item.Button;
            }
            items.Add(item);
        };
        add("back","返回","\uE72B",()=>AndroidKey(n,"back"),android,!paused);
        add("home","主屏幕","\uE80F",()=>AndroidKey(n,"home"),android,!paused);
        add("recent","最近使用","\uE7C4",()=>AndroidKey(n,"recent"),android,!paused);
        add("volume_up","提高音量","\uE995",()=>AndroidKey(n,"volume_up"),android,!paused);
        add("volume_down","降低音量","\uE993",()=>AndroidKey(n,"volume_down"),android,!paused);
        add("power","电源键","\uE7E8",()=>AndroidKey(n,"power"),android,!paused);
        group="应用与文件";
        add("share","文件互通","\uE8B7",()=>Sharing(n),files,!paused);
        add("install","安装应用包","\uE896",()=>SelectFile(n,true),android,!paused);
        add("apps","应用管理","\uE71D",()=>Apps(n),android,!paused);
        add("send","发送文件","\uE898",()=>SelectFile(n,false),files,!paused);
        add("receive","取回文件","\uE118",()=>Receive(n),files,!paused);
        add("outbox","接收目录","\uE8B7",()=>Folder("outbox"),files,true);
        group="设备";
        add("optical","虚拟光驱","\uE958",()=>OpticalDrive(n),all||GenericLinux(n),true);
        group="键鼠与输入";
        add("map","键鼠映射   F7","\uE765",()=>EditMapping(false),android,!paused);
        add("capture","全局捕获   F10","\uE7C9",ToggleCursor,qemu,!paused);
        add("text","替换输入框文字","\uE70F",()=>SetText(n),android,!paused);
        group="画面与录制";
        add("fullscreen","全屏   F11","\uE740",Fullscreen,true,true);
        add("shot","保存截图","\uE722",SaveScreen,true,true);
        add("record","录制画面   F9","\uE714",ToggleRecord,true,!paused);
        add("shots","截图目录","\uE8B7",()=>Folder("screens"),true,true);
        add("metrics","性能面板   F8","\uE9D9",TogglePerformance,true,true);
        add("display","显示设置","\uE7F4",DisplayOptions,true,true);
        add("resolution","分辨率与缩放","\uE799",()=>Resolution(n),android,!paused);
        add("reconnect","重新连接","\uE72C",()=>ReconnectDisplay(),true,!paused);
        group="实例与电源";
        add("pause",paused?"恢复":"暂停",paused?"\uE768":"\uE769",()=>TogglePause(n),qemu,true);
        add("stats","进程统计","\uE9D2",()=>Statistics(n),true,true);
        add("cmd","命令台","\uE756",()=>OpenCommands(n),all||CanRun(n),!paused);
        add("hardware","兼容性检查","\uE7F8",()=>HardwareInfo(n),android,!paused);
        add("status","检查系统状态","\uE946",()=>AndroidStatus(n),android,!paused);
        add("stop","关机","\uE7E8",()=>Stop(n),true,!paused);
        return items;
    }
    void ShowToolMenu(Button anchor,List<ConsoleTool> actions,string name){
        var menu=new ContextMenu{PlacementTarget=anchor,Placement=PlacementMode.Bottom,MinWidth=194};
        foreach(var g in actions.GroupBy(t=>t.Group)){
            var group=new MenuItem{Header=g.Key};
            foreach(var a in g){
                string label=a.Id=="record"&&recording!=null?"停止录制   F9":a.Id=="capture"&&confined?"释放键鼠   Esc":a.Title;
                var item=new MenuItem{Header=label,IsEnabled=a.Enabled,Icon=I(a.Glyph,15,Purple)};
                // WPF restores the old focus as the submenu closes. Capture afterwards.
                item.Click+=(s,e)=>{
                    if(a.Id=="capture")Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,
                        new Action(()=>{if(page==1&&active==name&&IsActive)a.Invoke();}));
                    else a.Invoke();
                };
                group.Items.Add(item);
            }
            if(g.Key=="实例与电源"&&Vms.Obj(name)["avd"]==null){
                group.Items.Add(new Separator());
                var force=new MenuItem{Header="强制关机…",Foreground=B("#B52C47")};
                force.Click+=(s,e)=>ForceStop(name);group.Items.Add(force);
            }
            menu.Items.Add(group);
        }
        menu.Items.Add(new Separator());
        var edit=new MenuItem{Header="自定义工具栏…",Icon=I("\uE713",16,Purple)};
        edit.Click+=(s,e)=>CustomizeTools();menu.Items.Add(edit);
        menu.IsOpen=true;
    }
    FrameworkElement ConsoleLayout(string name,FrameworkElement title,Grid host){
        var items=ConsoleActions(name);
        var top=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};
        var side=Col();var strip=Scroll(side);strip.Width=58;
        var options=Row(Tool("实例设置","\uE713",()=>InstanceSettings(name)));
        var more=Tool("全部工具与自定义","\uE712",()=>{});more.Background=B(Soft);
        more.Click+=(s,e)=>ShowToolMenu(more,items,name);options.Children.Add(more);
        var bar=Pair(Pair(title,top,86),options);
        displayMetrics=T("",12,Muted);
        redrawTools=()=>{
            top.Children.Clear();side.Children.Clear();
            var selected=prefs.Toolbar??DefaultToolbar();
            foreach(var a in items.Where(x=>selected.Contains(x.Id))){
                a.Button.Margin=prefs.ToolsOnSide?new Thickness(2,3,2,3):new Thickness(1,0,1,0);
                if(prefs.ToolsOnSide)side.Children.Add(a.Button);else top.Children.Add(a.Button);
            }
            strip.Visibility=side.Children.Count>0?Visibility.Visible:Visibility.Collapsed;
            displayMetrics.Visibility=prefs.HideMetrics?Visibility.Collapsed:Visibility.Visible;
        };
        redrawTools();
        var body=new DockPanel();
        DockPanel.SetDock(displayMetrics,Dock.Bottom);DockPanel.SetDock(strip,Dock.Right);
        body.Children.Add(displayMetrics.Space(0,9,0,0));body.Children.Add(strip);body.Children.Add(host);
        return StackTop(bar.Space(0,0,0,14),body);
    }
    Form ToolbarForm(){
        var form=new Form(this,"自定义运行窗口","保存"){Width=555};
        var location=form.Pick("工具栏位置",new[]{"顶部","右侧"});
        location.SelectedIndex=prefs.ToolsOnSide?1:0;
        var details=new CheckBox{Content="显示底部画面信息",IsChecked=!prefs.HideMetrics};
        var boxes=new Dictionary<string,CheckBox>();
        var reset=Btn("恢复默认",()=>{
            location.SelectedIndex=0;details.IsChecked=true;
            foreach(var pair in boxes)pair.Value.IsChecked=DefaultToolbar().Contains(pair.Key);
        });
        form.Add(Pair(details,reset).Space(0,14,0,0));
        form.Hint("勾选常用按钮。其余操作仍在「…」中，快捷键保持有效。仅显示当前系统支持的工具。");
        foreach(var g in ConsoleActions(null).GroupBy(t=>t.Group)){
            var grid=new UniformGrid{Columns=3};
            foreach(var a in g){
                var cb=new CheckBox{Content=a.Title,IsChecked=(prefs.Toolbar??DefaultToolbar()).Contains(a.Id),FontSize=13,Margin=new Thickness(0,5,0,5)};
                boxes.Add(a.Id,cb);grid.Children.Add(cb);
            }
            form.Add(Col(T(g.Key,15,Ink,true).Space(0,16,0,4),grid));
        }
        form.Closed+=(s,e)=>{
            if(form.DialogResult!=true)return;
            prefs.Toolbar=boxes.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key).ToList();
            prefs.ToolsOnSide=location.SelectedIndex==1;prefs.HideMetrics=details.IsChecked!=true;
            SavePreferences();foreach(var w in Hosts)if(w.redrawTools!=null)w.redrawTools();
        };
        return form;
    }
    void CustomizeTools(){ToolbarForm().ShowDialog();}
}
