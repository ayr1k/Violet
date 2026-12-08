using System;
using System.Linq;
using System.IO;
using Map=System.Collections.Generic.Dictionary<string,object>;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

partial class Shell {
    string jobName,jobInput="",jobOutput="",jobStatus="尚未运行";
    bool jobBusy;
    string jobFile,jobFileOwner;
    void JobFiles(string name){
        try{
            var f=new Form(this,"选择输入文件 · "+name);
            var files=new[]{"不传入文件"}.Concat(Directory.GetFiles(Path.Combine(RootPath,"inbox")).Select(p=>Path.GetFileName(p)));
            var picked=f.Pick("inbox 中的文件 · 最大 16 MiB",files);
            if(jobFileOwner==name&&jobFile!=null)picked.SelectedItem=jobFile;
            f.Hint("在命令中用 $VIOLET_INPUT 读取文件。将结果写入 $VIOLET_OUTPUT 可取回最多 256 KiB，保存到 outbox。");
            if(f.ShowDialog()!=true)return;
            jobFileOwner=name;jobFile=picked.SelectedIndex>0?picked.Text:null;Go(5);
        }catch(Exception e){Error(e);}
    }
    bool CanRun(string n){
        var vm=Vms.Obj(n);
        if(Paused(n))return false;
        if(Running(n))return (Alpine(n)&&vm.Obj("run")["monitor"]!=null)||Persistent(n)||vm["avd"]!=null||vm.Obj("run")["ssh"]!=null;
        return Alpine(n)||vm.S("kind")=="linux"&&vm.S("iso").IndexOf("alpine",StringComparison.OrdinalIgnoreCase)>=0;
    }
    void OpenCommands(string n){jobName=n;Go(5);}
    static TextBox Editor(string value,bool output){
        return new TextBox{Text=value,IsReadOnly=output,AcceptsReturn=true,AcceptsTab=true,FontFamily=new FontFamily("Cascadia Mono, Consolas"),
            FontSize=14,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            Background=B(output?"#201D33":White),Foreground=B(output?"#F3F1FF":Ink),BorderThickness=new Thickness(0),
            Padding=new Thickness(6),TextWrapping=TextWrapping.NoWrap};
    }
    FrameworkElement Commands(){
        var options=Vms.Keys.Where(CanRun).ToList();
        if(jobBusy&&jobName!=null&&!options.Contains(jobName))options.Insert(0,jobName);
        if(!options.Contains(jobName))jobName=options.FirstOrDefault();
        var list=new ComboBox{MinWidth=130,MaxWidth=210,ItemsSource=options,SelectedItem=jobName,IsEnabled=!jobBusy};
        list.SelectionChanged+=(s,e)=>{if(list.SelectedItem!=null)OpenCommands(list.SelectedItem.ToString());};
        var actionsTop=Row();
        if(jobName!=null&&Vms.ContainsKey(jobName)&&!Running(jobName)){
            string n=jobName;
            var attach=Tool("选择输入文件","\uE723",()=>JobFiles(n));
            attach.IsEnabled=!jobBusy;actionsTop.Children.Add(attach);
            actionsTop.Children.Add(Tool("打开输入目录","\uE838",()=>Folder("inbox")));
        }
        actionsTop.Children.Add(Btn("AI 任务",AiTasks).Space(0,0,8,0));
        actionsTop.Children.Add(Tool("打开接收目录","\uE8B7",()=>Folder("outbox")));
        actionsTop.Children.Add(list.Space(8,0,0,0));
        var head=Heading("命令台",actionsTop);
        bool batch=jobName!=null&&Vms.ContainsKey(jobName)&&Vms.Obj(jobName).S("kind")=="linux"&&(!Running(jobName)||Vms.Obj(jobName).Obj("run")["monitor"]==null);
        string note=jobName==null?"启动持久化 Android，或选择已关机并挂载 Alpine virt 镜像的实例。":
            batch&&Alpine(jobName)?"从专属系统盘离线启动 Alpine，以 root 执行后自动关机。根目录中的文件会保留。":
            batch?"离线启动 Alpine，以 root 执行后自动关机。对已挂载可写磁盘的更改会保留。":
            Alpine(jobName)?"正在运行的 Alpine · 以 root 执行。文件收发目录 /root/Violet，自动挂载目录 /mnt/violet。":
            "在运行中的客户机内执行。每次使用独立 Shell，超时 60 秒。";
        if(batch&&jobFileOwner==jobName&&jobFile!=null)note+="   ·   输入文件 "+jobFile;
        var hint=T(note,14,Muted);hint.TextWrapping=TextWrapping.Wrap;
        var input=Editor(jobInput,false);input.MaxLength=8192;input.IsReadOnly=jobBusy;
        input.TextChanged+=(s,e)=>jobInput=input.Text;
        var output=Editor(jobOutput,true);
        var run=Btn(jobBusy?"运行中…":"执行命令",()=>ExecuteJob(jobName,jobInput,batch),"\uE768",true);
        run.IsEnabled=jobName!=null&&!jobBusy;
        var example=Btn("填入示例",()=>input.Text=batch?"cat /etc/alpine-release\nuname -m\nls /dev/vd*":Persistent(jobName)?"getprop ro.build.version.release\nwm size\ndf -h /data":"uname -a\nid");
        example.IsEnabled=run.IsEnabled;
        var status=T(jobStatus,14,Muted);status.ToolTip=jobStatus;
        var actions=Pair(status,Row(example.Space(0,0,8,0),run)).Space(0,10,0,10);
        var g=new Grid();
        g.RowDefinitions.Add(new RowDefinition{Height=new GridLength(4,GridUnitType.Star)});
        g.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        g.RowDefinitions.Add(new RowDefinition{Height=new GridLength(6,GridUnitType.Star)});
        var commandBox=Box(input,White,11,6);commandBox.BorderThickness=new Thickness(1);commandBox.BorderBrush=B("#E2DEF2");
        var resultBox=Box(output,"#201D33",11,6);
        Grid.SetRow(actions,1);Grid.SetRow(resultBox,2);
        g.Children.Add(commandBox);g.Children.Add(actions);g.Children.Add(resultBox);
        return StackTop(Col(head,hint.Space(0,0,0,14)),g);
    }
    async void ExecuteJob(string name,string command,bool batch){
        if(jobBusy||name==null||String.IsNullOrWhiteSpace(command)){message.Text="请选择目标并输入命令。";return;}
        if(!Confirm("在 "+name+" 内执行以上命令？\n"+(batch?"将以 root 权限执行，已挂载的可写磁盘会保留改动。":"操作会影响客户机内的数据。")))return;
        jobBusy=true;jobOutput="";jobStatus=name+"   ·   正在执行";Go(5);
        var watch=System.Diagnostics.Stopwatch.StartNew();
        try{
            command=command.Replace("\r\n","\n");
            var args=new Map{{"name",name},{"command",command}};
            if(batch&&jobFileOwner==name&&jobFile!=null)args.Add("file",jobFile);
            var result=await Task.Run(()=>Bridge.Call(batch?"guest_run":"guest_exec",args,name));
            jobOutput=batch?result.S("output"):result.S("stdout")+result.S("stderr");
            if(result.Obj("artifact")!=null)jobOutput+="\n已接收   "+result.Obj("artifact").S("path");
            jobStatus=name+"   ·   退出码 "+result.S("code")+"   ·   "+watch.Elapsed.TotalSeconds.ToString("0.0")+" 秒";
            if(result.S("truncated")=="True")jobStatus+="   ·   输出已截断";
        }catch(Exception e){jobStatus=name+"   ·   未完成";jobOutput=e.Message;}
        finally{jobBusy=false;if(page==5)Go(5);Refresh(true);}
    }
}
