using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;

partial class Shell {
    static void Require(bool ok,string test){if(!ok)throw new Exception(test);}
    static void ClickExitButton(DependencyObject node,string label){
        var b=node as Button;
        if(b!=null&&b.Content is Panel&&((Panel)b.Content).Children.OfType<TextBlock>().Any(t=>t.Text==label)){
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;
        }
        for(int j=VisualTreeHelper.GetChildrenCount(node)-1;j>=0;j--)
            ClickExitButton(VisualTreeHelper.GetChild(node,j),label);
    }
    static string response,lastTitle;
    static void HandleDialog(object sender,RoutedEventArgs e){
        var f=sender as Form;
        if(f==null)return;
        lastTitle=f.Title;f.Opacity=0;
        f.Dispatcher.BeginInvoke(new Action(()=>{
            ClickExitButton(f.Content as DependencyObject,response);
            if(f.IsVisible)f.DialogResult=false;
        }));
    }
    async Task ExerciseMulti(string log){
        while(busy||state==null)await Task.Delay(50);
        timer.Stop();
        string[] names={"reader","worker"};
        Require(Vms.Keys.OrderBy(n=>n).SequenceEqual(names)&&names.All(n=>Alpine(n)&&!Running(n)),"needs two stopped test guests");
        InstallTray();BuildTrayMenu();
        Require(!prefs.ExitOnClose&&tray.Visible&&trayMenu.MenuItems[1].MenuItems.Count==2,"tray defaults");
        check=false;Close();await Task.Delay(180);check=true;
        Require(inTray&&!IsVisible&&tray.Visible,"idle X should hide");
        using(var pipe=new System.IO.Pipes.NamedPipeClientStream(".",SessionKey(),System.IO.Pipes.PipeDirection.Out)){
            pipe.Connect(2000);var show=System.Text.Encoding.UTF8.GetBytes("show");pipe.Write(show,0,show.Length);
        }
        for(int k=0;k<60&&inTray;k++)await Task.Delay(50);
        Require(IsVisible&&!inTray,"second launch should restore");
        trayMenu.MenuItems[2].PerformClick();Require(page==3,"tray settings");
        File.AppendAllText(log,"PASS idle X to tray, second launch, tray settings\n");
        Func<System.Collections.Generic.Dictionary<string,object>> collect;
        var config=MachineForm("reader",out collect);
        var values=collect();
        Require(values.ContainsKey("if_disk_id")&&values.ContainsKey("network")&&values.ContainsKey("forwards"),"settings bindings");
        Bridge.Call("instance_settings",values);config.Close();
        var original=preferencesPath;
        preferencesPath=Path.Combine(Path.GetDirectoryName(log),"desktop.json");
        response="保存";CustomizeTools();
        Require(File.Exists(preferencesPath),"save preferences");
        var json=new System.Web.Script.Serialization.JavaScriptSerializer();
        Require(json.Deserialize<Preferences>(File.ReadAllText(preferencesPath)).Toolbar.SequenceEqual(DefaultToolbar()),"toolbar settings");
        var legacy=json.Deserialize<Preferences>("{\"Limit\":30,\"Pins\":[]}");
        Require(!legacy.ExitOnClose&&legacy.Toolbar.SequenceEqual(DefaultToolbar()),"upgrade defaults");
        preferencesPath=original;
        HideManager();BuildTrayMenu();trayMenu.MenuItems[1].MenuItems[1].PerformClick();
        for(int k=0;k<450&&busy;k++)await Task.Delay(75);
        Require(IsVisible&&page==1&&active=="worker"&&Running("worker"),"start worker from tray");
        await Task.Delay(3200);
        Go(0);
        await VmTarget.StopAsync(VmTarget.Read(state),(op,args)=>Bridge.Call(op,args));
        state=Bridge.Call("inventory");
        Require(!Running("worker"),"stop worker");
        File.AppendAllText(log,"PASS instance settings roundtrip, saved toolbar, legacy defaults and tray start of stopped worker\n");
        selected.UnionWith(names);Go(10);
        Bridge.Call("instances_configure",new{names,cpu=2,memory_mib=1024});
        await StartSelected(names);
        state=Bridge.Call("inventory");
        Require(names.All(Running),"both started");
        File.AppendAllText(log,"PASS batch start and allocation\n");
        var targets=VmTarget.Read(state);
        Require(targets.Length==2,"identity");
        try{Bridge.Call("instance_pause",new{name="worker",if_birth="1"});throw new Exception("stale accepted");}
        catch(InvalidOperationException ex){Require(ex.Message.Contains("identity"),"wrong error");}
        for(int mode=0;mode<3;mode++){
            var a=TileBounds(SystemParameters.WorkArea,2,0,mode);
            var b=TileBounds(SystemParameters.WorkArea,2,1,mode);
            Require(a.Right<=b.Left||a.Bottom<=b.Top,"overlap");
        }
        await Task.Delay(2200);
        ArrangeTiles(names);
        for(int k=0;k<160&&detached.Any(w=>w.screen==null||w.screen.Source==null);k++)await Task.Delay(150);
        Require(detached.Count==2&&detached.All(w=>w.screen!=null&&w.screen.Source!=null),"both frames "+message.Text);
        File.AppendAllText(log,"PASS two real embedded frames and tile bounds\n");
        HostOf("reader").Close();await Task.Delay(150);
        Require(HostOf("reader")==this&&active=="reader"&&targets.All(t=>t.Alive()),"dock one group");
        check=false;Close();await Task.Delay(150);check=true;
        Require(inTray&&!IsVisible&&detached.All(w=>w.IsVisible),"independent window survives tray");
        trayMenu.MenuItems[0].PerformClick();
        Require(IsVisible&&detached.All(w=>w.IsVisible),"restore main");
        HostOf("worker").Close();await Task.Delay(150);
        Require(detached.Count==0&&targets.All(t=>t.Alive()),"dock last group");
        Go(0);
        response="取消";Require(!await PrepareExit(false)&&targets.All(t=>t.Alive()),"cancel");
        prefs.ExitOnClose=true;check=false;Close();
        for(int k=0;k<150&&exiting;k++)await Task.Delay(50);
        check=true;prefs.ExitOnClose=false;
        Require(!exiting&&IsVisible&&!inTray&&targets.All(t=>t.Alive()),"manual exit preference and cancellation");
        HideManager();BuildTrayMenu();trayMenu.MenuItems[1].MenuItems[0].PerformClick();
        for(int k=0;k<150&&busy;k++)await Task.Delay(50);
        Require(IsVisible&&page==1&&active=="reader","tray open running reader");
        Go(0);
        response="取消";Require(!await PrepareExit(true)&&targets.All(t=>t.Alive()),"cancel update");
        File.AppendAllText(log,"PASS tile X, restore, open running instance, manual exit preference, cancel update and stale identity\n");
        Bridge.Call("instance_pause",new{name="worker",if_birth=targets.Single(t=>t.Name=="worker").Born});
        Require(VmTarget.Read(Bridge.Call("inventory")).Any(t=>t.Paused),"pause");
        bool timedOut=false;
        try{await VmTarget.StopAsync(targets,(op,args)=>null,0);}
        catch(IOException){timedOut=true;}
        Require(timedOut&&targets.All(t=>t.Alive()),"timeout must not terminate the guests");
        File.AppendAllText(log,"PASS shutdown timeout leaves both processes alive\n");
        response="关机并退出";
        bool closed=false;
        Closed+=(s,e)=>closed=true;
        check=false;
        trayMenu.MenuItems[4].PerformClick();
        for(int k=0;k<400&&!closed;k++)await Task.Delay(150);
        Require(closed&&tray==null&&targets.All(t=>!t.Alive()),"wait for process exit");

        File.AppendAllText(log,"PASS paused resume, shutdown, process exit and real window close\n");
    }
    async Task ExerciseAndroidExit(string log){
        while(busy||state==null)await Task.Delay(50);
        timer.Stop();
        var targets=VmTarget.Read(state);
        Require(targets.Length==1&&targets[0].Name=="bench"&&Persistent("bench"),"requires one running persistent bench");
        active="bench";Go(1);
        for(int k=0;k<120&&screen.Source==null;k++)await Task.Delay(150);
        Require(screen.Source!=null,"console frame");
        var saved=prefs.Toolbar;
        prefs.ToolsOnSide=true;prefs.Toolbar=new System.Collections.Generic.List<string>{"record","map","capture"};
        prefs.HideMetrics=true;redrawTools();
        Require(recordButton.Parent is StackPanel&&mappingButton.Parent!=null&&captureButton.Parent!=null&&displayMetrics.Visibility==Visibility.Collapsed,"side actions");
        prefs.Toolbar.Clear();redrawTools();Require(recordButton.Parent==null&&mappingButton.Parent==null,"all optional tools hidden");
        prefs.Toolbar=saved;prefs.ToolsOnSide=prefs.HideMetrics=false;redrawTools();
        InstallTray();Fullscreen();check=false;Close();await Task.Delay(180);check=true;
        Require(inTray&&!full&&viewer==null&&targets[0].Alive(),"hide full screen and release display");
        trayMenu.MenuItems[0].PerformClick();
        for(int k=0;k<120&&screen.Source==null;k++)await Task.Delay(150);
        Require(!inTray&&screen.Source!=null&&targets[0].Alive(),"restore console");
        Go(0);
        File.AppendAllText(log,"PASS custom side, hidden buttons, fullscreen X, display sleep and live restore\n");
        response="取消";Sharing("bench");
        Require(lastTitle=="文件互通 · bench","sharing hub");
        string disk=DiskId("bench"),sample="Violet 互通 🌷\n第二行";
        response="确认复制";PreviewClipboard("bench",disk,sample,true);
        while(androidBusy)await Task.Delay(50);
        Require(Bridge.Call("android_clipboard_get",new{name="bench",if_disk_id=disk},"bench").S("text")==sample,"clipboard send preview");
        response="取消";ClipboardRead("bench",disk);
        while(androidBusy)await Task.Delay(50);
        Require(lastTitle=="复制到 Windows","preview without changing host clipboard");
        string source=Path.Combine(Path.GetDirectoryName(log),"folder");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source,"demo.txt"),sample);
        PreviewShare("bench",new[]{source},disk);
        while(exchangeActive)await Task.Delay(50);
        Require(lastTitle=="发送到共享文件夹","folder preview");
        Require(!Bridge.Call("guest_share_list",new{name="bench",if_disk_id=disk},"bench").Items("paths").Contains("folder/demo.txt"),"cancelled transfer");
        File.AppendAllText(log,"PASS sharing panel, clipboard previews and cancelled folder drop\n");
        Go(10);ArrangeTiles(new[]{"bench"});
        for(int k=0;k<160&&detached.Count==1&&HostOf("bench").screen.Source==null;k++)await Task.Delay(150);
        Require(detached.Count==1&&HostOf("bench").screen.Source!=null,"Android frame "+message.Text);
        File.AppendAllText(log,"PASS Android embedded tile frame\n");
        response="关机并更新";
        Require(await PrepareExit(true)&&!targets[0].Alive(),"Android update shutdown");
        File.AppendAllText(log,"PASS Android shutdown before upgrade, process exited\n");
    }
    public static int RunMultiCheck(string path,bool android){
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        using(var stream=System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Styles"))
            app.Resources=(ResourceDictionary)System.Windows.Markup.XamlReader.Load(stream);
        EventManager.RegisterClassHandler(typeof(Form),LoadedEvent,new RoutedEventHandler(HandleDialog));
        var win=new Shell{Opacity=0,ShowInTaskbar=false,ShowActivated=false,check=true};
        string log=Path.Combine(path,"result.txt");
        win.Loaded+=async (s,e)=>{
            try{if(android)await win.ExerciseAndroidExit(log);else await win.ExerciseMulti(log);app.Shutdown(0);}
            catch(Exception ex){File.AppendAllText(log,ex.ToString());app.Shutdown(1);}
        };
        return RunManager(app,win,new string[0]);
    }
}
static class MultiCheck {
    [STAThread]static int Main(string[] args){return Shell.RunMultiCheck(args[0],args.Length==2&&args[1]=="android");}
}
