using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Shell {
    static int DeviceIndex(string value){return value=="disk"?1:value=="cdrom"?2:0;}
    static string DeviceCode(int index){return index==1?"disk":index==2?"cdrom":"auto";}
    bool GenericLinux(string n){return Vms.Obj(n).S("kind")=="linux"&&!Alpine(n);}
    string BootStage(string n){return Vms.Obj(n).Obj("boot").S("stage");}
    static string BootLabel(string s){
        switch(s){
            case "pending":return "等待确认安装结果";
            case "installing":return "安装中";
            case "installed":return "已安装";
            case "live":return "Live 模式";
            default:return "等待安装";
        }
    }
    readonly Dictionary<string,Process> bootWatchers=new Dictionary<string,Process>();
    readonly Dictionary<string,string> fedoraRestartWatchers=new Dictionary<string,string>();
    readonly HashSet<string> shownReviews=new HashSet<string>();
    bool bootQueued,reviewOpen;
    static void StopWatcher(Process p){
        try{if(!p.HasExited)p.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
    }
    void StopBootWatchers(){
        foreach(var p in bootWatchers.Values.ToArray())StopWatcher(p);
        bootWatchers.Clear();
        fedoraRestartWatchers.Clear();
    }
    void QueueBootCheck(){
        if(check||bootQueued||!IsLoaded||exitApproved||exiting)return;
        bootQueued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            bootQueued=false;
            if(check||!IsLoaded||state==null||exiting||exitApproved)return;
            var watching=new HashSet<string>();
            var pending=new Dictionary<string,string>();
            foreach(string n in Vms.Keys.Where(GenericLinux)){
                var vm=Vms.Obj(n);
                string id=DiskId(n)+"|"+vm.S("iso");
                if(BootStage(n)=="pending"&&vm.Obj("boot").S("next")=="auto")pending[id]=n;
                var run=vm.Obj("run");
                bool coldRestart=run.S("cold_restart")=="True";
                if(run==null||(BootStage(n)!="installing"&&!coldRestart))continue;
                string birth=run.S("born"),key=id+"|"+birth;
                watching.Add(key);
                if(!bootWatchers.ContainsKey(key))WatchBoot(key,n,birth,coldRestart);
            }
            foreach(string key in bootWatchers.Keys.Where(k=>!watching.Contains(k)&&!fedoraRestartWatchers.ContainsValue(k)).ToArray()){
                StopWatcher(bootWatchers[key]);bootWatchers.Remove(key);
            }
            shownReviews.RemoveWhere(k=>!pending.ContainsKey(k));
            if(reviewOpen||Hosts.Any(w=>w.Occupied||w.dragButton!=null))return;
            var owner=Hosts.FirstOrDefault(w=>w.IsActive&&w.IsVisible&&!w.inTray&&!w.confined&&!w.retiring);
            if(owner==null)return;
            foreach(var entry in pending){
                if(owner.page==1&&owner.active!=entry.Value)continue;
                if(!shownReviews.Add(entry.Key))continue;
                owner.ReviewInstallation(entry.Value,false);break;
            }
        }));
    }
    async void WatchBoot(string key,string n,string birth,bool coldRestart){
        Process p=null;
        string disk=DiskId(n);
        bool refreshOnExit=coldRestart;
        try{
            p=Bridge.Start("watch-boot "+n+" "+birth);
            bootWatchers[key]=p;
            if(coldRestart)fedoraRestartWatchers[disk]=key;
            p.StandardInput.Close();
            var err=p.StandardError.ReadToEndAsync();
            var result=await p.StandardOutput.ReadToEndAsync();
            await err;
            if(result.Trim()=="review"&&!exiting&&!exitApproved&&IsLoaded)Refresh(true);
            if(result.Trim()=="fedora-restart"&&!exiting&&!exitApproved&&IsLoaded){
                refreshOnExit=true;
                for(int i=0;i<24&&!exiting&&!exitApproved;i++){
                    var inventory=await Task.Run(()=>Bridge.Call("inventory"));
                    var vm=inventory.Obj("instances").Obj(n);
                    if(vm==null||inventory.Obj("volumes").Obj(n+"-os").S("id")!=disk)break;
                    if(vm.Obj("run")==null){
                        if(vm.Obj("boot").S("stage")=="installed"){
                            var started=await Task.Run(()=>Bridge.Call("instance_start",new{name=n,display="embedded",if_disk_id=disk}));
                            if(started.S("linux_setup_notice")!="")
                                message.Text="Fedora 桌面集成未完成 · "+started.S("linux_setup_notice");
                        }
                        break;
                    }
                    if(vm.Obj("run").S("born")!=birth)break;
                    await Task.Delay(200);
                }
            }
        }catch(Exception e){
            if(!exitApproved&&!exiting&&page==1&&active==n)message.Text="安装检测暂不可用 · "+e.Message;
        }finally{
            Process current;
            string watcher;
            if(fedoraRestartWatchers.TryGetValue(disk,out watcher)&&watcher==key)
                fedoraRestartWatchers.Remove(disk);
            if(p!=null){
                if(bootWatchers.TryGetValue(key,out current)&&current==p)bootWatchers.Remove(key);
                p.Dispose();
            }
            if(refreshOnExit&&!exiting&&!exitApproved&&IsLoaded)Refresh(true);
        }
    }
    Map OpticalArgs(string n,string operation){
        var vm=Vms.Obj(n);
        var args=new Map{{"name",n},{"operation",operation},{"if_disk_id",DiskId(n)},{"expected_iso",vm.S("iso")}};
        if(Running(n))args["if_birth"]=vm.Obj("run").S("born");
        return args;
    }
    async Task<bool> ApplyOptical(Map args){
        busy=true;
        try{
            var result=await Task.Run(()=>Bridge.Call("instance_optical",args));
            state=await Task.Run(()=>Bridge.Call("inventory"));
            Home.SyncTabs(this);
            if(retiring)return true;
            if(page!=1)RenderPage(page);else UpdateTabView();
            if(Home!=this&&Home.page==0)Home.RenderPage(0);
            var op=args.S("operation");
            message.Text=op=="finish"||op=="eject"?"已弹出 ISO。若安装程序有提示，请回到客户机按 Enter。":
                op=="mount"?"已挂载 "+result.S("iso"):op=="next"?"已保存下次开机的启动设备。":"已更新启动方式。";
            if(screen!=null&&screen.IsEnabled&&IsActive)screen.Focus();
            return true;
        }catch(Exception ex){
            if(!retiring)Error(ex);
            return false;
        }finally{busy=false;Home.QueueBootCheck();}
    }
    Form ReviewForm(string n,out Func<string> choice){
        string action="finish";
        var f=new Form(this,"系统安装完成了吗？","完成安装并弹出镜像","稍后",false){Width=495};
        f.Add(T(n,20,Ink,true).Space(0,6,0,6));
        f.Add(Box(Col(T("当前光盘",12,Muted),T(Vms.Obj(n).S("iso"),14,Purple,true).Space(0,4,0,0)),Soft,12,14));
        f.Hint("系统盘已有引导记录。若安装向导已经完成，请弹出镜像。下次将从系统盘启动，原始 ISO 会保留在发行版发现中心。");
        f.Hint("安装尚未结束时，选择继续安装。若只想试用系统，可改为每次从光盘启动。");
        f.Add(Row(Btn("继续安装",()=>{action="continue";f.DialogResult=true;}),
            Btn("始终从此镜像启动",()=>{action="live";f.DialogResult=true;}).Space(8,0,0,0)).Space(0,16,0,0));
        choice=()=>action;return f;
    }
    async void ReviewInstallation(string n,bool launch){
        if(Home.reviewOpen||!Available()||!GenericLinux(n)||BootStage(n)!="pending")return;
        Home.reviewOpen=true;
        try{
            var args=OpticalArgs(n,"finish");
            Func<string> choice;
            var f=ReviewForm(n,out choice);
            if(f.ShowDialog()!=true)return;
            args["operation"]=choice();
            if(await ApplyOptical(args)&&launch&&!retiring&&Vms.ContainsKey(n)&&!Running(n)&&BootStage(n)!="pending")Launch(n);
        }finally{Home.reviewOpen=false;Home.QueueBootCheck();}
    }
    Form DriveForm(string n,string current,out Func<Map> collect){
        bool live=Running(n);
        var f=new Form(this,live?"虚拟光驱":"虚拟光驱与启动恢复","应用"){Width=506};
        var vm=Vms.Obj(n);string previous=vm.S("previous_iso");
        f.Add(T(n,20,Ink,true).Space(0,6,0,10));
        f.Add(Box(Col(T(current==""?"光驱为空":"当前光盘",12,Muted),
            T(current==""?"未插入 ISO":current,14,Purple,true).Space(0,5,0,0)),Soft,12,14));
        var ids=new List<string>();var labels=new List<string>();
        if(current!=""||vm.S("iso")!=""){
            ids.Add("finish");labels.Add("弹出镜像 · 从系统盘启动");
        }
        ids.Add("mount");labels.Add(live?"挂载或更换 ISO":"挂载 ISO · 下次从光驱启动");
        ids.Add("next");labels.Add("仅更改下次开机的启动设备");
        var action=f.Pick("操作",labels);
        var choices=Images().OrderByDescending(v=>v.Equals(previous,StringComparison.OrdinalIgnoreCase)).ToArray();
        var media=Choice(choices,Array.FindIndex(choices,v=>v.Equals(current!=""?current:previous,StringComparison.OrdinalIgnoreCase)));
        var picker=SettingField("选择镜像",media).Space(0,14,0,0);f.Add(picker);
        var once=Choice(new[]{"遵循启动策略","系统盘","光驱"},DeviceIndex(vm.Obj("boot").S("next")));
        var device=SettingField("下次开机 · 关机后再启动时生效",once).Space(0,14,0,0);f.Add(device);
        Action redraw=()=>{
            picker.Visibility=ids[action.SelectedIndex]=="mount"?Visibility.Visible:Visibility.Collapsed;
            device.Visibility=ids[action.SelectedIndex]=="next"?Visibility.Visible:Visibility.Collapsed;
        };
        action.SelectionChanged+=(s,e)=>redraw();redraw();
        if(current==""&&previous!="")f.Hint("上次使用的镜像  ·  "+previous);
        f.Hint(live?"客户机提示移除安装介质时，弹出镜像并回到画面按 Enter。被占用的光盘不会强制弹出。":
            "系统盘无法启动时，可重新挂载原安装镜像进入修复环境。若列表中没有需要的文件，请先在发行版发现中心导入。");
        var args=OpticalArgs(n,"status");
        collect=()=>{
            var op=ids[action.SelectedIndex];args["operation"]=op;
            if(op=="mount"){
                if(media.SelectedIndex<0)throw new InvalidOperationException("请选择要挂载的 ISO。若列表中没有该文件，请先到发行版发现中心导入。");
                args["iso"]=choices[media.SelectedIndex];
                if(!live)args["next_boot"]="cdrom";
            }
            if(op=="next")args["next_boot"]=DeviceCode(once.SelectedIndex);
            return args;
        };
        return f;
    }
    async void OpticalDrive(string n){
        if(!Available()||!GenericLinux(n)||Home.exiting)return;
        busy=true;
        try{
            ReleaseCursor();
            var query=OpticalArgs(n,"status");
            var info=await Task.Run(()=>Bridge.Call("instance_optical",query));
            if(retiring)return;
            Func<Map> collect;
            var f=DriveForm(n,info.S("iso"),out collect);
            if(f.ShowDialog()==true)await ApplyOptical(collect());
        }catch(Exception ex){if(!retiring)Error(ex);}
        finally{busy=false;Home.QueueBootCheck();}
    }
}
