using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
partial class Shell {
    bool Persistent(string id){var i=Vms.Obj(id);return i.S("kind")=="android"&&i.Obj("disks").Count>0;}
    bool HasPrivateDisk(string id){return Vms.Obj(id).S("kind")=="linux"||Persistent(id);}
    void Persist(string name){
        var f=new Form(this,"启用持久化 · "+name);
        var size=f.Field("数据盘容量 · GiB","16");
        f.Hint("为 Android-x86 9.0-r2 建立空白专属数据盘。首次启动时初始化，之后保留应用和文件。已结束的 Live 会话无法找回。");
        if(f.ShowDialog()==true)try{Run("instance_persist",new{name,data_gib=Positive(size)},"下次启动时初始化数据盘。");}catch(Exception e){Error(e);}
    }
    void Duplicate(string name,bool volume){
        var f=new Form(this,(volume?"克隆磁盘":"克隆实例")+" · "+name);
        var field=f.Field("新名称",name+"-copy");
        f.Hint(volume?"副本是一块独立的、尚未挂载的数据盘。请先关闭所有关联实例。":"复制专属磁盘与硬件配置，不复制外挂磁盘。副本保留系统内的账号和设备标识，Android 副本默认离线。");
        if(f.ShowDialog()!=true)return;
        string target=field.Text.Trim().ToLowerInvariant();
        if(volume){disk=target;Run("volume_clone",new{volume=name,target},"已创建独立副本",2);}
        else Run("instance_clone",new{name,target},"已克隆实例",0);
    }
    void SaveCheckpoint(string source=null){
        var names=Vms.Keys.Where(n=>HasPrivateDisk(n)&&!Running(n)).ToArray();
        if(names.Length==0){MessageBox.Show(this,"请选择已关机的 Linux 或持久化 Android 实例。","Violet");return;}
        var f=new Form(this,"创建快照");
        var picked=f.Pick("来源实例",names);
        if(source!=null)picked.SelectedItem=source;
        var label=f.Field("快照名称","snap-"+DateTime.Now.ToString("yyMMdd-HHmmss"));
        f.Hint("保存当前专属磁盘、CPU 和内存配置。外接数据盘、共享盘和 ISO 文件不包含在快照内。请保留原镜像。");
        if(f.ShowDialog()==true)Run("checkpoint_create",new{name=picked.Text,target=label.Text.Trim()},"已保存快照",4);
    }
    void Restore(string checkpoint){
        var f=new Form(this,"从快照恢复 · "+checkpoint);
        var name=f.Field("新实例名称",state.Obj("checkpoints").Obj(checkpoint).S("source")+"-restore");
        f.Hint("恢复到独立的新实例。原实例和快照将保留，外挂磁盘需另行挂载。");
        if(f.ShowDialog()==true)Run("checkpoint_restore",new{checkpoint,target=name.Text.Trim()},"已恢复为新实例",0);
    }
    FrameworkElement Checkpoints(){
        var all=state.Obj("checkpoints");
        Action create=()=>SaveCheckpoint();
        var head=Heading("快照",Row(Btn("便携备份",()=>Go(7),"\uEDA2").Space(0,0,10,0),Btn("创建快照",create,"\uE710",true)));
        if(all.Count==0)return StackTop(head,Empty("还没有快照","关机后保存专属磁盘，随时恢复为独立实例。",create,"创建快照"));
        var list=Col(T("快照仅包含专属磁盘和实例配置，恢复时会创建新实例。",14,Muted).Space(0,0,0,17));
        foreach(var k in all.Keys.OrderByDescending(k=>Convert.ToInt64(all.Obj(k)["created_at"]))){
            string n=k;var c=all.Obj(n);
            string when=DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(c["created_at"])).LocalDateTime.ToString("yyyy-MM-dd  HH:mm");
            var summary=T((c.S("kind")=="android"?"Android":"Linux")+"   ·   "+Usage(c)+"   ·   "+c.S("cpu")+" 核   ·   "+c.S("memory_mib")+" MiB",14,Muted);
            var title=T(n,19,Ink,true);title.ToolTip=n;
            var desc=T("来自 "+c.S("source")+"    "+when,13,Muted);desc.ToolTip=desc.Text;
            var info=Col(title,summary.Space(0,6,0,5),desc);
            var actions=Row(Btn("恢复为新实例",()=>Restore(n)),Tool("删除快照","\uE74D",()=>{
                if(Confirm("永久删除快照 "+n+"？已经恢复的实例会保留。"))
                    Run("checkpoint_remove",new{checkpoint=n,confirm=n},"快照已删除");
            }).Space(8,0,0,0));
            list.Children.Add(Box(Pair(Pair(I("\uE81C",27,Purple),info,48),actions),White,14,19).Space(0,0,0,11));
        }
        return StackTop(head,Scroll(list));
    }
}
