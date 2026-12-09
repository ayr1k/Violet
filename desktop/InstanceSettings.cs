using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Shell {
    static bool ClipboardEnabled(Map instance,bool android){
        var value=instance.S("desktop_clipboard");
        return value=="True"||(value==""&&android);
    }
    static ComboBox Choice(string[] choices,int index){
        return new ComboBox{ItemsSource=choices,SelectedIndex=index,MinWidth=122};
    }
    static FrameworkElement SettingField(string title,FrameworkElement field){
        return Col(T(title,13,Muted).Space(0,0,0,6),field);
    }
    static FrameworkElement SettingGroup(string heading,params UIElement[] fields){
        var panel=Col(T(heading,16,Ink,true));
        foreach(FrameworkElement field in fields)panel.Children.Add(field.Space(0,11,0,0));
        return Box(panel,White,12,15).Space(0,10,0,0);
    }
    Form MachineForm(string id,out Func<Map> collect){
        var vm=Vms.Obj(id);bool live=Running(id),qemu=vm["avd"]==null,android=Persistent(id),alpine=Alpine(id);
        bool bliss=android&&vm.S("iso").ToLowerInvariant().Contains("bliss-v16.");
        bool removable=vm.S("kind")=="linux"&&!alpine;
        var diskId=DiskId(id);
        var f=new Form(this,"实例设置",live?"完成":"保存设置"){Width=570};
        f.Add(Pair(T(id,18,Purple,true),Dot(live?(Paused(id)?"已暂停":"运行中"):"已关机",live)).Space(0,6,0,0));
        if(live)f.Hint("关机后可修改处理器、内存和启动配置。");
        Func<Map> read=null;
        string original=null;
        var serializer=new System.Web.Script.Serialization.JavaScriptSerializer();
        Action<Action> next=action=>{
            if(!live){
                bool dirty=true;
                try{dirty=serializer.Serialize(read())!=original;}catch(FormatException){}
                if(dirty&&MessageBox.Show(f,"当前修改尚未保存。放弃修改并继续吗？","Violet",MessageBoxButton.OKCancel,
                    MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
            }
            f.DialogResult=false;action();
        };
        if(live&&android&&!Paused(id)){
            var size=Choice(new[]{"选择分辨率与缩放…"}.Concat(ResolutionOptions).ToArray(),0);
            var apply=Btn("应用",()=>next(()=>ApplyResolution(id,size.SelectedIndex-1)));
            apply.IsEnabled=false;size.SelectionChanged+=(s,e)=>apply.IsEnabled=size.SelectedIndex>0;
            f.Add(SettingGroup("运行时显示",Pair(size,apply.Space(10,0,0,0))));
        }
        var cpu=new TextBox{Text=vm.S("cpu")};var ram=new TextBox{Text=vm.S("memory_mib")};
        var gpu=Choice(new[]{"软件渲染","VirGL / ANGLE · 实验"},vm.S("gpu")=="True"?1:0);
        var sound=Choice(new[]{"关闭","扬声器 · 标准","扬声器 · 增大缓冲"},vm.S("audio")=="True"?(vm.S("audio_buffered")=="True"?2:1):0);
        var hardware=Col(Pair(SettingField("虚拟 CPU · 核",cpu).Space(0,0,12,0),SettingField("内存 · MiB",ram),225));
        if(qemu){
            sound.ToolTip="声音断续时可试用增大缓冲。48 kHz 双声道，80 毫秒缓冲，可能增加延迟。";
            var output=SettingField("声音输出",sound);
            hardware.Children.Add((bliss?Pair(SettingField("图形渲染",gpu).Space(0,0,12,0),output,225):(FrameworkElement)output).Space(0,12,0,0));
        }
        var video=Choice(new[]{"自动 · 根据镜像选择","VirtIO · 半虚拟化显示","标准 VGA · 兼容模式"},
            vm.S("virtio_video")=="True"?1:vm.S("virtio_video")=="False"?2:0);
        if(removable)hardware.Children.Add(SettingField("Linux 显示适配器",video).Space(0,12,0,0));
        var linuxCpu=Choice(new[]{"硬件加速 · WHPX","Fedora 快速兼容 · WHPX","应急启动 · 软件模拟"},
            vm.S("linux_compatibility")=="True"?2:vm.S("fedora_whpx")=="True"?1:0);
        if(removable){
            linuxCpu.ToolTip="Violet 会为已安装的 Fedora 自动准备快速兼容。软件模拟适合临时应急。";
            hardware.Children.Add(SettingField("Linux CPU 模式",linuxCpu).Space(0,12,0,0));
        }
        hardware.IsEnabled=!live;
        var clip=Choice(new[]{"关闭","与 Windows 共享纯文本"},ClipboardEnabled(vm,android)?1:0);
        if(removable||android){
            clip.IsEnabled=!live;
            var hint=T(android?"在实例窗口内使用 Ctrl+C、Ctrl+X 或 Ctrl+V。":
                "Violet 会在下次启动已安装的系统时准备剪贴板。Linux 终端也支持 Ctrl+Shift+C 和 Ctrl+Shift+V。",13,Muted);
            hint.TextWrapping=TextWrapping.Wrap;
            hardware.Children.Add(SettingField("共享剪贴板",Col(clip,hint)).Space(0,12,0,0));
        }
        var linuxFiles=Choice(new[]{"关闭","启用"},vm.S("desktop_files")=="True"?1:0);
        if(removable){
            var hint=T("启动后在 ~/Violet/Shared 中交换文件。可拖入文件，或使用实例工具栏发送和取回。",13,Muted);
            hint.TextWrapping=TextWrapping.Wrap;
            hardware.Children.Add(SettingField("Linux 文件互通",Col(linuxFiles,hint)).Space(0,12,0,0));
            if(vm.S("desktop_setup").StartsWith("unsupported",StringComparison.Ordinal)){
                var unavailable=T("上次未完成 Linux 桌面集成。可在 Violet 数据目录的 logs 中查看 linux-setup-"+id+".log。",13,Muted);
                unavailable.TextWrapping=TextWrapping.Wrap;
                hardware.Children.Add(unavailable.Space(0,8,0,0));
            }
        }
        f.Add(SettingGroup("硬件",hardware));
        if(removable){
            f.Add(Btn("Fedora 兼容设置",()=>{
                var setup=new Form(this,"Fedora 快速兼容","完成"){Width=570};
                if(!check)setup.Owner=f;
                setup.Hint("在 Fedora 的终端运行下面的启用命令。关机后将 CPU 模式改为 Fedora 快速兼容，再重新启动。它会保留 WHPX，仅关闭这台 Fedora 客户机的用户态 Shadow Stack。");
                setup.Add(SettingField("启用",new TextBox{Text="sudo grubby --update-kernel=ALL --args=nousershstk",IsReadOnly=true}));
                setup.Add(SettingField("恢复默认",new TextBox{Text="sudo grubby --update-kernel=ALL --remove-args=nousershstk",IsReadOnly=true}).Space(0,10,0,0));
                setup.ShowDialog();
            }).Space(0,10,0,0));
        }
        var network=Choice(new[]{"离线","NAT 网络"},vm.S("nat")=="True"?1:0);
        var ports=new TextBox{Text=vm.S("forwards")};
        if(alpine||android){
            var fields=Col(network);
            if(alpine){
                ports.IsEnabled=network.SelectedIndex==1;
                network.SelectionChanged+=(s,e)=>ports.IsEnabled=network.SelectedIndex==1;
                fields.Children.Add(SettingField("端口映射 · 例如 18080:80,13000:3000",ports).Space(0,10,0,0));
            }
            fields.IsEnabled=!live;
            var warning=T(alpine?"离线会清除端口映射。NAT 允许访问外网、主机和局域网。":"NAT 允许访问外网、主机和局域网。仅建议连接可信网络。",13,Muted);
            warning.TextWrapping=TextWrapping.Wrap;
            f.Add(SettingGroup("网络",fields,warning));
        }
        var media=Choice(new[]{""}.Concat(Images()).ToArray(),0);
        media.IsEditable=true;media.Text=vm.S("iso");media.IsEnabled=!live;
        var storage=Col();
        var boot=vm.Obj("boot");
        var order=Choice(new[]{"自动","系统盘优先","光驱优先"},DeviceIndex(boot.S("order")));
        var once=Choice(new[]{"遵循启动策略","系统盘","光驱"},DeviceIndex(boot.S("next")));
        var after=Choice(new[]{"询问我","自动弹出","始终保留"},boot.S("after")=="auto"?1:boot.S("after")=="keep"?2:0);
        var purpose=Choice(new[]{"安装系统","Live · 从 ISO 启动"},boot.S("stage")=="live"?1:0);
        if(removable){
            var policy=Col(SettingField("启动 ISO · 留空弹出",media),
                Pair(SettingField("镜像用途",purpose).Space(0,0,12,0),SettingField("安装完成后",after),225).Space(0,12,0,0),
                Pair(SettingField("启动策略",order).Space(0,0,12,0),SettingField("仅下次开机",once),225).Space(0,12,0,0));
            policy.IsEnabled=!live;
            Action sync=()=>{
                bool mounted=media.Text.Trim()!="";
                purpose.IsEnabled=mounted;after.IsEnabled=mounted&&purpose.SelectedIndex==0;
            };
            media.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((s,e)=>sync()));
            purpose.SelectionChanged+=(s,e)=>sync();sync();
            var optical=Btn(live?"虚拟光驱":"启动恢复",()=>next(()=>OpticalDrive(id)));
            var summary=Pair(T("BIOS   ·   "+BootLabel(boot.S("stage")),14,Purple,true),optical);
            f.Add(SettingGroup("启动与固件",summary,policy));
        }
        else{
            var source=T(vm.S("avd")!=""?vm.S("avd"):vm.S("iso"),13,Muted);
            source.ToolTip=source.Text;storage.Children.Add(source);
        }
        foreach(string key in vm.Obj("disks").Keys){
            var v=Vols.Obj(key);if(v==null)continue;
            var open=Btn("管理",()=>next(()=>{disk=key;Go(2);}));
            storage.Children.Add(Pair(Col(T(key,14,Ink,true),T(TypeName(v)+"    ·    "+Usage(v),13,Muted)),open).Space(0,10,0,0));
        }
        f.Add(SettingGroup(removable?"虚拟磁盘":"启动与磁盘",storage));
        f.Add(Pair(T("所有实例共用的显示与录制偏好",13,Muted),Btn("显示设置",()=>next(DisplayOptions))).Space(0,14,0,0));
        read=()=>{
            var args=new Map{{"name",id},{"cpu",Positive(cpu)},{"memory_mib",Positive(ram)}};
            if(diskId!="")args["if_disk_id"]=diskId;
            if(qemu)args["audio"]=new[]{"off","dsound","dsound-buffered"}[sound.SelectedIndex];
            if(bliss)args["graphics"]=gpu.SelectedIndex==1?"virgl":"software";
            if(removable||android)args["clipboard"]=clip.SelectedIndex==1?"shared":"off";
            if(alpine||android)args["network"]=network.SelectedIndex==1?"nat":"offline";
            if(alpine)args["forwards"]=network.SelectedIndex==1?ports.Text.Trim():"";
            if(removable){
                bool mounted=media.Text.Trim()!="";
                args["iso"]=media.Text.Trim();
                args["media_mode"]=mounted&&purpose.SelectedIndex==1?"live":"install";
                args["after_install"]=new[]{"ask","auto","keep"}[after.SelectedIndex];
                args["boot_order"]=mounted?DeviceCode(order.SelectedIndex):"auto";
                args["next_boot"]=mounted?DeviceCode(once.SelectedIndex):"auto";
                args["linux_video"]=new[]{"auto","virtio","std"}[video.SelectedIndex];
                args["linux_cpu"]=new[]{"whpx","fedora_whpx","compatibility"}[linuxCpu.SelectedIndex];
                args["linux_files"]=linuxFiles.SelectedIndex==1?"shared":"off";
            }
            return args;
        };
        collect=read;
        if(!live)original=serializer.Serialize(read());
        return f;
    }
    void InstanceSettings(string id){
        if(!Available())return;
        bool live=Running(id);
        Func<Map> collect;
        var f=MachineForm(id,out collect);
        if(f.ShowDialog()!=true||live)return;
        try{Run("instance_settings",collect(),"已保存 "+id+" 的设置，下次启动生效。");}
        catch(Exception e){Error(e);}
    }
}
