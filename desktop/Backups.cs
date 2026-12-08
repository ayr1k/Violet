using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Shell {
    void BackupWizard(){
        var vm=Vms.Keys.Where(n=>HasPrivateDisk(n)&&!Running(n)).ToArray();
        var volumes=Vols.Keys.Where(n=>{
            Map v=Vols.Obj(n);
            return (v.S("kind")=="shared"||v.S("kind")=="data")&&!v.Obj("attachments").Keys.Any(Running);
        }).ToArray();
        if(vm.Length+volumes.Length==0){MessageBox.Show(this,"先关闭要备份的实例或磁盘的所有使用者。","Violet");return;}
        var f=new Form(this,"创建便携备份");
        var source=f.Pick("已关机的实例或未使用的磁盘",vm.Select(n=>"实例    "+n).Concat(volumes.Select(n=>"磁盘    "+n)));
        f.Hint("实例备份包含专属磁盘和资源配置。ISO、外挂磁盘、快照和主机密钥需分开保存。备份未加密，请保护好文件。");
        if(f.ShowDialog()!=true)return;
        int i=source.SelectedIndex;
        if(i<0)return;
        var args=new Map();
        if(i<vm.Length)args.Add("name",vm[i]);else args.Add("volume",volumes[i-vm.Length]);
        BackupAction("backup_create",args,"正在写入备份…",r=>{Go(7);message.Text="已保存到 backups    "+r.S("file");});
    }
    async void BackupAction(string op,object args,string note,Action<Map> done){
        if(busy)return;
        busy=true;pane.IsEnabled=false;message.Text=note;
        Map result=null;
        try{
            result=await Task.Run(()=>Bridge.Call(op,args));
            if(op=="backup_restore")state=await Task.Run(()=>Bridge.Call("inventory"));
        }catch(Exception e){message.Text="操作未完成";Error(e);return;}
        finally{busy=false;pane.IsEnabled=true;}
        message.Text="";done(result);
    }
    void VerifyBackup(string file,bool restore){
        BackupAction("backup_verify",new{file},"正在校验备份…",r=>{
            var profile=r.Obj("profile");
            bool instance=profile.S("kind")=="android"||profile.S("kind")=="linux";
            string summary=profile.S("source")+"    ·    "+profile.S("kind")+"    ·    "+profile.S("size_gib")+" GiB";
            string media=profile.S("iso");
            if(!restore){MessageBox.Show(this,summary+"\n"+media+"\n\nSHA-256\n"+r.S("sha256"),"校验通过");return;}
            var f=new Form(this,instance?"恢复为新实例":"恢复为新磁盘");
            f.Hint(summary);
            string source=profile.S("source");
            var id=f.Field("新名称",source.Substring(0,Math.Min(31,source.Length))+"-restore");
            if(media!="")f.Hint("所需镜像    "+media);
            f.Hint("校验通过。仅恢复可信来源的文件。已有数据不会被覆盖。恢复的 Android 默认离线，外接磁盘需重新挂载。");
            if(f.ShowDialog()!=true)return;
            string target=id.Text.Trim();
            BackupAction("backup_restore",new{file,target},"正在恢复并复核磁盘…",result=>{
                if(!instance)disk=result.S("target");
                Go(instance?0:2);
                message.Text=result.S("missing_iso")==""?"已恢复    "+result.S("target"):"恢复成功。请将以下镜像放入 images    "+result.S("missing_iso");
            });
        });
    }
    FrameworkElement Backups(){
        var actions=Row(Btn("快照",()=>Go(4)),Btn("打开目录",()=>Folder("backups"),"\uE8B7").Space(8,0,8,0),Btn("创建备份",BackupWizard,"\uE710",true));
        var head=Heading("便携备份",actions);
        var body=Col(T("把 .violet 文件放入 backups 目录，按 F5 刷新。备份未加密，请妥善保管。",14,Muted).Space(0,0,0,16));
        try{
            var files=new DirectoryInfo(Path.Combine(RootPath,"backups")).GetFiles("*.violet").OrderByDescending(f=>f.LastWriteTimeUtc);
            foreach(var entry in files){
                string name=entry.Name;
                var title=T(name,16,Ink,true);title.ToolTip=name;
                var detail=T(entry.LastWriteTime.ToString("yyyy-MM-dd  HH:mm")+"    ·    "+(entry.Length/1048576.0).ToString("N1")+" MiB",13,Muted);
                var buttons=Row(Btn("校验",()=>VerifyBackup(name,false)),Btn("恢复副本",()=>VerifyBackup(name,true)).Space(8,0,0,0));
                body.Children.Add(Box(Pair(Pair(I("\uEDA2",25,Purple),Col(title,detail.Space(0,6,0,0)),44),buttons),White,14,18).Space(0,0,0,10));
            }
        }catch(Exception e){body.Children.Add(T(e.Message,13,Muted));}
        if(body.Children.Count==1)body.Children.Add(Box(Col(T("还没有备份",18,Ink,true),T("备份可迁移到其他工作区。原始镜像和外接磁盘需单独复制。",14,Muted).Space(0,10,0,0)),White,14,22));
        return StackTop(head,Scroll(body));
    }
}
