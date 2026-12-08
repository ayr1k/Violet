using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

partial class Shell {
    // Jobs belong to the manager, not to a particular page or tab.
    sealed class MediaJob {
        public string Source,Seven,Status="等待下载";
        public bool Active=true;
        public TextBlock Caption;
        public Button CancelButton;
        public bool Committing;
        public readonly CancellationTokenSource Cancel=new CancellationTokenSource();
        public Task Work;
    }
    readonly Dictionary<string,MediaJob> mediaJobs=new Dictionary<string,MediaJob>();
    readonly SemaphoreSlim downloadSlots=new SemaphoreSlim(2);
    ScrollViewer mediaScroll;
    int ActiveDownloads{get{return mediaJobs.Values.Count(j=>j.Active);}}
    void ReloadMedia(){
        if(page!=9||exitApproved||exiting||state==null||!IsLoaded)return;
        double offset=mediaScroll==null?0:mediaScroll.VerticalOffset;
        RenderPage(9);mediaScroll.ScrollToVerticalOffset(offset);
    }
    void ShowMediaStatus(MediaJob job,string text){
        job.Status=text;
        if((page==9||page==11)&&job.Caption!=null){job.Caption.Text=text;job.Caption.ToolTip=text;}
    }
    void CancelMedia(MediaJob job){
        if(job.Committing||!job.Active||job.Cancel.IsCancellationRequested)return;
        ShowMediaStatus(job,"正在取消…");
        job.Cancel.Cancel();
    }
    void QueueMedia(Media item,string source,string seven,string rootPath){
        if(VioDependency(item.Id)&&mediaJobs.ContainsKey(VioJobId)){message.Text="VioDroid 正在准备这些组件。";return;}
        MediaJob existing;
        if(exiting||exitApproved||(mediaJobs.TryGetValue(item.Id,out existing)&&existing.Active))return;
        var job=new MediaJob{Source=source,Seven=seven};
        mediaJobs[item.Id]=job;
        job.Work=DownloadMedia(item,job,rootPath);
        ReloadMedia();
    }
    async Task DownloadMedia(Media item,MediaJob job,string rootPath){
        var token=job.Cancel.Token;
        bool slot=false,success=false;
        string note="";
        try{
            await downloadSlots.WaitAsync(token);slot=true;
            ShowMediaStatus(job,job.Source==item.Url?"正在连接下载源…":"正在导入…");
            var progress=new Progress<string>(s=>{
                if(job.Active&&!token.IsCancellationRequested)ShowMediaStatus(job,s);
            });
            bool cached=await Task.Run(()=>item.Acquire(rootPath,job.Source,job.Seven,token,
                ((IProgress<string>)progress).Report,false),token);
            success=true;
            note=item.Title+(cached?" 已从下载目录导入":" 已就绪");
        }catch(Exception ex){
            if(token.IsCancellationRequested)note=item.Title+" 已取消";
            else{
                job.Status="失败 · "+ex.Message;
                note=item.Title+" 下载或导入失败，可在下载任务中重试";
            }
        }finally{
            if(slot)downloadSlots.Release();
            job.Active=false;
            if(success||token.IsCancellationRequested)mediaJobs.Remove(item.Id);
            job.Cancel.Dispose();job.Caption=null;
        }
        if(exitApproved)return;
        if(success){
            // Refresh just the media fields. Never replace a live VM inventory
            // with a stale snapshot, reconnect a viewer or force navigation.
            try{
                var result=await Task.Run(()=>Bridge.Call("inventory"));
                if(state!=null){
                    state["images"]=result["images"];
                    state.Obj("host")["qemu"]=result.Obj("host")["qemu"];
                }
            }catch(Exception){note+="，按 F5 刷新目录";}
        }
        if(exitApproved)return;
        ReloadMedia();
        if(page==9)message.Text=note;
        if(inTray&&tray!=null&&!check){
            try{tray.ShowBalloonTip(3500,"Violet",note,System.Windows.Forms.ToolTipIcon.Info);}
            catch(System.ComponentModel.Win32Exception){/* Explorer is restarting. */}
        }
    }
    async Task<bool> StopDownloads(){
        var jobs=mediaJobs.Values.Where(j=>j.Active).ToArray();
        if(jobs.Length==0)return true;
        if(jobs.Any(j=>j.Committing)){message.Text="正在生成 VioDroid 系统盘，请完成后再退出。";return false;}
        if(!Confirm("有 "+jobs.Length+" 个下载或导入任务尚未完成。退出将取消任务并清理临时文件。继续退出？"))return false;
        foreach(var job in jobs)CancelMedia(job);
        await Task.WhenAll(jobs.Select(j=>j.Work));return true;
    }
}
