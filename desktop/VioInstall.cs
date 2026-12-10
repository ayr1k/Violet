using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

static class VioInstall {
    internal const string Url="https://github.com/ayr1k/VioDroid/releases/download/v1.1.8/VioDroid-1.1.8-windows-x64.zip";
    const string ZipHash="C40068B0031685478AC9C8039E7771F5821AAF4D194BE6AF64F806A3CA2D1571";
    const int Size=3396053;
    internal const string Pin="F69DF422E2786B703635F1861A54D883897EB948D8166AD410BF723F9A451729";
    static void Verify(string exe){
        if(VioLocal.Digest(exe)!=Pin)throw new InvalidDataException("VioDroid 程序或引擎已改变。请备份原目录并重新安装。");
    }
    internal static string Install(string parent,string source,CancellationToken token,Action<string> report){
        token.ThrowIfCancellationRequested();
        string dest=Path.Combine(parent,"1.1.8-R5"),exe=Path.Combine(dest,"VioDroid.exe");
        if(Directory.Exists(dest)){Verify(exe);return exe;}
        string stage=Path.Combine(parent,"stage-"+Guid.NewGuid().ToString("N"));
        using(var data=new MemoryStream(Size)){
            Media.Transfer(source,data,Size,token,n=>report("下载 VioDroid 1.1.8  ·  "+n*100/Size+"%"));
            data.Position=0;
            using(var sha=SHA256.Create())
                if(data.Length!=Size||BitConverter.ToString(sha.ComputeHash(data)).Replace("-","")!=ZipHash)
                    throw new InvalidDataException("VioDroid 下载校验失败，请重试。");
            token.ThrowIfCancellationRequested();
            data.Position=0;
            Directory.CreateDirectory(stage);
            try{
                using(var zip=new ZipArchive(data,ZipArchiveMode.Read)){
                    foreach(var entry in zip.Entries){
                        token.ThrowIfCancellationRequested();
                        if(entry.FullName!=entry.Name||!new[]{"VioDroid.exe","violet.exe","README.md","VALIDATION.md","THIRD-PARTY.txt","CONTRACT.md","ROADMAP.md","DEPENDENCIES.md","SHA256SUMS.txt"}.Contains(entry.Name)||entry.Length>64*1024*1024)
                            throw new InvalidDataException("VioDroid 安装包结构异常。");
                        using(var input=entry.Open())using(var output=File.Open(Path.Combine(stage,entry.Name),FileMode.CreateNew,FileAccess.Write))
                            input.CopyTo(output);
                    }
                }
                Verify(Path.Combine(stage,"VioDroid.exe"));
                token.ThrowIfCancellationRequested();
                Directory.Move(stage,dest);
            }finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
        }
        return exe;
    }
    static int Run(string exe,string args){
        Verify(exe);
        var info=new ProcessStartInfo(exe,args){WorkingDirectory=Path.GetDirectoryName(exe),UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true};
        using(var p=Process.Start(info)){
            string error=p.StandardError.ReadToEnd().Trim();
            p.WaitForExit();
            if(p.ExitCode==1&&error!="")throw new IOException(error);
            return p.ExitCode;
        }
    }
    internal static int Prepare(string exe,string root,CancellationToken token,Action<string> report,Action committing,
        Func<string,string,int> run=null,Action<Media,Action<string>> acquire=null){
        if(run==null)run=Run;
        token.ThrowIfCancellationRequested();
        report("检查已有环境…");
        int status=run(exe,"--setup-status");
        if(status!=2)return status;
        var iso=Media.Catalog.Single(m=>m.Id=="Android13");
        var engine=Media.Catalog.Single(m=>m.Id=="QEMU");
        foreach(var item in new[]{engine,iso}){
            token.ThrowIfCancellationRequested();
            Action<string> meter=s=>report((item.Engine?"QEMU":"Android 13")+"  ·  "+s);
            meter("检查本地文件…");
            if(acquire!=null)acquire(item,meter);
            else item.Acquire(root,item.Url,Media.Extractor(),token,meter,false);
        }
        token.ThrowIfCancellationRequested();
        // The manager checks again under its own lock in case another process configured a disk.
        committing();
        token.ThrowIfCancellationRequested();
        return run(exe,"--prepare-local \""+Path.GetFullPath(Path.Combine(root,"images",iso.FileName))+"\" \""+
            Path.Combine(Media.Runtime,"qemu-system-x86_64.exe")+"\"");
    }
}

partial class Shell {
    const string VioJobId="VioDroid";
    string vioNote;
    static bool VioDependency(string id){return id=="Android13"||id=="QEMU";}
    FrameworkElement VioProgress(MediaJob job){
        var caption=T(job.Status,14,Purple,true);caption.TextWrapping=TextWrapping.Wrap;job.Caption=caption;
        var cancel=Btn("取消下载",()=>CancelMedia(job));job.CancelButton=cancel;
        cancel.IsEnabled=!job.Committing&&!job.Cancel.IsCancellationRequested;
        return Box(Col(Row(VioLogo(36),T("正在配置 VioDroid",19,Ink,true).Space(12,0,0,0)),
            caption.Space(0,18,0,10),T("切换页面或收起到托盘后，任务会继续。",13,Muted),cancel.Space(0,18,0,0)),White,16,22);
    }
    void StartVioInstall(){
        if(exiting||exitApproved||vioPending)return;
        if(mediaJobs.Any(kv=>VioDependency(kv.Key)&&kv.Value.Active)){
            message.Text="请先等待发行版发现中心的 QEMU 或 Android 13 任务完成。";return;
        }
        if(!string.IsNullOrEmpty(prefs.VioPath)&&!Confirm("下载并关联 VioDroid 1.1.8？原程序和数据将保留。"))return;
        var job=new MediaJob();
        vioPending=true;vioNote=null;mediaJobs.Add(VioJobId,job);
        job.Work=InstallVioAsync(job,RootPath);
        RenderPage(11);
    }
    async Task InstallVioAsync(MediaJob job,string root){
        var token=job.Cancel.Token;
        var parent=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","VioDroid");
        IProgress<string> progress=new Progress<string>(s=>{
            if(job.Active&&!token.IsCancellationRequested&&!job.Committing)ShowMediaStatus(job,s);
        });
        bool slot=false;
        try{
            await downloadSlots.WaitAsync(token);slot=true;
            string exe=await Task.Run(()=>VioInstall.Install(parent,VioInstall.Url,token,progress.Report),token);
            int code=await Task.Run(()=>VioInstall.Prepare(exe,root,token,progress.Report,()=>Dispatcher.Invoke(new Action(()=>{
                job.Committing=true;
                if(job.CancelButton!=null)job.CancelButton.IsEnabled=false;
                ShowMediaStatus(job,"生成 VioDroid OS 1.0 R5 和数据盘，请稍候…");
            }))),token);
            if(code==4)throw new IOException("请从蓝色托盘图标停止环境并退出管理器，然后重试。");
            if(code!=0&&code!=3)throw new IOException("配置未完成，请检查磁盘空间，或选择本地程序。");
            prefs.VioPath=exe;prefs.VioDigest=VioInstall.Pin;SavePreferences();
            vioNote=code==0?"VioDroid 已就绪，点击「启动并同步」即可使用。":"已关联并保留原数据。请打开管理器，在环境设置中检查路径或升级到 R5。";
        }catch(Exception e){
            vioNote=token.IsCancellationRequested?"已取消配置，已完成的下载可在下次复用。":"配置未完成  ·  "+e.Message;
        }finally{
            if(slot)downloadSlots.Release();
            job.Active=false;job.Cancel.Dispose();job.Caption=null;job.CancelButton=null;
            mediaJobs.Remove(VioJobId);vioPending=false;
        }
        if(exitApproved||exiting)return;
        if(page==11)RenderPage(11);
        ReloadMedia();
        message.Text=vioNote.Split('\n')[0];
        try{
            var result=await Task.Run(()=>Bridge.Call("inventory"));
            if(state!=null&&!exiting){
                state["images"]=result["images"];
                state.Obj("host")["qemu"]=result.Obj("host")["qemu"];
                ReloadMedia();
            }
        }catch(Exception){/* F5 refreshes media independently of the manager binding. */}
    }
}
