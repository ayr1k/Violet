using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Shell {
    readonly HashSet<string> selected=new HashSet<string>();
    int layoutMode;
    string[] Selection(){return selected.Where(Vms.ContainsKey).OrderBy(n=>n).ToArray();}
    FrameworkElement MultiPage(){
        selected.IntersectWith(Vms.Keys);
        var total=T("",14,Ink,true);
        var host=T("正在读取主机资源…",13,Muted);
        var rows=Col();
        var boxes=new List<CheckBox>();
        Action update=()=>{
            var names=Selection();
            total.Text=String.Format("已选 {0} 台    ·    {1} vCPU    ·    {2:0.##} GiB 内存    ·    运行中 {3} 台",
                names.Length,names.Sum(n=>Num(Vms.Obj(n),"cpu")),names.Sum(n=>Num(Vms.Obj(n),"memory_mib"))/1024,names.Count(Running));
        };
        foreach(var n in Vms.Keys.OrderBy(k=>k)){
            var i=Vms.Obj(n);
            var pick=new CheckBox{IsChecked=selected.Contains(n),Content=n,FontSize=16,Foreground=B(Ink),VerticalContentAlignment=VerticalAlignment.Center,ToolTip=n};
            pick.Checked+=(s,e)=>{selected.Add(n);update();};
            pick.Unchecked+=(s,e)=>{selected.Remove(n);update();};
            boxes.Add(pick);
            var status=Dot(!Running(n)?"已关机":Paused(n)?"已暂停":i.Obj("run").S("embedded")=="True"?"运行中":"独立运行",Running(n)&&!Paused(n));
            rows.Children.Add(Box(Pair(pick,Row(T(i.S("cpu")+" vCPU   ·   "+i.S("memory_mib")+" MiB",14,Muted).Space(0,0,20,0),status)),White,12,15).Space(0,0,0,8));
        }
        if(boxes.Count==0)rows.Children.Add(T("暂无实例。请返回实例页创建第一台虚拟机。",14,Muted).Space(0,18,0,0));
        var all=Btn("全选 / 取消",()=>{bool value=selected.Count!=boxes.Count;foreach(var cb in boxes)cb.IsChecked=value;});
        var mode=new ComboBox{ItemsSource=new[]{"自动网格","横向并排","纵向排列"},SelectedIndex=layoutMode,Width=118};
        mode.SelectionChanged+=(s,e)=>layoutMode=mode.SelectedIndex;
        var actions=new WrapPanel();
        foreach(var item in new FrameworkElement[]{Btn("批量启动",()=>Batch("start"),"\uE768",true),Btn("批量关机",()=>Batch("stop")),
            Btn("分配资源",()=>Batch("allocate")),mode,Btn("排列窗口",()=>Batch("tile"))})
            actions.Children.Add(item.Space(0,0,8,8));
        var note=T("为已选实例分别打开窗口。可以拖动标签归组，关闭窗口会把标签送回主窗口。",13,Muted);
        note.TextWrapping=TextWrapping.Wrap;
        update();LoadHostSummary(host);
        return StackTop(Col(Heading("多开管理",Btn("返回实例",()=>Go(0))),Pair(Col(total,host.Space(0,5,0,0)),all).Space(0,0,0,16),
            actions,note.Space(0,2,0,16)),Scroll(rows));
    }
    async void LoadHostSummary(TextBlock host){
        try{var r=await Task.Run(()=>Bridge.Call("resource_usage"));
            host.Text="主机    "+r.S("logical_cpus")+" 个逻辑处理器    ·    可用 "+GiB(r,"available_bytes")+" / "+GiB(r,"physical_bytes");
        }catch{host.Text="暂时无法读取主机资源";}
    }
    async void Batch(string action){
        if(busy||exiting)return;
        var names=Selection();
        if(names.Length==0){message.Text="请先勾选实例。";return;}
        bool reload=false;busy=true;root.IsEnabled=false;
        try{
            state=await Task.Run(()=>Bridge.Call("inventory"));
            if(names.Any(n=>!Vms.ContainsKey(n))){Go(10);message.Text="实例列表已变化，请重新选择。";return;}
            string result="";
            if(action=="allocate"){
                if(names.Any(Running)){message.Text="分配资源前，请先关闭勾选的实例。";return;}
                var form=new Form(this,"为 "+names.Length+" 台实例分配资源","应用");
                var cpu=form.Field("每台 vCPU · 1–64",Vms.Obj(names[0]).S("cpu"));
                var ram=form.Field("每台内存 · 512–262144 MiB",Vms.Obj(names[0]).S("memory_mib"));
                var sum=T("",14,Purple,true).Space(0,12,0,0);form.Add(sum);
                Action recalc=()=>{
                    int c,m;sum.Text=int.TryParse(cpu.Text,out c)&&int.TryParse(ram.Text,out m)?
                        String.Format("合计 {0} vCPU    ·    {1:0.##} GiB",(long)c*names.Length,m/1024.0*names.Length):"请输入正整数。";
                };
                cpu.TextChanged+=(s,e)=>recalc();ram.TextChanged+=(s,e)=>recalc();recalc();
                form.Hint("统一应用到 "+String.Join("、",names)+"。托管 Alpine 至少需要 1024 MiB。任一实例不符合条件时全部保持原配置。");
                if(form.ShowDialog()!=true)return;
                var args=new{names,cpu=Positive(cpu),memory_mib=Positive(ram)};
                await Task.Run(()=>Bridge.Call("instances_configure",args));
                result="已更新 "+names.Length+" 台实例的资源配置。";
            }else if(action=="stop"){
                var targets=VmTarget.Read(state).Where(t=>names.Contains(t.Name)).ToArray();
                if(targets.Length==0){Go(10);message.Text="所选实例均已关机。";return;}
                if(!Confirm("请先保存工作。关闭以下实例？\n"+VmTarget.Describe(targets)))return;
                message.Text="等待实例关机…";
                await VmTarget.StopAsync(targets,(op,args)=>Bridge.Call(op,args));
                result="已关闭 "+targets.Length+" 台实例。";
            }else if(action=="start"){
                var start=names.Where(n=>!Running(n)).ToArray();
                if(start.Length==0){Go(10);message.Text="所选实例均已启动。";return;}
                var host=await Task.Run(()=>Bridge.Call("resource_usage"));
                double mib=start.Sum(n=>Num(Vms.Obj(n),"memory_mib"));
                if(host["available_bytes"]!=null&&mib*1048576>Num(host,"available_bytes")&&
                    !Confirm("本次启动需 "+(mib/1024).ToString("0.##")+" GiB，当前可用 "+GiB(host,"available_bytes")+"。仍要继续吗？"))return;
                result=await StartSelected(start);
            }else{
                Go(10);ArrangeTiles(names);return;
            }
            state=await Task.Run(()=>Bridge.Call("inventory"));Go(10);message.Text=result;
        }catch(Exception ex){reload=true;Error(ex);}
        finally{busy=false;root.IsEnabled=true;if(reload)Refresh();}
    }
    async Task<string> StartSelected(string[] names){
        var errors=new List<string>();int count=0;
        foreach(var name in names){
            message.Text="正在启动 "+(++count)+" / "+names.Length+"    "+name;
            var args=new Map{{"name",name},{"display",Vms.Obj(name)["avd"]==null?"embedded":"window"}};
            var disk=Vols.Obj(name+"-os").S("id");
            if(disk!="")args["if_disk_id"]=disk;
            try{await Task.Run(()=>Bridge.Call("instance_start",args));}
            catch(Exception ex){errors.Add(name+" · "+ex.Message);}
        }
        if(errors.Count!=0)Error(new InvalidOperationException(String.Join("\n",errors)));
        return "已启动 "+(count-errors.Count)+" 台，失败 "+errors.Count+" 台。可点击“排列窗口”查看画面。";
    }
    static Rect TileBounds(Rect area,int count,int index,int mode){
        int columns=mode==1?count:mode==2?1:Math.Min(count,(int)Math.Ceiling(Math.Sqrt(count*area.Width/area.Height/1.6)));
        int rows=(count+columns-1)/columns;
        double width=area.Width/columns,height=area.Height/rows;
        return new Rect(area.Left+index%columns*width,area.Top+index/columns*height,width,height);
    }
    void ArrangeTiles(string[] names){
        SyncTabs(null);
        var show=names.Where(n=>Running(n)&&!Paused(n)&&Vms.Obj(n).Obj("run").S("embedded")=="True"&&HostOf(n).recording==null&&(HostOf(n)==this||!HostOf(n).Occupied)).ToArray();
        ArrangeTabs(show);
        message.Text="已排列 "+show.Length+" 个窗口。"+(show.Length==names.Length?"":"已跳过关机、暂停、忙碌或非内嵌实例。");
    }
    void ArrangeTabs(string[] show){
        for(int j=0;j<show.Length;j++){
            var w=HostOf(show[j]);
            if(w==null||w.recording!=null)continue;
            var bounds=TileBounds(SystemParameters.WorkArea,show.Length,j,layoutMode);
            if(w==this||w.tabs.Count>1){
                var next=NewHost(bounds);w.MoveTab(show[j],next,-1,null,false);
                if(next.tabs.Count==0)next.Retire();
            }else{
                w.WindowState=WindowState.Normal;w.Left=bounds.Left;w.Top=bounds.Top;w.Width=bounds.Width;w.Height=bounds.Height;
            }
        }
        SavePins();
    }
}
