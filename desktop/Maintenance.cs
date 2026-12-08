using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Shell {
    static string IndexHealth(string root){
        string index=Path.Combine(root,"state.json"),backup=Path.Combine(root,"state.recovery");
        if(!File.Exists(index))return File.Exists(backup)?"索引缺失，有待校验的副本":"尚未创建实例索引";
        if(!File.Exists(backup))return "缺少恢复副本，请检查目录写入权限并刷新";
        using(var sha=SHA256.Create())
        using(var a=File.OpenRead(index))
        using(var b=File.OpenRead(backup)){
            byte[] expected=new byte[32];
            if(b.Read(expected,0,32)!=32||!sha.ComputeHash(b).SequenceEqual(expected))return "恢复副本损坏，请先备份数据";
            return sha.ComputeHash(a).SequenceEqual(expected)?"索引及恢复副本一致":"索引与副本不一致，请先备份数据";
        }
    }
    static string Report(Map inventory){
        var host=inventory.Obj("host");
        var instances=inventory.Obj("instances");
        var report=new StringBuilder("Violet "+inventory.S("version")+" · 本地诊断\n");
        report.AppendLine("Windows "+Environment.OSVersion.Version+"    ·    "+(Environment.Is64BitProcess?"x64":"x86"));
        report.AppendLine("WHP    "+(host.S("whp")=="True"?"可用":"未就绪"));
        foreach(var tool in new[]{"qemu","adb","emulator"})
            report.AppendLine(tool.ToUpperInvariant()+"    "+(host.S(tool)==""?"未配置":"已检测到"));
        report.AppendLine("实例 "+instances.Count+"    ·    运行 "+instances.Values.Cast<Map>().Count(i=>i.Obj("run")!=null)+"    ·    磁盘 "+inventory.Obj("volumes").Count);
        report.AppendLine("系统镜像缺失 "+instances.Values.Cast<Map>().Count(i=>i.S("iso")!=""&&!inventory.Items("images").Contains(i.S("iso"))));
        report.AppendLine("恢复检查    "+IndexHealth(inventory.S("root")));
        return report.ToString();
    }
    async void Diagnostics(){
        if(!Available())return;
        busy=true;
        try{
            var summary=await Task.Run(()=>Report(Bridge.Call("inventory")));
            if(inTray)return;
            var f=new Form(this,"故障诊断","完成"){Width=500};
            var note=T(summary,14,Ink);note.TextWrapping=TextWrapping.Wrap;
            f.Add(Box(note,White,12,16));
            f.Hint("报告仅包含组件状态和数量，不含实例名、本地路径、应用清单或按键内容。ADB 和 Emulator 仅供外部模拟器使用。");
            var status=T("",13,Muted);
            var copy=Btn("复制报告",()=>{
                try{Clipboard.SetText(summary);status.Text="已复制";}
                catch(System.Runtime.InteropServices.COMException){status.Text="剪贴板正忙，请重试。";}
            });
            f.Add(Row(copy,status.Space(12,0,0,0)).Space(0,14,0,0));
            f.ShowDialog();
        }catch(Exception e){Error(e);}
        finally{busy=false;}
    }
    void RecoveryPage(Exception failure){
        Disconnect();
        nav.Children.Clear();settingsNav.Children.Clear();
        var detail=T(failure.Message,13,Muted);detail.TextWrapping=TextWrapping.Wrap;
        var note=T("请先检查磁盘和文件权限。仅当索引缺失或无法解析时，才可从本地副本恢复。恢复会校验磁盘并保留损坏的原文件，不会重建或清空虚拟磁盘。",14,Ink);
        note.TextWrapping=TextWrapping.Wrap;
        var actions=Row(Btn("重新检查",()=>Refresh(),"\uE72C"),Btn("恢复实例索引…",RecoverIndex,"",true).Space(10,0,0,0));
        var leave=Btn("仅退出管理器",LeaveRecovery);
        pane.Child=Scroll(Col(T("无法读取工作区",26,Ink,true),Box(Col(note,detail.Space(0,14,0,0)),White,12,18).Space(0,16,0,20),
            actions,leave.Space(0,24,0,0)));
    }
    void LeaveRecovery(){
        if(busy||state!=null)return;
        if(Confirm("当前无法核对运行进程。仅退出管理器，可能仍有实例在后台运行。继续吗？")){
            exitApproved=true;Dispatcher.BeginInvoke(new Action(Close));
        }
    }
    async void RecoverIndex(){
        if(busy||state!=null||!Confirm("恢复上次保存的实例索引？原损坏文件将保留在 backups 目录。请先确认没有其他版本的管理器在写入此目录。"))return;
        await RestoreConfirmedIndex();
    }
    async Task RestoreConfirmedIndex(){
        busy=true;
        try{
            await Task.Run(()=>Bridge.Call("state_recover",new{confirm="restore"}));
            state=await Task.Run(()=>Bridge.Call("inventory"));
            Go(0);message.Text="实例索引已恢复，请核对实例与磁盘。";
        }catch(Exception e){RecoveryPage(e);Error(e);}
        finally{busy=false;}
    }
}