using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Shell {
    static int assertions;
    static void AssertVio(bool ok,string label){
        if(!ok)throw new Exception("FAIL "+label);
        assertions++;Console.WriteLine("PASS "+label);
    }
    static void RefuseVio(Action act,string label){
        try{act();}catch(IOException){AssertVio(true,label);return;}catch(InvalidDataException){AssertVio(true,label);return;}
        throw new Exception("Accepted "+label);
    }
    static IEnumerable<T> VioParts<T>(DependencyObject node) where T:DependencyObject {
        if(node is T)yield return (T)node;
        for(int j=0;j<VisualTreeHelper.GetChildrenCount(node);j++)
            foreach(var c in VioParts<T>(VisualTreeHelper.GetChild(node,j)))yield return c;
    }
    static string VioText(DependencyObject node){return string.Join("|",VioParts<TextBlock>(node).Select(t=>t.Text.Trim()));}
    static void VioButtons(FrameworkElement node){
        foreach(var b in VioParts<Button>(node).Where(b=>b.IsEnabled).ToArray())b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static void ValidateLink(string dir,string manager){
        RefuseVio(()=>VioLocal.Digest(@"\\server\share\VioDroid.exe"),"UNC path rejected before file access");
        RefuseVio(()=>VioLocal.Digest("https://example.invalid/VioDroid.exe"),"URL rejected");
        RefuseVio(()=>VioLocal.Digest("VioDroid.exe"),"bare program name rejected");
        RefuseVio(()=>VioLocal.Digest(Path.Combine(dir,"violet.exe")),"wrong executable name rejected");
        string path=Path.Combine(dir,"VioDroid.exe");
        File.Copy(Assembly.GetExecutingAssembly().Location,path);
        RefuseVio(()=>VioLocal.Digest(path),"incomplete directory");
        string engine=Path.Combine(dir,"violet.exe");File.Copy(Assembly.GetExecutingAssembly().Location,engine);
        RefuseVio(()=>VioLocal.Digest(path),"renamed unrelated executable");
        var token=CancellationToken.None;
        var calls=new List<string>();
        var order=new List<string>();
        foreach(int old in new[]{0,3,4}){
            int result=VioInstall.Prepare(path,dir,token,s=>{},()=>{throw new Exception("unexpected write");},
                (x,a)=>{calls.Add(a);return old;},(m,p)=>{throw new Exception("unexpected media");});
            AssertVio(result==old&&calls.Single()=="--setup-status","existing environment is untouched, status "+old);
            calls.Clear();
        }
        int fresh=VioInstall.Prepare(path,dir,token,s=>{},()=>order.Add("commit"),
            (x,a)=>{calls.Add(a);return calls.Count==1?2:0;},(m,p)=>order.Add(m.Id));
        AssertVio(fresh==0&&String.Join(",",order)=="QEMU,Android13,commit"&&calls.Count==2&&
            calls[1]=="--prepare-local \""+Path.Combine(dir,"images",Media.Catalog.Single(m=>m.Id=="Android13").FileName)+"\" \""+
            Path.Combine(Media.Runtime,"qemu-system-x86_64.exe")+"\"","fresh setup order and quoted paths");
        if(manager==null)return;
        string archive=Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(manager)),Path.GetFileName(VioInstall.Url));
        if(File.Exists(archive)){
            var parent=Path.Combine(dir,"test packages");
            var bad=Path.Combine(dir,"bad.zip");
            var bytes=File.ReadAllBytes(archive);bytes[150]^=1;File.WriteAllBytes(bad,bytes);
            RefuseVio(()=>VioInstall.Install(parent,bad,token,s=>{}),"same-size corrupted archive rejected");
            try{VioInstall.Install(parent,archive,new CancellationToken(true),s=>{});throw new Exception("cancel ignored");}
            catch(OperationCanceledException){AssertVio(!Directory.Exists(parent),"no installation after cancellation or corruption");}
            string installed=VioInstall.Install(parent,archive,token,s=>{});
            AssertVio(VioLocal.Digest(installed)==VioInstall.Pin&&VioInstall.Install(parent,bad,token,s=>{})==installed,"verified official ZIP extracted, retry reuses validated manager");
            File.AppendAllText(Path.Combine(Path.GetDirectoryName(installed),"violet.exe"),"changed");
            RefuseVio(()=>VioInstall.Install(parent,archive,token,s=>{}),"modified companion engine not replaced or run");
        }
        File.Copy(manager,path,true);File.Copy(Path.Combine(Path.GetDirectoryName(manager),"violet.exe"),engine,true);
        string pin=VioLocal.Digest(path);
        AssertVio(pin.Length==64,"local VioDroid 1.0 component fingerprint");
        var open=ApiAction("--open org.example.notes "+new string('c',32));
        var info=VioLocal.ColdStart(path,pin,open);
        AssertVio(info.FileName==path&&info.WorkingDirectory==dir&&!info.UseShellExecute&&info.Arguments=="--open org.example.notes "+open.disk,"cold launch path, working directory and exact arguments");
        AssertVio(VioLocal.ColdStart(path,pin,ApiAction("")).Arguments=="","manager opens without switches");
        AssertVio(VioLocal.ColdStart(path,pin,ApiAction("--install-picker")).Arguments=="--install-picker","picker cannot carry an APK path");
        var shortcut=ApiAction("--shortcut org.example.notes "+open.disk);
        AssertVio(VioLocal.ColdStart(path,pin,shortcut).Arguments=="--shortcut org.example.notes "+open.disk,"offline shortcut uses only package and disk");
        VioLocal.VerifyStartup(path,pin);
        RefuseVio(()=>VioLocal.ColdStart(path,pin,VioContract.Request.Make("startup-on")),"login setting never launches the manager");
        RefuseVio(()=>VioLocal.ColdStart(path,pin,ApiAction("--stop")),"stop never launches manager");
        RefuseVio(()=>VioLocal.ColdStart(path,pin,VioContract.Request.Make("status")),"polling cannot launch manager");
        open.package="org.example;start";RefuseVio(()=>VioLocal.ColdStart(path,pin,open),"malformed launch command");
        File.AppendAllText(engine,"test");
        RefuseVio(()=>VioLocal.ColdStart(path,pin,shortcut),"changed binary cannot create a shortcut");
        RefuseVio(()=>VioLocal.VerifyStartup(path,pin),"changed binary cannot be registered for login");
        RefuseVio(()=>VioLocal.ColdStart(path,pin,ApiAction("--start")),"changed companion requires new selection");
    }
    static void VioPipe(string disk){
        string channel="violet-b1-"+Guid.NewGuid().ToString("N");
        var actions=new List<string>();
        var server=new Thread(()=>VioContract.Serve(channel,()=>actions.Count<6,r=>{
            actions.Add(r.action);return new VioContract.Reply{state="ready",version="1.0.0-dev",windows=2,disk=disk,
                capabilities=new[]{"status","show","start","stop","open","install-picker"},code=r.action=="status"?"ok":"accepted"};
        })){IsBackground=true};server.Start();
        var bad=VioContract.Request.Make("status");bad.protocol=2;
        AssertVio(VioContract.Send(bad,channel,3000).code=="version","unsupported protocol refused");
        AssertVio(VioContract.Send(VioContract.Request.Make("guest_exec"),channel,3000).code=="invalid","no arbitrary guest operation");
        var ok=VioContract.Send(VioContract.Request.Make("status"),channel,3000);
        AssertVio(VioLocal.Compatible(ok)&&VioState(ok).Contains("2 / 3"),"v1 status and window count over real Windows pipe");
        foreach(string cmd in new[]{"","--start","--stop","--install-picker","--open org.example.notes "+disk}){
            var req=ApiAction(cmd);var reply=VioContract.Send(req,channel,3000);
            AssertVio(reply.id==req.id&&reply.code=="accepted","correlated "+req.action+" response");
        }
        AssertVio(server.Join(3000)&&string.Join(",",actions)=="status,show,start,stop,install-picker,open","exactly six accepted operations");
    }
    static void Pump(int milliseconds){
        var frame=new DispatcherFrame();
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(milliseconds)};
        timer.Tick+=(s,e)=>{timer.Stop();frame.Continue=false;};
        timer.Start();Dispatcher.PushFrame(frame);
    }
    void TestAutoRefresh(string dir,string disk,VioContract.Reply reply){
        int polls=0;
        var clock=System.Diagnostics.Stopwatch.StartNew();
        long second=0;
        var view=VioPage(dir,()=>{
            if(Interlocked.Increment(ref polls)==2)second=clock.ElapsedMilliseconds;
            return reply;
        });
        var host=new Window{ShowActivated=false,ShowInTaskbar=false,Opacity=0,Content=view,Width=800,Height=650};
        host.Show();Pump(450);
        AssertVio(polls==1&&VioText(view).Contains(RefreshHint)&&VioText(view).Contains("2 / 3"),"immediate visible-page refresh");
        File.WriteAllText(Path.Combine(dir,"apps-"+disk+".json"),new JavaScriptSerializer().Serialize(new[]{new{Package="org.example.auto",Label="AutoRefreshed",Launchable=true}}));
        File.WriteAllText(Path.Combine(dir,"catalog-index.json"),new JavaScriptSerializer().Serialize(new{schema=1,disk,revision="2"}));
        Pump(5200);
        AssertVio(polls==2&&second>=4800&&second<5600&&VioText(view).Contains("AutoRefreshed"),"5s tick refreshes a changed catalog without manual clicks ("+second+"ms)");
        host.Hide();Pump(5200);
        AssertVio(polls==2,"no polling while hidden");
        host.Show();Pump(350);
        AssertVio(polls==3,"immediate refresh on return");
        host.Close();
    }
    internal static void LocalChecks(string dir,string fixture,string icons){
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Styles"))
            app.Resources=(ResourceDictionary)System.Windows.Markup.XamlReader.Load(stream);
        var shell=new Shell{check=true,captures=dir};
        shell.inventoryState=new Map{{"root",dir},{"host",new Map{{"whp",true}}},{"instances",new Map()},{"volumes",new Map()}};
        shell.LoadPreferences();shell.Go(11);shell.Capture("local");
        AssertVio(VioText(shell.nav).Contains("VioDroid"),"dedicated VioDroid entry in Violet workspace");
        AssertVio(VioText(shell.pane).Contains("选择本地程序")&&VioText(shell.pane).Contains("一键下载并配置"),"explicit setup and local selection");
        int choose=0,connect=0,install=0;
        var welcome=VioWelcome(()=>install++,()=>choose++,()=>connect++,"");
        welcome.Measure(new Size(530,480));welcome.Arrange(new Rect(0,0,530,480));welcome.UpdateLayout();VioButtons(welcome);
        AssertVio(choose==1&&connect==1&&install==1,"independent installation, selection and session buttons");
        shell.prefs.VioPath=@"D:\Apps\VioDroid\VioDroid.exe";shell.prefs.VioDigest="sample";shell.SavePreferences();
        shell.preferencesPath=null;shell.prefs=new Preferences();shell.LoadPreferences();
        AssertVio(shell.prefs.VioDigest=="sample"&&shell.prefs.VioPath.EndsWith("VioDroid.exe"),"binding saved and reloaded");
        string disk=new string('b',32),index=Path.Combine(dir,"catalog-index.json"),cache=Path.Combine(dir,"apps-"+disk+".json");
        var json=new JavaScriptSerializer{MaxJsonLength=16777216};
        File.WriteAllText(index,json.Serialize(new{schema=1,disk,revision="1"}));
        var items=new List<object>();
        if(icons!=null){
            var sample=json.Deserialize<Map>(File.ReadAllText(icons)).Items("apps").Cast<Map>();
            foreach(var a in sample.Where(m=>new[]{"com.amaze.filemanager","com.termux","net.sourceforge.opencamera"}.Contains(m.S("package"))))
                items.Add(new{Package=a.S("package"),Label=a.S("label"),Launchable=true,Icon=a.S("icon_png")});
        }
        if(items.Count==0)items.Add(new{Package="org.example.notes",Label="Notes",Launchable=true});
        int valid=items.Count;
        items.Add(new{Package="org.bad;run",Label="Invalid",Launchable=true});
        File.WriteAllText(cache,json.Serialize(items));
        var reply=new VioContract.Reply{state="ready",windows=2,disk=disk,version="1.1.0",startup=false,code="ok",protocol=1,
            capabilities=new[]{"status","open","show","start","stop","install-picker","startup-on","startup-off"}};
        var calls=new List<string>();
        Action<string> render=name=>{
            calls.Clear();
            var linked=BuildVioBody(dir,calls.Add,()=>calls.Add("refresh"),T(VioState(reply),13,Muted),
                Pair(T(shell.prefs.VioPath,12,Muted),Row(Btn("更换程序",()=>{},"",false,true),Btn("解除关联",()=>{},"",false,true))),reply,true,reply.startup,flag=>calls.Add(flag?"on":"off"));
            var panel=(DockPanel)shell.pane.Child;panel.Children.RemoveAt(panel.Children.Count-1);panel.Children.Add(linked);
            shell.Capture(name);VioButtons(linked);
        };
        render("legacy");
        AssertVio(!calls.Any(a=>a.StartsWith("--shortcut ")),"older managers do not receive shortcut requests");
        reply.capabilities=reply.capabilities.Concat(new[]{"shortcut"}).ToArray();
        render("connected");
        AssertVio(calls.Count(a=>a.StartsWith("--shortcut ")&&a.EndsWith(" "+disk))==valid,"one shortcut action per launchable application");
        var sw=VioParts<CheckBox>(shell.pane).Single(b=>Convert.ToString(b.Content)=="开机自启动");
        AssertVio(sw.IsEnabled&&sw.IsChecked==false,"VioDroid login toggle defaults off");
        sw.IsChecked=true;sw.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertVio(calls.Contains("on"),"explicit click enables login startup without turning on the guest");
        AssertVio(calls.Count(a=>a.StartsWith("--open "))==valid&&!VioText(shell.pane).Contains("Invalid"),"only valid packages launch");
        AssertVio(calls.Contains("")&&calls.Contains("--start")&&calls.Contains("--stop")&&calls.Contains("--install-picker")&&calls.Contains("refresh"),"connected actions and manual refresh");
        shell.Width=790;shell.Height=585;render("compact");
        AssertVio(VioParts<Button>(shell.pane).Where(b=>b.IsEnabled).All(b=>b.ActualWidth>0&&b.TranslatePoint(new Point(b.ActualWidth,0),shell.root).X<=790),"compact action buttons fit");
        reply.busy=true;render("busy");AssertVio(calls.Count==2&&calls.Contains("")&&calls.Contains("refresh"),"busy manager blocks duplicate operations");
        reply.busy=false;reply.disk=new string('a',32);render("stale");
        AssertVio(!calls.Any(a=>a.StartsWith("--open ")),"obsolete disk cannot launch cached applications");
        reply.disk=disk;shell.TestAutoRefresh(dir,disk,reply);File.WriteAllText(index,json.Serialize(new{schema=2,disk}));render("schema");
        AssertVio(!calls.Any(a=>a.StartsWith("--open ")),"incompatible catalog rejected");
        File.WriteAllText(index,"{");render("broken");AssertVio(VioText(shell.pane).Contains("暂不可读"),"broken catalog leaves usable page");
        shell.UnlinkVio();shell.Capture("unlinked");
        AssertVio(shell.prefs.VioPath==""&&shell.prefs.VioDigest==null&&File.Exists(cache),"disconnect preserves app data");
        shell.ConnectVioSession();shell.preferencesPath=null;shell.prefs=new Preferences{VioPath=""};shell.LoadPreferences();
        AssertVio(shell.prefs.VioPath==null&&shell.prefs.VioDigest==null,"reconnect restores discovery without trusting a launch path");
        ValidateLink(dir,fixture);VioPipe(disk);
        AssertVio(ReleaseFeed.Order("0.9.6")<ReleaseFeed.Order("1.0.0b1")&&ReleaseFeed.Order("1.0.0b1")<ReleaseFeed.Order("1.0.0b2")&&
            ReleaseFeed.Order("1.0.0b9")<ReleaseFeed.Order("1.0.0b10")&&ReleaseFeed.Order("1.0.0b10")<ReleaseFeed.Order("1.0.0"),"numeric beta ordering and stable promotion");
        RefuseVio(()=>ReleaseFeed.Order("1.0.0b1/../setup"),"invalid version syntax");
        Console.WriteLine("Passed "+assertions);
        app.Shutdown();
    }
}
static class VioDroidCheck {
    [STAThread] public static int Main(string[] args){
        try{Shell.LocalChecks(args[0],args.Length>1&&args[1]!="-"?args[1]:null,args.Length>2?args[2]:null);return 0;}
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
