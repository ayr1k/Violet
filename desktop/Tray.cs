using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Forms=System.Windows.Forms;

partial class Shell {
    Forms.NotifyIcon tray;
    Forms.ContextMenu trayMenu;
    System.Drawing.Icon trayIcon;
    bool inTray,sleepingDisplay;
    void InstallTray(){
        if(tray!=null)return;
        trayIcon=System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location);
        trayMenu=new Forms.ContextMenu();
        trayMenu.Popup+=(s,e)=>BuildTrayMenu();
        BuildTrayMenu();
        tray=new Forms.NotifyIcon{Icon=trayIcon,Text="Violet",ContextMenu=trayMenu,Visible=true};
        tray.MouseClick+=(s,e)=>{if(e.Button==Forms.MouseButtons.Left)RestoreManager();};
    }
    void DisposeTray(){
        if(tray!=null){tray.Visible=false;tray.Dispose();tray=null;}
        if(trayMenu!=null){trayMenu.Dispose();trayMenu=null;}
        if(trayIcon!=null){trayIcon.Dispose();trayIcon=null;}
    }
    void BuildTrayMenu(){
        var old=trayMenu.MenuItems.Cast<Forms.MenuItem>().ToArray();
        trayMenu.MenuItems.Clear();
        foreach(var item in old)item.Dispose();
        var items=trayMenu.MenuItems;
        items.Add("打开 Violet",(s,e)=>RestoreManager()).DefaultItem=true;
        var group=items.Add("打开实例");
        if(state!=null)foreach(string key in Vms.Keys.OrderByDescending(Running).ThenBy(x=>x)){
            string name=key;
            string label=Paused(name)?"已暂停":Running(name)?"运行中":"启动";
            group.MenuItems.Add(name+"    ·    "+label,(s,e)=>OpenFromTray(name));
        }
        if(group.MenuItems.Count==0)group.MenuItems.Add("暂无实例").Enabled=false;
        items.Add("下载任务"+(ActiveDownloads>0?"  ·  "+ActiveDownloads:""),(s,e)=>{
            RestoreManager();if(state!=null&&!exiting){mediaFilter="任务";Go(9);}
        });
        items.Add("AI 任务",(s,e)=>{RestoreManager();AiTasks();});
        items.Add("设置",(s,e)=>OpenFromTray(null));
        items.Add("-");
        items.Add("关闭全部实例并退出",(s,e)=>QuitManager());
    }
    void HideManager(){
        if(exiting||exitApproved||tray==null)return;
        ReleaseCursor();
        if(viewer!=null)viewer.ReleaseInput();
        if(full)Fullscreen();
        inTray=true;
        SleepDisplay();
        Hide();
    }
    void RestoreManager(){
        if(exitApproved)return;
        inTray=false;
        if(!IsVisible)Show();
        if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
        WakeDisplay();
        Activate();
        if(screen!=null&&screen.IsEnabled)screen.Focus();
    }
    async void OpenFromTray(string name){
        RestoreManager();
        if(exiting||!IsEnabled)return;
        while(refreshing)await Task.Delay(50);
        if(busy||androidBusy||exchangeActive||jobBusy){message.Text="请等待当前任务完成。";return;}
        if(name==null&&state!=null){Go(3);return;}
        busy=true;
        bool ready=false;
        try{
            state=await Task.Run(()=>Bridge.Call("inventory"));
            if(name==null){Go(3);return;}
            if(!Vms.ContainsKey(name)){Go(0);message.Text="该实例已移除。";return;}
            if(Running(name)){ShowInstance(name);return;}
            ready=true;
        }catch(Exception ex){Error(ex);}
        finally{busy=false;}
        if(ready&&!exiting&&!inTray){
            if(page==1&&active==name&&SameDisplay(state))return;
            Launch(name);
        }
    }

    // One manager per installation, user and data override. A second launch,
    // including an Android app shortcut, wakes the resident manager.
    static string SessionKey(){
        string scope=WindowsIdentity.GetCurrent().User.Value+"|"+System.Diagnostics.Process.GetCurrentProcess().SessionId+"|"+
            AppDomain.CurrentDomain.BaseDirectory+"|"+Environment.GetEnvironmentVariable("VIOLET_HOME");
        using(var hash=System.Security.Cryptography.SHA256.Create())
            return "Violet-"+BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(scope.ToUpperInvariant()))).Replace("-","");
    }
    static int RunManager(Application app,Shell win,string[] args){
        string key=SessionKey();
        bool first;
        using(var gate=new Mutex(false,@"Local\"+key,out first)){
            if(!first){
                using(var client=new NamedPipeClientStream(".",key,PipeDirection.Out,PipeOptions.None,TokenImpersonationLevel.Identification)){
                    client.Connect(3000);
                    var bytes=Encoding.UTF8.GetBytes(args.Length==4&&args[0]=="--launch"?String.Join("\n",args):"show");
                    client.Write(bytes,0,bytes.Length);
                }
                return 0;
            }
            var acl=new PipeSecurity();
            acl.SetAccessRuleProtection(true,false);
            acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,PipeAccessRights.FullControl,AccessControlType.Allow));
            using(var server=new NamedPipeServerStream(key,PipeDirection.In,1,PipeTransmissionMode.Message,PipeOptions.Asynchronous,1024,1024,acl)){
                win.Listen(server);
                return app.Run(win);
            }
        }
    }
    async void Listen(NamedPipeServerStream server){
        var buf=new byte[1024];
        while(!exitApproved){
            try{
                await server.WaitForConnectionAsync().ConfigureAwait(false);
                int n=await server.ReadAsync(buf,0,buf.Length).ConfigureAwait(false);
                if(n==0||!server.IsMessageComplete)continue;
                var args=Encoding.UTF8.GetString(buf,0,n).Split('\n');
                await Dispatcher.InvokeAsync(()=>{
                    if(exitApproved||exiting)return;
                    RestoreManager();
                    if(args.Length!=4||args[0]!="--launch")return;
                    try{
                        ValidateApp(args[1],args[2],args[3]);
                        if(state==null||refreshing)pendingLaunch=args;
                        else if(IsEnabled)OpenApp(args[1],args[2],args[3]);
                    }catch(Exception ex){Error(ex);}
                });
            }catch(ObjectDisposedException){return;}
            catch(OperationCanceledException){return;}
            catch(IOException){if(exitApproved)return;}
            finally{try{if(server.IsConnected)server.Disconnect();}catch(IOException){}catch(ObjectDisposedException){}}
        }
    }
}
