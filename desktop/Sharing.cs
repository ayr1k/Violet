using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

partial class Shell {
    void Sharing(string name){
        if(!Available()||!Running(name)||Paused(name))return;
        string disk=DiskId(name);
        try{
            var share=new SharedFiles(RootPath,name,disk,Alpine(name),LinuxFiles(name));
            var f=new Form(this,"文件互通 · "+name,"查看待传文件"){Width=490};
            f.Add(T("共享文件夹",16,Ink,true).Space(0,14,0,0));
            f.Hint(LinuxFiles(name)?"~/Violet/Shared":share.Remote);
            f.Add(Btn("打开 Windows 共享目录",()=>Folder(Path.Combine("shared",disk)),"\uE8B7").Space(0,12,0,0));
            f.Hint("把文件放到任一端，点击「查看待传文件」预览并补齐另一端。保留目录结构，跳过同名文件，删除不会同步。");
            f.Hint("接收常见文档、图片和音视频。其他类型请用「取回文件」。也可直接拖入文件夹，单向发送到实例。");
            if(Persistent(name)){
                f.Add(T("文本剪贴板",16,Ink,true).Space(0,20,0,0));
                f.Add(Row(Btn("Windows → Android",()=>{f.DialogResult=false;ClipboardSend(name,disk);}),
                    Btn("Android → Windows",()=>{f.DialogResult=false;ClipboardRead(name,disk);}).Space(8,0,0,0)).Space(0,12,0,0));
                f.Hint("每次只传当前纯文本，确认后覆盖目标剪贴板。不会在后台读取。");
            }
            if(f.ShowDialog()==true)PreviewShare(name,null,disk);
        }catch(Exception ex){Error(ex);}
    }
    void PreviewClipboard(string name,string disk,string value,bool send){
        if(String.IsNullOrEmpty(value)){message.Text="来源剪贴板没有可用的纯文本。";return;}
        if(Encoding.UTF8.GetByteCount(value)>3072||value.Contains("\0")){message.Text="请复制不超过 3072 个 UTF-8 字节且不含空字符的文本。";return;}
        var f=new Form(this,send?"复制到 Android":"复制到 Windows","确认复制");
        var preview=f.Field(name+"    ·    将替换目标剪贴板的内容",value);
        preview.IsReadOnly=true;preview.TextWrapping=TextWrapping.Wrap;preview.Height=126;
        preview.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        f.Hint("请确认内容中没有密码、验证码或其他敏感信息。");
        if(f.ShowDialog()!=true)return;
        if(send)AndroidAction(name,"正在复制…",()=>Bridge.Call("android_clipboard_set",new{name,if_disk_id=disk,text=value},name),
            r=>message.Text="已复制到 "+name+"，可在 Android 内粘贴。");
        else{
            try{Clipboard.SetText(value,TextDataFormat.UnicodeText);message.Text="已复制到 Windows。";}
            catch(Exception ex){Error(ex);}
        }
    }
    void ClipboardSend(string name,string disk){
        try{PreviewClipboard(name,disk,Clipboard.GetText(TextDataFormat.UnicodeText),true);}
        catch(Exception ex){Error(ex);}
    }
    void ClipboardRead(string name,string disk){
        AndroidAction(name,"正在读取 Android 剪贴板…",()=>Bridge.Call("android_clipboard_get",new{name,if_disk_id=disk},name),
            r=>PreviewClipboard(name,disk,r.S("text"),false));
    }
    async void PreviewShare(string name,string[] dropped,string disk){
        if(!Available())return;
        if(!Running(name)||Paused(name)){message.Text="请先启动或恢复实例，再发送文件夹。";return;}
        bool sync=dropped==null;
        SharedFiles plan;
        busy=exchangeActive=true;pane.IsEnabled=false;message.Text="正在比对文件名…";
        try{
            plan=new SharedFiles(RootPath,name,disk,Alpine(name),LinuxFiles(name));
            await Task.Run(()=>plan.Prepare(dropped));
        }catch(Exception ex){message.Text="未开始传输。";Error(ex);return;}
        finally{busy=exchangeActive=false;pane.IsEnabled=true;}
        message.Text="";
        int send=plan.Upload.Count,receive=plan.Download.Count;
        if(send+receive==0){message.Text="没有待传文件。已跳过 "+plan.Skipped+" 项。";return;}
        var f=new Form(this,sync?"补齐共享文件":"发送到共享文件夹","开始传输"){Width=535};
        f.Hint(name+"    ·    发送 "+send+"    ·    接收 "+receive+"    ·    跳过 "+plan.Skipped);
        var list=Col();
        var names=plan.Upload.Keys.Concat(plan.Download).ToArray();
        foreach(string path in names){
            bool upload=plan.Upload.ContainsKey(path);
            var label=T((upload?"发送    ":"接收    ")+path,14,upload?Purple:Ink);label.ToolTip=path;
            list.Children.Add(label.Space(0,4,0,4));
        }
        var sc=Scroll(list);sc.MaxHeight=235;
        f.Add(Box(sc,White,10,12).Space(0,12,0,0));
        f.Hint("目标已有的文件、链接、隐藏项及不支持的文件会跳过。文件夹中的应用包只复制，不安装。");
        if(f.ShowDialog()==true)TransferFiles(name,names,false,false,disk,plan);
    }
}
