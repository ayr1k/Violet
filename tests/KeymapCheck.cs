using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

partial class Shell {
    const string Probe="org.violet.probe";
    static void AssertMap(bool ok,string desc){if(!ok)throw new Exception(desc);}
    static string RunGuest(string cmd){
        var data=Bridge.Call("guest_exec",new{name="bench",command=cmd},"bench");
        if(data.S("code")!="0")throw new Exception("guest "+data.S("stdout"));
        return data.S("stdout");
    }
    static async Task Until(Func<bool> ready,string label){
        for(int i=0;i<180&&!ready();i++)await Task.Delay(60);
        AssertMap(ready(),"timeout: "+label);
    }
    void MapKey(Key key,bool down){
        var e=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(screen),Environment.TickCount,key);
        e.RoutedEvent=down?Keyboard.PreviewKeyDownEvent:Keyboard.PreviewKeyUpEvent;
        screen.RaiseEvent(e);
        AssertMap(e.Handled,"unhandled "+key);
    }
    async Task CheckTouch(string path,int w,int h){
        await Until(()=>viewer!=null&&viewer.HasFrame&&foreground!=null&&foreground.Package==Probe&&foreground.Width==w&&foreground.Height==h,"profile "+w);
        mappingTimer.Stop();await Until(()=>!mappingBusy,"idle");
        string token="violet"+Guid.NewGuid().ToString("N");
        await Task.Run(()=>RunGuest("log -t VioletPointer "+token));
        MapKey(Key.W,true);await Task.Delay(80);
        MapKey(Key.D,true);await Task.Delay(80);
        MapKey(Key.Space,true);await Task.Delay(85);
        AssertMap(viewer.BindMouse(MouseButton.Right,true),"right down");await Task.Delay(85);
        MapKey(Key.W,false);MapKey(Key.D,false);await Task.Delay(85);
        MapKey(Key.Space,false);await Task.Delay(80);
        AssertMap(viewer.BindMouse(MouseButton.Right,false),"right up");await Task.Delay(80);
        MapKey(Key.Space,true);await Task.Delay(75);viewer.ReleaseInput();await Task.Delay(250);
        string log=await Task.Run(()=>RunGuest("logcat -d -s VioletPointer | sed -n '/"+token+"/,$p' |grep 'action=ACTION_'|cut -c 1-400 | tail -25"));
        File.WriteAllText(Path.Combine(path,w+"-events.txt"),log);
        AssertMap(log.Contains("ACTION_POINTER_DOWN(1)")&&log.Contains("ACTION_POINTER_DOWN(2)")&&
            log.Contains("ACTION_POINTER_UP(0)")&&log.Contains("ACTION_UP,")&&log.Contains("ACTION_CANCEL,")&&log.Contains("TOOL_TYPE_FINGER"),"multitouch sequence");
        var three=log.Split('\n').First(t=>t.Contains("ACTION_POINTER_DOWN(2)"));
        double d=.1*Math.Min(w,h)/Math.Sqrt(2);
        var x=new[]{.2*w+d,.8*w,.7*w};var y=new[]{.7*h-d,.6*h,.5*h};
        for(int i=0;i<3;i++){
            string id=i.ToString();
            var m=Regex.Match(three,@"id\["+id+@"\]="+id+@", x\["+id+@"\]=(\d+(?:\.\d+)?), y\["+id+@"\]=(\d+(?:\.\d+)?)");
            AssertMap(m.Success&&Math.Abs(double.Parse(m.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture)-x[i])<=1.1&&Math.Abs(double.Parse(m.Groups[2].Value,System.Globalization.CultureInfo.InvariantCulture)-y[i])<=1.1,"coordinate "+i+" "+three);
        }
        File.AppendAllText(Path.Combine(path,"result.txt"),w+"x"+h+" WASD diagonal + Space + right mouse, three contact positions, releases, cancel OK\n");
    }
    async Task ExerciseMappings(string output){
        await Until(()=>state!=null&&!busy,"inventory");timer.Stop();
        AssertMap(Vms.Count==1&&Running("bench")&&RootPath==Environment.GetEnvironmentVariable("VIOLET_HOME"),"isolated bench required");
        active="bench";
        await Task.Run(()=>{Bridge.Call("android_display",new{name="bench",preset="tablet"},"bench");RunGuest("am start -n org.violet.probe/.MainActivity >/dev/null 2>&1; sleep 0.5");});
        var app=await Task.Run(()=>ForegroundApp.Read("bench",DiskId("bench")));
        AssertMap(app.Package==Probe,"probe required");Go(1);
        await Until(()=>viewer!=null&&viewer.HasFrame,"tablet");
        var file=ProfileFile(Probe);
        AssertMap(!File.Exists(file),"choose a fresh dedicated test profile");
        try{
            var p=new KeyProfile();
            var editor=new KeyEditor(this,Probe,p,(BitmapSource)screen.Source,1280,800){Opacity=0,ShowInTaskbar=false,ShowActivated=false};
            editor.Show();await Task.Delay(240);
            editor.Place(.4,.4);editor.Assign("H");editor.Delete();
            editor.AddStick();editor.MoveTo(.2,.7);
            editor.Place(.85,.6);editor.Assign("W");AssertMap(p.Items.Last().Key==null,"joystick conflict");
            editor.Assign("Space");editor.MoveTo(.8,.6);
            editor.Place(.7,.5);editor.Assign("Space");AssertMap(p.Items.Last().Key==null,"duplicate");
            editor.Assign("MouseRight");editor.UpdateLayout();
            var root=(FrameworkElement)editor.Content;
            var preview=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
            preview.Render(root);Png(preview,Path.Combine(output,"editor.png"));editor.Close();
            AssertMap(p.Items.Count==3,"draft count");
            p.Save(file);p=KeyProfile.Load(file);
            AssertMap(p.Items.Count==3&&p.Items[0].Radius==.1&&p.Items[2].Key=="MouseRight","save/reload");
            AssertMap(ProfileFile("com.android.settings")!=file,"package isolation");
            var rect=CursorRect(new Point(-921.4,12.9),new Point(-120.2,649.1));
            AssertMap(rect.Left==-921&&rect.Top==13&&rect.Right==-121&&rect.Bottom==649,"cursor bounds");
            int clips=0;
            applyClip=area=>{clips+=area.HasValue?1:-1;return true;};
            CaptureArea(rect);AssertMap(clips==1&&confined,"cursor acquired");
            OnDeactivated(EventArgs.Empty);AssertMap(clips==0&&!confined,"deactivate releases cursor");
            CaptureArea(rect);MapKey(Key.Escape,true);AssertMap(clips==0&&!confined,"Esc releases cursor");
            File.AppendAllText(Path.Combine(output,"result.txt"),"Cursor clip mock: acquire, deactivate, Esc release OK\n");
            File.AppendAllText(Path.Combine(output,"result.txt"),"Editor, conflicts, save/reload, per-app isolation, negative desktop bounds OK\n");
            StartMapping();
            await CheckTouch(output,1280,800);
            EditMapping(true);await Until(()=>!editing&&!mappingBusy,"disable");
            AssertMap(!KeyProfile.Load(file).Enabled&&!viewer.BindKey(Key.Space,true,false),"F6 disabled");
            EditMapping(true);await Until(()=>!editing&&!mappingBusy,"enable");
            AssertMap(KeyProfile.Load(file).Enabled,"F6 enabled");
            await Task.Run(()=>RunGuest("input keyevent 3"));
            await Until(()=>foreground!=null&&foreground.Package!=Probe,"home");
            AssertMap(!viewer.BindKey(Key.Space,true,false),"profile leakage to home");
            await Task.Run(()=>RunGuest("am start -n org.violet.probe/.MainActivity >/dev/null 2>&1"));
            await Until(()=>foreground!=null&&foreground.Package==Probe,"return");
            File.AppendAllText(Path.Combine(output,"result.txt"),"F6 on/off, automatic foreground switch and restore OK\n");
            foreach(string preset in new[]{"phone","desktop"}){
                mappingTimer.Stop();await Until(()=>!mappingBusy,"idle");
                await Task.Run(()=>Bridge.Call("android_display",new{name="bench",preset},"bench"));
                CaptureArea(rect);
                ReconnectDisplay();AssertMap(clips==0&&!confined,"reconnect releases cursor");
                await CheckTouch(output,preset=="phone"?720:1600,preset=="phone"?1280:900);
            }
            Go(0);AssertMap(!mappingTimer.IsEnabled&&!confined,"disconnect");
            File.AppendAllText(Path.Combine(output,"result.txt"),"PASS\n");
        }finally{
            if(File.Exists(file))File.Delete(file);
        }
    }
    public static int RunMappingCheck(string path){
        var app=new Application();
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Styles"))
            app.Resources=(ResourceDictionary)System.Windows.Markup.XamlReader.Load(stream);
        var win=new Shell{Opacity=0,ShowInTaskbar=false,ShowActivated=false,check=true};
        win.Loaded+=async (s,e)=>{
            try{await win.ExerciseMappings(path);app.Shutdown(0);}
            catch(Exception ex){File.AppendAllText(Path.Combine(path,"result.txt"),ex.ToString());app.Shutdown(1);}
        };
        return app.Run(win);
    }
}
static class KeymapCheck {
    [STAThread]static int Main(string[] args){return Shell.RunMappingCheck(args[0]);}
}
