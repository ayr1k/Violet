using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Windows.Media;
using Map=System.Collections.Generic.Dictionary<string,object>;
partial class Shell {
    class Form:Window {
        readonly StackPanel fields=Col();
        public void Add(FrameworkElement item){fields.Children.Add(item);}
        public Form(Shell owner,string title,string action="确定",string cancelLabel="取消",bool defaultAction=true){
            Title=title;Icon=owner.Icon;if(!owner.check)Owner=owner;Width=438;SizeToContent=SizeToContent.Height;MaxHeight=Math.Min(720,SystemParameters.WorkArea.Height-24);
            WindowStartupLocation=WindowStartupLocation.CenterOwner;ResizeMode=ResizeMode.NoResize;
            FontFamily=owner.FontFamily;Background=B("#FCFBFF");ShowInTaskbar=false;

            var cancel=Btn(cancelLabel,()=>DialogResult=false);cancel.IsCancel=true;
            var ok=Btn(action,()=>DialogResult=true,"",true);ok.IsDefault=defaultAction;
            var buttons=Row(cancel.Space(0,0,10,0),ok);buttons.HorizontalAlignment=HorizontalAlignment.Right;
            var body=new DockPanel();buttons.Space(0,22,0,0);DockPanel.SetDock(buttons,Dock.Bottom);
            body.Children.Add(buttons);body.Children.Add(Scroll(fields));
            Content=StackTop(TitleStrip(this,false),body.Space(24,10,24,22));
        }
        public TextBox Field(string caption,string value=""){
            var box=new TextBox{Text=value};fields.Children.Add(T(caption,14,Muted).Space(0,14,0,6));fields.Children.Add(box);return box;
        }
        public ComboBox Pick(string caption,IEnumerable<string> values,bool editable=false){
            var cb=new ComboBox{ItemsSource=values.ToArray(),IsEditable=editable,SelectedIndex=0};
            fields.Children.Add(T(caption,14,Muted).Space(0,14,0,6));fields.Children.Add(cb);return cb;
        }
        public void Hint(string note){
            var t=T(note,13,Muted);t.TextWrapping=TextWrapping.Wrap;fields.Children.Add(t.Space(0,12,0,0));
        }
    }
    static int Positive(TextBox t){
        int n;if(!int.TryParse(t.Text,out n)||n<=0)throw new FormatException("请输入正整数。");return n;
    }
    IEnumerable<string> Images(){return (state.Items("images")).Cast<string>();}
    void AdvancedCreate(){
        var f=new Form(this,"新建实例");var name=f.Field("名称 · 英文字母、数字、短横线或下划线");
        var type=f.Pick("系统",new[]{"Android · 持久化","Linux","Android AVD","Android Live","Alpine Linux · 自动安装"});
        var media=f.Pick("镜像文件或 AVD 名称",Images(),true);
        var sourceMode=Choice(new[]{"安装到系统盘","Live · 每次从 ISO 启动"},0);
        var modeField=SettingField("镜像用途",sourceMode).Space(0,12,0,0);f.Add(modeField);
        var cpu=f.Field("虚拟 CPU 核数","2");var ram=f.Field("内存 · MiB","3072");
        var size=f.Field("Android 数据盘 / Linux 预计安装大小 · GiB","8");
        Action change=()=>{
            bool linux=type.SelectedIndex==1||type.SelectedIndex==4,avd=type.SelectedIndex==2;
            modeField.Visibility=type.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;
            size.IsEnabled=linux||type.SelectedIndex==0;size.Text=type.SelectedIndex==4?"2":linux?"8":"16";
            media.Text="";media.ItemsSource=avd?(state.Obj("host").Items("avds")).Cast<string>().ToArray():
                Images().Where(n=>type.SelectedIndex==4?n.ToLowerInvariant().Contains("alpine-virt"):IsAndroidIso(n)==!linux).OrderByDescending(n=>!linux&&n.ToLowerInvariant().Contains("bliss-v16.")).Concat(Images()).Distinct().ToArray();
            media.SelectedIndex=0;
            if(media.Text!=""&&!avd&&IsAndroidIso(media.Text)==linux){media.SelectedIndex=-1;media.Text="";}
        };
        media.SelectionChanged+=(s,e)=>{
            if(type.SelectedIndex==1)sourceMode.SelectedIndex=Convert.ToString(media.SelectedItem).StartsWith("systemrescue",StringComparison.OrdinalIgnoreCase)?1:0;
            if(type.SelectedIndex==0||type.SelectedIndex==3){
            bool modern=Convert.ToString(media.SelectedItem).ToLowerInvariant().Contains("bliss");
            if(cpu.Text=="2"||cpu.Text=="4")cpu.Text=modern?"4":"2";
            if(ram.Text=="3072"||ram.Text=="4096")ram.Text=modern?"4096":"3072";
        }};
        type.SelectionChanged+=(s,e)=>change();change();
        f.Hint("Android 预设镜像见镜像中心。Live 关机重置。Linux 系统盘按预计大小的 1.5 倍创建。Alpine 自动安装使用 virt 镜像，保留此 ISO 供后续启动。");
        if(f.ShowDialog()!=true)return;
        try{
            bool linux=type.SelectedIndex==1||type.SelectedIndex==4;
            var a=new Map{{"kind",linux?"linux":"android"},{"name",name.Text.Trim()},{"cpu",Positive(cpu)},{"memory_mib",Positive(ram)}};
            if(type.SelectedIndex==0)a.Add("data_gib",Positive(size));
            if(linux)a.Add("installed_gib",Positive(size));
            if(type.SelectedIndex==4)a.Add("profile","alpine");
            if(type.SelectedIndex==1)a.Add("media_mode",sourceMode.SelectedIndex==1?"live":"install");
            if(media.Text.Trim()!="")a.Add(type.SelectedIndex==2?"avd":"iso",media.Text.Trim());
            Run("instance_create",a,"实例已创建",0);
        }catch(Exception e){Error(e);}
    }
    void InstanceMenu(Button button,string id){
        var menu=new ContextMenu();
        Action<string,Action> add=(label,act)=>{var item=new MenuItem{Header=label};item.Click+=(s,e)=>act();menu.Items.Add(item);};
        if(pinned.Contains(id))add("取消窗口固定",()=>ToggleLibraryPin(id));
        else add(HostOf(id)==null?"固定到主窗口":"固定到所在窗口",()=>ToggleLibraryPin(id));
        if(GenericLinux(id)){
            if(BootStage(id)=="pending")add("确认安装结果…",()=>ReviewInstallation(id,false));
            add(Running(id)?"虚拟光驱…":"虚拟光驱与启动恢复…",()=>OpticalDrive(id));
        }
        if(Running(id)){
            if(Vms.Obj(id)["avd"]==null)add(Paused(id)?"恢复运行":"暂停实例",()=>TogglePause(id));
            add("运行统计",()=>Statistics(id));
            if(Persistent(id)&&!Paused(id)){
                add("安装 APK",()=>SelectFile(id,true));add("发送文件",()=>SelectFile(id,false));
                add("应用管理",()=>Apps(id));
            }
            if(!Paused(id))add("关机",()=>Stop(id));
            if(Vms.Obj(id)["avd"]==null)add("强制关机…",()=>ForceStop(id));
        }
        if(Persistent(id)&&!Running(id))add("应用管理",()=>Apps(id));
        if(CanRun(id))add("在命令台打开",()=>OpenCommands(id));

        if(HasPrivateDisk(id)){
            add(Persistent(id)?"管理数据盘":"管理系统盘",()=>{disk=id+"-os";Go(2);});
            if(!Running(id)){
                add("克隆实例",()=>Duplicate(id,false));
                add("创建快照",()=>SaveCheckpoint(id));
            }
        }else if(!Running(id)&&Vms.Obj(id)["iso"]!=null)add("启用持久化",()=>Persist(id));
        add("检查启动条件",()=>{
            try{var p=Bridge.Call("instance_plan",new{name=id});var missing=p.Items("missing");
                MessageBox.Show(this,missing.Length==0?"启动依赖已就绪\n"+p.S("program"):"缺少   "+String.Join(", ",missing),"Violet · "+id);}
            catch(Exception e){Error(e);}
        });
        if(!Running(id))add("移除实例",()=>{
            if(Confirm("移除 "+id+"？专属系统盘或 Android 数据盘及其内容会被永久删除，独立磁盘与 AVD 保留。"))
                Run("instance_remove",new{name=id,confirm=id},"已移除实例");
        });
        menu.PlacementTarget=button;menu.IsOpen=true;
    }
    void CreateDisk(){
        var f=new Form(this,"新建磁盘");var id=f.Field("磁盘名称");
        var kind=f.Pick("类型",new[]{"数据盘","共享盘"});var size=f.Field("虚拟容量 · GiB","32");
        var images=Images().Where(n=>n.ToLowerInvariant().Contains("alpine-virt")).ToArray();
        var format=f.Pick("文件系统",new[]{"空白磁盘"}.Concat(images.Select(n=>"ext4 · "+n)));
        f.Hint("ext4 由离线 Alpine 初始化，挂载给托管 Alpine 后自动出现在 /mnt/violet/<磁盘名>。共享盘允许多台只读，写入必须独占。");
        if(f.ShowDialog()!=true)return;
        try{int n=Positive(size);disk=id.Text.Trim().ToLowerInvariant();var args=new Map{{"volume",disk},{"kind",kind.SelectedIndex==0?"data":"shared"},{"size_gib",n}};
            if(format.SelectedIndex>0)args.Add("ext4_iso",images[format.SelectedIndex-1]);
            Run("volume_create",args,"磁盘已创建");}
        catch(Exception e){Error(e);}
    }
    void Attach(string volume){
        var d=Vols.Obj(volume);var links=d.Obj("attachments");
        string[] names=Vms.Keys.Where(n=>Vms.Obj(n).S("kind")=="linux"&&!Running(n)&&!links.ContainsKey(n)).ToArray();
        if(names.Length==0){MessageBox.Show(this,"请先创建或停止一台尚未挂载此盘的 Linux 实例。","Violet");return;}
        if(links.Count>0&&(d.S("kind")!="shared"||links.Values.Contains("rw"))){MessageBox.Show(this,"磁盘已被独占，请先卸载。","Violet");return;}
        var f=new Form(this,"挂载 · "+volume);var name=f.Pick("目标实例",names);
        var mode=f.Pick("权限",links.Count>0?new[]{"只读"}:d.S("kind")=="shared"?new[]{"只读","读写"}:new[]{"读写","只读"});
        f.Hint(d.S("ext4")=="True"?"托管 Alpine 启动时自动挂载到 /mnt/violet/"+volume+"。其他系统请手动挂载 ext4。":"首次使用空白磁盘，请在客户机中完成分区和格式化。");
        if(f.ShowDialog()==true)Run("volume_attach",new{volume,name=name.Text,mode=mode.Text=="只读"?"ro":"rw"},"已挂载，下一次启动时生效");
    }
    void Grow(string volume){
        var f=new Form(this,"扩容 · "+volume);var size=f.Field("新的总容量 · GiB",Vols.Obj(volume).S("size_gib"));
        bool android=Vols.Obj(volume).S("kind")=="android";
        bool auto=android||(Vols.Obj(volume).S("kind")=="system"&&Vols.Obj(volume).Obj("attachments").Keys.Any(Alpine));
        f.Hint(Vols.Obj(volume).S("ext4")=="True"?"下次以读写模式挂载到托管 Alpine 时会自动扩展 ext4。":auto?"请先关机。下次启动时自动扩展文件系统。"+(android?"Android 最大 512 GiB。":""):"请先停止所有关联实例。仅支持扩容，完成后需要在客户机内扩展分区和文件系统。");
        if(f.ShowDialog()!=true)return;
        try{Run("volume_grow",new{volume,size_gib=Positive(size)},auto?"已扩容，下次启动后生效。":"已扩容。请在客户机内扩展分区和文件系统。");}
        catch(Exception e){Error(e);}
    }
}
