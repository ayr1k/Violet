using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

partial class Shell {
    bool exitApproved,exiting,refreshing;
    void OnClosing(object sender,System.ComponentModel.CancelEventArgs e){
        if(exitApproved||check)return;
        e.Cancel=true;
        if(exiting)return;
        if(!prefs.ExitOnClose&&tray!=null){
            Dispatcher.BeginInvoke(new Action(HideManager));return;
        }
        QuitManager();
    }
    async void QuitManager(){
        if(exiting||exitApproved)return;
        RestoreManager();
        if(!IsEnabled)return;
        exiting=true;
        try{
            await Task.Yield(); // Close must not be re-entered from the initial Closing event.
            while(refreshing)await Task.Delay(50);
            if(state==null){LeaveRecovery();return;}
            if(await PrepareExit(false)){exitApproved=true;Close();}
        }catch(Exception ex){Error(ex);}
        finally{exiting=false;if(!exitApproved&&page==9)ReloadMedia();}
    }
    async Task<bool> PrepareExit(bool upgrade){
        if(busy||jobBusy||exchangeActive||androidBusy||detached.Any(w=>w.Occupied)){
            message.Text="请等待当前任务完成后再试。";return false;
        }
        SavePins();
        busy=true;root.IsEnabled=false;
        foreach(var child in detached)child.root.IsEnabled=false;
        try{
            message.Text="正在检查后台实例…";
            state=await Task.Run(()=>Bridge.Call("inventory"));
            var targets=VmTarget.Read(state);
            if(targets.Length==0)return await StopDownloads();
            var form=new Form(this,upgrade?"关机后更新？":"还有 "+targets.Length+" 台实例在运行",upgrade?"关机并更新":"关机并退出");
            form.Hint(VmTarget.Describe(targets));
            form.Hint("请先保存工作。Violet 会等待实例退出，遇到未响应的实例会保留管理器。");
            if(form.ShowDialog()!=true){message.Text="";return false;}
            if(!await StopDownloads())return false;
            foreach(var w in Hosts)w.Disconnect();
            message.Text="正在等待 "+targets.Length+" 台实例关机，请稍候…";
            Exception failure=null;
            try{await VmTarget.StopAsync(targets,(op,args)=>Bridge.Call(op,args));}
            catch(Exception ex){failure=ex;}
            state=await Task.Run(()=>Bridge.Call("inventory"));
            if(failure!=null||VmTarget.Read(state).Length!=0){
                Go(0);
                throw failure??new InvalidOperationException("检测到新启动的实例，请重新确认。");
            }
            return true;
        }catch(Exception ex){
            message.Text="未退出。请检查实例状态。";
            Error(ex);
            return false;
        }finally{root.IsEnabled=true;foreach(var child in detached)child.root.IsEnabled=true;busy=false;}
    }
}
