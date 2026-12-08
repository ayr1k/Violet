using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

partial class Shell {
    bool exchangeActive;
    bool Available(){
        if(busy||androidBusy){message.Text="正在处理上一项操作，请稍后重试。";return false;}
        return true;
    }
    void AcceptFile(FrameworkElement host,string name){
        host.AllowDrop=true;
        host.PreviewDragOver+=(s,e)=>{
            e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
        };
        host.PreviewDrop+=(s,e)=>{
            e.Handled=true;
            try{
                var files=e.Data.GetData(DataFormats.FileDrop) as string[];
                if(files==null||files.Length==0||!Available())return;
                if(files.Any(Directory.Exists))PreviewShare(name,files,DiskId(name));
                else if(Persistent(name)&&files.Any(PackagePlan.IsPackage)){
                    if(files.All(PackagePlan.IsPackage))Install(name,files);
                    else if(Confirm("同时拖入了应用包和普通文件。要全部作为文件发送吗？应用不会自动安装。"))SendFiles(name,files);
                }
                else SendFiles(name,files);
            }catch(Exception ex){Error(ex);}
        };
    }
    void SelectFile(string name,bool apk){
        if(!Available())return;
        var dialog=new OpenFileDialog{Multiselect=true,Title=apk?"选择应用包或同一应用的分包":"发送文件到 "+name,
            Filter=apk?"Android 应用|*.apk;*.apks;*.xapk;*.apkm":"所有文件|*.*",CheckFileExists=true};
        if(dialog.ShowDialog(this)!=true)return;
        if(apk)Install(name,dialog.FileNames);else SendFiles(name,dialog.FileNames);
    }
    static string SizeLabel(long bytes){
        return bytes<1048576?Math.Ceiling(bytes/1024.0).ToString("0")+" KiB":(bytes/1048576.0).ToString("0.##")+" MiB";
    }
    Form PackageDialog(string name,PackagePlan plan,bool start){
        var f=new Form(this,"安装应用",start?"启动并安装":"安装");
        string[] titles=plan.Titles;
        f.Add(Box(Pair(T(name,16,Ink,true),T(titles.Length+" 个 APK    ·    "+SizeLabel(plan.Total),14,Purple,true)),Soft,10,14).Space(0,12,0,0));
        var list=Col();
        foreach(string title in titles){
            var line=T(title,14,Ink);line.ToolTip=title;
            list.Children.Add(line.Space(0,4,0,4));
        }
        var scroll=Scroll(list);scroll.MaxHeight=164;
        f.Add(Box(scroll,White,10,12).Space(0,10,0,0));
        var abis=plan.Abis;
        string abi=abis.Length==0?(plan.IncompleteScan?"未完整识别":"未检测到原生库"):String.Join(" · ",abis.Take(5));
        var note=T(plan.Advice(Vms.Obj(name).S("iso").ToLowerInvariant().Contains("bliss-v16.")),13,Muted);
        note.TextWrapping=TextWrapping.Wrap;
        f.Add(Box(Col(T("架构检查    "+abi,14,plan.ArmOnly?"#995112":Purple,true),note.Space(0,6,0,0)),plan.ArmOnly?"#FFF5E7":White,10,12).Space(0,10,0,0));
        if(plan.Universal)f.Hint("已识别 universal.apk，仅安装这个通用版本。");
        else if(titles.Length>1)f.Hint("所有分包会一起提交给 Android。请确认它们属于同一应用，并且与设备兼容。");
        if(start)f.Hint("将启动此实例，等待 Android 就绪后安装。完成后实例保持运行。");
        f.Hint("安装可能更新已有应用。请确认来源可信。");
        return f;
    }
    async void Install(string name,string[] files){
        if(!Available())return;
        if(Paused(name)){message.Text="请先恢复实例。";return;}
        string rootDir=RootPath,disk=DiskId(name);
        bool start=!Running(name),attempted=false,reload=false;
        exchangeActive=busy=true;
        try{
            message.Text="正在检查应用包…";
            using(var plan=await Task.Run(()=>PackagePlan.Inspect(files))){
                message.Text="";
                if(PackageDialog(name,plan,start).ShowDialog()!=true)return;
                attempted=true;
                pane.IsEnabled=false;
                await Task.Run(()=>plan.Install(rootDir,name,disk,start,
                    note=>Dispatcher.Invoke(new Action(()=>message.Text=note))));
                state=await Task.Run(()=>Bridge.Call("inventory"));
                if(page!=1){appVm=name;Go(6);}
                message.Text="已安装到 "+name+"    ·    "+plan.Titles.Length+" 个 APK";
            }
        }catch(Exception e){
            if(start&&attempted){
                reload=true;
            }
            message.Text=attempted?"安装未完成。":"未安装应用，请检查文件。";
            Error(e);
        }finally{exchangeActive=busy=false;pane.IsEnabled=true;if(reload)Refresh();}
    }
    void SendFiles(string name,string[] files){
        if(!Available())return;
        if(!Running(name)||Paused(name)){message.Text="请先启动或恢复实例，再发送普通文件。";return;}
        if(files.Length<1||files.Length>64||files.Any(p=>!File.Exists(p))){
            message.Text="每次可发送 1 至 64 个普通文件，不支持文件夹。";return;
        }
        if(!Confirm("发送 "+files.Length+" 个文件到 "+name+" 的 "+(Alpine(name)?"/root/Violet":"下载目录")+"？\n\n"+
            String.Join("\n",files.Take(7).Select(Path.GetFileName))+(files.Length>7?"\n…":"")))return;
        TransferFiles(name,files,false,false);
    }
    Form FileDialog(string name,string[] paths,out List<CheckBox> rows,out CheckBox keep,out TextBox manual){
        var f=new Form(this,"取回文件","接收所选文件"){Width=520};
        var search=f.Field(name+"   ·   搜索文件名或路径");
        var list=Col();
        var checks=new List<CheckBox>();
        var picked=T("",13,Purple,true);
        var empty=T("没有匹配的文件",14,Muted);list.Children.Add(empty);
        Action count=()=>{picked.Text="已选 "+checks.Count(c=>c.IsChecked==true)+" / "+checks.Count;};
        foreach(string path in paths){
            int slash=path.LastIndexOf('/');
            var title=T(path.Substring(slash+1),14,Ink,true);
            var detail=T(path.Substring(0,slash+1),12,Muted);
            var c=new CheckBox{Content=Col(title,detail.Space(0,3,0,0)),Tag=path,ToolTip=path,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Center,
                Margin=new Thickness(2,6,0,6)};
            c.Checked+=(s,e)=>count();c.Unchecked+=(s,e)=>count();
            checks.Add(c);list.Children.Add(c);
        }
        Action filter=()=>{
            foreach(var c in checks)c.Visibility=((string)c.Tag).IndexOf(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0?Visibility.Visible:Visibility.Collapsed;
            empty.Visibility=checks.Any(c=>c.Visibility==Visibility.Visible)?Visibility.Collapsed:Visibility.Visible;
        };
        search.TextChanged+=(s,e)=>filter();filter();count();
        var all=Btn("选择可见项",()=>{foreach(var c in checks.Where(c=>c.Visibility==Visibility.Visible))c.IsChecked=true;});
        var clear=Btn("清空",()=>{foreach(var c in checks)c.IsChecked=false;});
        f.Add(Pair(picked,Row(all,clear.Space(8,0,0,0))).Space(0,12,0,8));
        var scroll=Scroll(list);scroll.Height=185;
        f.Add(Box(scroll,White,12,10));
        manual=f.Field("也可输入一个完整路径（可选）");
        keep=new CheckBox{Content="常见文档、图片和音视频保留原名",IsChecked=true,FontSize=14};
        f.Add(keep.Space(0,14,0,0));
        f.Hint("最多显示 200 个文件。文件保存到 outbox，同名自动编号。其他类型保留随机 .bin 名称，不会自动打开。");
        rows=checks;
        return f;
    }
    void Receive(string name){
        string disk=DiskId(name);
        AndroidAction(name,"正在读取文件…",()=>Bridge.Call("guest_files",new{name,if_disk_id=disk},name),r=>{
            var paths=r.Items("paths").Cast<string>().Distinct().OrderBy(p=>p.Substring(p.LastIndexOf('/')+1)).ToArray();
            List<CheckBox> rows;CheckBox keep;TextBox manual;
            var f=FileDialog(name,paths,out rows,out keep,out manual);
            if(rows.Count==1)rows[0].IsChecked=true;
            manual.ToolTip=Alpine(name)?"/root/Violet/…":"/sdcard/Download/…";
            if(f.ShowDialog()!=true)return;
            var selected=rows.Where(c=>c.IsChecked==true).Select(c=>(string)c.Tag).Concat(new[]{manual.Text.Trim()}).Where(path=>path.Length!=0).Distinct().ToArray();
            if(selected.Length==0){message.Text="未选择文件。";return;}
            TransferFiles(name,selected,true,keep.IsChecked==true,disk);
        });
    }
    async void TransferFiles(string name,string[] files,bool pull,bool keep,string boundDisk=null,SharedFiles share=null){
        if(!Available())return;
        string rootDir=RootPath,disk=boundDisk??DiskId(name);
        var errors=new List<string>();
        int success=0,opaque=0;long bytes=0;
        var title=T(share!=null?"共享文件 · "+name:(pull?"接收到 Windows":"发送到 "+name),19,Ink,true);
        var status=T("",14,Muted);
        var bar=new ProgressBar{Minimum=0,Maximum=files.Length,Height=6,Foreground=B(Purple),Background=B(Soft)};
        bool stop=false,finished=false;
        var cancel=Btn("当前文件完成后停止",()=>{stop=true;title.Text="正在完成当前文件…";});
        cancel.HorizontalAlignment=HorizontalAlignment.Right;
        var dialog=new Window{Owner=this,Title="Violet · 文件传输",FontFamily=FontFamily,Background=B("#FCFBFF"),
            Width=440,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Content=Col(title,status.Space(0,16,0,10),bar,cancel.Space(0,18,0,0)).Space(24,24,24,22)};
        dialog.Background=B("#FCFBFF");dialog.FontFamily=FontFamily;
        var content=(FrameworkElement)dialog.Content;dialog.Content=null;
        dialog.Content=StackTop(TitleStrip(dialog,false),content);
        dialog.Closing+=(s,e)=>{if(!finished){stop=true;e.Cancel=true;title.Text="正在完成当前文件…";}};
        exchangeActive=busy=true;pane.IsEnabled=false;
        try{
            dialog.Show();
            for(int i=0;i<files.Length&&!stop;i++){
                string file=files[i],leaf=file.Substring(Math.Max(file.LastIndexOf('/'),file.LastIndexOf('\\'))+1);
                status.Text=(i+1)+" / "+files.Length+"    "+leaf;
                try{
                    var result=await Task.Run(()=>share!=null?(share.Upload.ContainsKey(file)?share.Send(file):share.Fetch(file)):pull?BatchFiles.Pull(rootDir,name,disk,file,keep):BatchFiles.Push(rootDir,name,disk,file));
                    bytes+=Convert.ToInt64(result["bytes"]);success++;
                    if(pull&&result.S("path").EndsWith(".bin",StringComparison.OrdinalIgnoreCase))opaque++;
                }catch(Exception ex){
                    errors.Add(leaf+"  ·  "+ex.Message);
                    if(ex.Message.Contains("instance disk changed"))break;
                }
                bar.Value=i+1;
            }
        }catch(Exception ex){errors.Add(ex.Message);}
        finally{finished=true;dialog.Close();pane.IsEnabled=true;exchangeActive=busy=false;Activate();}
        message.Text=(stop?"已停止    ":"")+(share!=null?"已传输 ":pull?"已接收 ":"已发送 ")+success+" / "+files.Length+"    ·    "+SizeLabel(bytes)+
            (opaque>0?"    ·    "+opaque+" 个保留为 .bin":"");
        if(errors.Count>0)MessageBox.Show(this,String.Join("\n",errors.Take(8))+(errors.Count>8?"\n…":""),"未完成的文件 · "+errors.Count);
        if(pull&&success>0)Folder("outbox");
    }
}
