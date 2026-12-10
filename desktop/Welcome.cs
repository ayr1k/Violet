using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Shell {
    bool HasEngine{get{return state.Obj("host").S("qemu")!="";}}
    bool HasWhp{get{return state.Obj("host").S("whp")=="True";}}
    FrameworkElement Welcome(){
        var list=Col(T("欢迎使用 Violet",25,Ink,true),T("从一台你自己配置的虚拟机开始。",15,Muted).Space(0,6,0,22));
        list.Children.Add(Dot(HasWhp?"Windows 虚拟化平台已就绪":"检查 Windows 虚拟化平台",HasWhp));
        list.Children.Add(Dot(HasEngine?"已找到 QEMU":"安装 QEMU 运行引擎",HasEngine).Space(0,10,0,10));
        list.Children.Add(Dot(Images().Any()?"已有 "+Images().Count()+" 个本地镜像":"下载或导入系统镜像",Images().Any()));
        list.Children.Add(Row(Btn("发行版发现中心",()=>Go(9),"\uE896",!HasEngine||!Images().Any()),Btn("新建实例",CreateInstance,"\uE710",HasEngine&&Images().Any()).Space(10,0,0,0)).Space(0,28,0,0));
        var banner=Box(Pair(list,Pic(0,140,140)),Soft,16,28);banner.VerticalAlignment=VerticalAlignment.Top;
        return Scroll(banner);
    }
    void OpenHelper(string url){try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}catch(Exception ex){Error(ex);}}
    void Acquire(Media item,bool local,bool repair=false){
        if(busy||exiting||exitApproved)return;
        if(repair&&MessageBox.Show(this,"请先关闭所有实例。将从本地安装包重新解包 QEMU，原引擎保留在 runtime 下的独立备份目录。","修复 QEMU",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
        string source=item.Url,seven=Media.Extractor(),rootPath=RootPath;
        if(local){
            var picker=new Microsoft.Win32.OpenFileDialog{Title="导入 "+item.Title,FileName=item.FileName,Filter=item.Engine?"QEMU 安装包|*.exe":"系统镜像|*.iso"};
            if(picker.ShowDialog(this)!=true)return;source=picker.FileName;
        }
        if(item.Engine&&seven==null){
            var pick=new Microsoft.Win32.OpenFileDialog{Title="选择已安装的 7z.exe",Filter="7-Zip|7z.exe"};
            if(pick.ShowDialog(this)!=true)return;seven=pick.FileName;
        }
        if(!repair){QueueMedia(item,source,seven,rootPath);return;}
        // A manual engine replacement stays exclusive while it swaps the runtime.
        var cancel=new CancellationTokenSource();
        var progress=T("正在准备…",14,Muted);
        var dialog=new Window{Owner=this,Title=item.Title,Width=400,Height=164,ResizeMode=ResizeMode.NoResize,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=FontFamily};
        dialog.Content=DialogFrame(dialog,Col(progress,Btn("取消",cancel.Cancel).Space(0,14,0,0)).Space(20,18,20,12));
        busy=true;bool done=false;Exception failure=null;
        dialog.Closing+=(s,e)=>{if(!done){cancel.Cancel();e.Cancel=true;}};
        dialog.Loaded+=async (s,e)=>{
            try{
                bool cached=await Task.Run(()=>item.Acquire(rootPath,source,seven,cancel.Token,n=>Dispatcher.BeginInvoke(new Action(()=>progress.Text=n)),repair));
                state=await Task.Run(()=>Bridge.Call("inventory"));Go(9);message.Text=item.Title+(cached?" 已从下载目录校验并导入":" 已就绪");
            }catch(Exception ex){if(cancel.IsCancellationRequested)message.Text="已取消。";else failure=ex;}
            finally{done=true;busy=false;dialog.Close();cancel.Dispose();}
        };
        dialog.ShowDialog();
        if(failure!=null)Error(failure);
    }
    Form ChooseInstanceForm(out ComboBox system,out Media[] choices){
        var f=new Form(this,"新建实例","下一步"){Width=516};
        var local=new System.Collections.Generic.HashSet<string>(Images(),StringComparer.OrdinalIgnoreCase);
        choices=Media.Catalog.Where(m=>!m.Engine&&local.Contains(m.FileName)).ToArray();
        system=f.Pick("选择系统",choices.Select(x=>x.Purpose+"  ·  "+x.Title).Concat(new[]{"高级创建"}));
        f.Hint(choices.Length==0?"可在发行版发现中心下载系统镜像，或用高级创建选择其他 ISO、Live 或 AVD。":
            "向导会推荐资源配置。其他 ISO、Live 或 AVD 请使用高级创建。");
        return f;
    }
    void CreateInstance(){
        ComboBox system;Media[] choices;
        var f=ChooseInstanceForm(out system,out choices);
        if(check){CaptureForm(f,"wizard");return;}
        if(f.ShowDialog()!=true)return;
        if(system.SelectedIndex==choices.Length)AdvancedCreate();else Guided(choices[system.SelectedIndex]);
    }
    static Map GuidedArgs(Media item,string name,int cpu,int ram,int diskSize,bool accelerated){
        if(item.Engine)throw new ArgumentException("请选择系统镜像。");
        var args=new Map{{"name",name},{"kind",item.Linux?"linux":"android"},{"iso",item.FileName},
            {"cpu",cpu},{"memory_mib",ram},{item.Linux?"installed_gib":"data_gib",diskSize}};
        if(item.Virgl)args.Add("graphics",accelerated?"virgl":"software");
        if(item.Mode=="alpine")args.Add("profile","alpine");
        else if(item.Linux)args.Add("media_mode",item.Mode);
        return args;
    }
    Form GuidedForm(Media item,out Func<Map> collect){
        var f=new Form(this,"配置实例","创建实例"){Width=484};
        f.Hint(item.Title+"   ·   "+item.Purpose);
        var name=f.Field("名称 · 英文字母、数字、短横线或下划线");
        var cpu=f.Field("虚拟 CPU 核数",item.Cpu.ToString());
        var ram=f.Field("内存 · MiB",item.MemoryMiB.ToString());
        var diskSize=f.Field(item.Linux?"预计安装大小 · GiB，系统盘为 1.5 倍":"数据盘 · GiB",item.DiskGiB.ToString());
        var graphics=item.Virgl?f.Pick("图形加速",new[]{"VirGL / ANGLE · 推荐","软件渲染 · 兼容"}):null;
        if(item.Mode=="alpine")f.Hint("将离线安装 Alpine。请保留原始镜像，首次登录后设置 root 密码。");
        else if(item.Mode=="install")f.Hint("使用 NAT 网络。按安装向导操作。提示移除介质时，选择「… → 设备 → 虚拟光驱」弹出 ISO，再回到客户机按 Enter。");
        else if(item.Mode=="live")f.Hint("使用 NAT 网络。每次从 ISO 启动维护环境，系统盘为空白工作盘。请仅挂载需要维护的虚拟磁盘。");
        else f.Hint("首次开机需要初始化 Android 桌面。数据盘保留用户数据，默认离线。"+(item.Id=="Android81"?"此版本适合旧应用测试。":""));
        collect=()=>GuidedArgs(item,name.Text.Trim(),Positive(cpu),Positive(ram),Positive(diskSize),graphics!=null&&graphics.SelectedIndex==0);
        return f;
    }
    async void Guided(Media item){
        if(!HasEngine||!HasWhp||!Images().Contains(item.FileName,StringComparer.OrdinalIgnoreCase)){
            RevealMedia(HasEngine?item:Media.Catalog.Single(m=>m.Engine));message.Text="请先准备 WHP、QEMU 和所选镜像。";return;
        }
        Func<Map> collect;
        var f=GuidedForm(item,out collect);
        if(f.ShowDialog()!=true||busy)return;
        try{
            var a=collect();string id=a.S("name");
            if(id==""||Vms.ContainsKey(id))throw new ArgumentException("请填写未使用的实例名称。");
            busy=true;pane.IsEnabled=false;message.Text="正在检查硬件和镜像…";
            string file=Path.Combine(RootPath,"images",item.FileName);
            await Task.Run(()=>{Bridge.Call("host_probe");item.Verify(file,CancellationToken.None,n=>{});});
            busy=false;pane.IsEnabled=true;
            Run("instance_create",a,"实例已创建",0);
        }catch(Exception ex){busy=false;pane.IsEnabled=true;message.Text="创建未完成";Error(ex);}
    }
}
