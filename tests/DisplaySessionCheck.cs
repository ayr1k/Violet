using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Media;

partial class Shell {
    static void Require(bool ok,string note){if(!ok)throw new Exception(note);}
    async Task Ready(int w,int h,string output,string name){
        for(int i=0;i<240&&(viewer==null||!viewer.HasFrame||!screen.IsEnabled);i++)await Task.Delay(50);
        Require(viewer!=null&&viewer.HasFrame&&screen.IsEnabled,"No new frame: "+name+" "+displayMetrics.Text);
        await Task.Delay(600);
        var src=(BitmapSource)screen.Source;
        Require(src.PixelWidth==w&&src.PixelHeight==h,"Unexpected dimensions "+src.PixelWidth+"x"+src.PixelHeight);
        Png(src,Path.Combine(output,name+".png"));
        File.AppendAllText(Path.Combine(output,"result.txt"),name+" "+w+"x"+h+" ready\n");
    }
    static int Pixel(BitmapSource frame,int x,int y){
        var rgb=new FormatConvertedBitmap(frame,PixelFormats.Bgr32,null,0);
        var b=new byte[4];rgb.CopyPixels(new Int32Rect(x,y,1,1),b,4,0);
        return b[0]+b[1]+b[2];
    }
    static void CheckMovie(string path,int rate,int w,int h,bool checkBars,string output){
        using(var r=new BinaryReader(File.OpenRead(path))){
            var s=r.BaseStream;
            s.Position=4;Require(r.ReadInt32()==s.Length-8,"RIFF size");
            s.Position=48;int count=r.ReadInt32();
            s.Position=64;Require(r.ReadInt32()==w&&r.ReadInt32()==h,"AVI canvas");
            s.Position=132;Require(r.ReadInt32()==rate,"AVI rate");
            s.Position=140;Require(r.ReadInt32()==count&&count>rate/3,"AVI length");
            s.Position=224;
            bool portrait=false,landscape=false;
            for(int n=0;n<count;n++){
                Require(new string(r.ReadChars(4))=="00dc","MJPEG chunk");
                int len=r.ReadInt32();
                if(n%Math.Max(1,rate/6)==0){
                    using(var input=new MemoryStream(r.ReadBytes(len))){
                        var frame=new JpegBitmapDecoder(input,BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0];
                        Require(frame.PixelWidth==w&&frame.PixelHeight==h,"varying JPEG dimensions");
                        int edge=Pixel(frame,w/10,h/2),right=Pixel(frame,w*9/10,h/2),center=Pixel(frame,w/2,h/2);
                        if(edge<12&&right<12&&center>40)portrait=true;
                        if(edge>40&&right>40)landscape=true;
                    }
                }else s.Position+=len;
                s.Position+=len&1;
            }
            Require(new string(r.ReadChars(4))=="idx1"&&r.ReadInt32()==16*count&&s.Length==s.Position+16*count,"AVI index");
            Require(!checkBars||(portrait&&landscape),"Expected both fitted portrait and full landscape");
            File.AppendAllText(Path.Combine(output,"result.txt"),"AVI "+rate+" fps, "+count+" frames, JPEG decode + index OK"+(checkBars?", portrait centered + landscape OK":"")+"\n");
        }
    }
    async Task VerifySession(string output){
        for(int i=0;i<120&&(state==null||busy);i++)await Task.Delay(50);
        Require(state!=null&&Vms.Count==1&&Running("bench")&&RootPath==Environment.GetEnvironmentVariable("VIOLET_HOME"),"isolated bench required");
        timer.Stop();active="bench";
        await Task.Run(()=>Bridge.Call("android_display",new{name="bench",preset="tablet"},"bench"));
        prefs=new Preferences{Limit=30,RecordingRate=24};
        Go(1);await Ready(1280,800,output,"tablet");
        Require(performancePanel.Visibility==Visibility.Collapsed&&!performancePanel.IsHitTestVisible,"HUD must be optional and ignore input");
        TogglePerformance();await Task.Delay(1300);
        Require(performancePanel.Visibility==Visibility.Visible&&performanceText.Text.Contains("提交")&&performanceText.Text.Contains("接收"),"missing performance metrics");
        Require(viewer.SurfaceCount<=8,"surface bound");
        var preview=new RenderTargetBitmap((int)viewport.ActualWidth,(int)viewport.ActualHeight,96,96,PixelFormats.Pbgra32);
        preview.Render(viewport);Png(preview,Path.Combine(output,"performance.png"));
        Require(performancePanel.ActualHeight>45&&performancePanel.ActualWidth>140,"HUD layout");
        File.AppendAllText(Path.Combine(output,"result.txt"),"F8 live counters, non-interactive overlay OK\n");
        ToggleRecord();var r=recording;Require(r!=null,"record start");await Task.Delay(500);
        foreach(var preset in new[]{"phone","compact","desktop","tablet"}){
            if(preset=="compact"){prefs.Compact=true;Fullscreen();}
            else{
                prefs.Compact=false;
                await Task.Run(()=>Bridge.Call("android_display",new{name="bench",preset},"bench"));
            }
            var old=screen.Source;
            ReconnectDisplay();
            Require(!screen.IsEnabled&&screen.Source==old&&!viewer.HasFrame,"stale input or blank reconnect");
            await Ready(preset=="phone"?720:preset=="compact"?540:1280,
                preset=="phone"?1280:preset=="compact"?960:preset=="desktop"?720:800,output,"switch-"+preset);
            Require(recording==r,"recording interrupted");
            Require(performancePanel.Parent==viewport&&screen.Parent==viewport&&performancePanel.Visibility==Visibility.Visible,"HUD detached");
            if(full){Require(overlay.Child==viewport,"fullscreen HUD missing");Fullscreen();}
        }
        TogglePerformance();
        Require(performancePanel.Visibility==Visibility.Collapsed,"HUD toggle failed");
        var before=viewer;
        Refresh();
        for(int i=0;i<120&&viewer==before;i++)await Task.Delay(50);
        Require(viewer!=before,"refresh did not reconnect");
        await Ready(1280,800,output,"refresh");
        Require(recording==r,"F5 interrupted recording");
        // Terminate only the display reader created by this hidden test window.
        before=viewer;
        var pipe=(System.Diagnostics.Process)typeof(Viewer).GetField("pipe",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(before);
        pipe.Kill();
        for(int i=0;i<120&&viewer==before;i++)await Task.Delay(50);
        Require(viewer!=before,"reader was not replaced");
        await Ready(1280,800,output,"recovered");
        Require(recording==r,"reader recovery interrupted recording");
        before=viewer;
        pipe=(System.Diagnostics.Process)typeof(Viewer).GetField("pipe",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(before);
        pipe.Kill();
        for(int i=0;i<320&&(viewer==before||!viewer.HasFrame);i++)await Task.Delay(50);
        Require(viewer!=before&&viewer.HasFrame&&displayMetrics.Text.Contains("F5")&&!prefs.DemandFrames&&recording==r,"temporary compatibility fallback "+displayMetrics.Text+" / "+message.Text);
        File.AppendAllText(Path.Combine(output,"result.txt"),"Second interruption: compatibility frame, recording and original preferences OK\n");
        ReconnectDisplay();ReconnectDisplay();
        await Ready(1280,800,output,"rapid-reconnect");
        Require(recording==r,"rapid reconnect interrupted recording");
        Go(0);Require(recording==null&&File.Exists(r.Target),"navigation did not finalize recording");
        CheckMovie(r.Target,24,1280,800,true,output);
        Go(1);await Ready(1280,800,output,"return");
        foreach(int rate in new[]{12,30}){
            prefs.RecordingRate=rate;ToggleRecord();r=recording;await Task.Delay(900);ToggleRecord();
            CheckMovie(r.Target,rate,1280,800,false,output);
        }
        Go(0);
        File.AppendAllText(Path.Combine(output,"result.txt"),"PASS\n");
    }
    async Task VerifyResolution(string output,string name){
        for(int i=0;i<120&&(state==null||busy);i++)await Task.Delay(50);
        Require(state!=null&&Vms.Count==1&&Running(name)&&HasAndroidCompositor(name)&&
            RootPath==Environment.GetEnvironmentVariable("VIOLET_HOME"),"isolated Bliss instance required");
        timer.Stop();active=name;
        await Task.Run(()=>Bridge.Call("android_display",new{name,preset="native"},name));
        prefs=new Preferences{Limit=30};
        Go(1);await Ready(1280,800,output,"default");
        foreach(var check in new[]{new[]{3,1600,900},new[]{4,1080,1920},new[]{8,3840,2160},new[]{0,1280,800}}){
            var reader=viewer;
            ApplyResolution(name,check[0]);
            for(int i=0;i<240&&reader==viewer;i++)await Task.Delay(50);
            Require(reader!=viewer,"resolution action did not reconnect the viewer");
            await Ready(check[1],check[2],output,"preset-"+check[0]);
            Require(prefs.OriginalResolutionDisks.Contains(DiskId(name))==(check[0]!=0)&&!prefs.FullStream,
                "original resolution must be scoped to the selected disk");
            if(check[0]==3){
                ReconnectDisplay();
                await Ready(1600,900,output,"reconnect-1600x900");
            }
        }
        Go(0);
        File.AppendAllText(Path.Combine(output,"result.txt"),"PASS resolution selection and viewer output\n");
    }
    public static int RunCheck(string path,string resolutionInstance){
        var app=new Application();
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Styles"))
            app.Resources=(ResourceDictionary)System.Windows.Markup.XamlReader.Load(stream);
        var win=new Shell{Opacity=0,ShowInTaskbar=false,ShowActivated=false,check=true};
        win.Loaded+=async (s,e)=>{
            try{
                if(resolutionInstance==null)await win.VerifySession(path);
                else await win.VerifyResolution(path,resolutionInstance);
                app.Shutdown(0);
            }
            catch(Exception ex){File.AppendAllText(Path.Combine(path,"result.txt"),ex.ToString());app.Shutdown(1);}
        };
        return app.Run(win);
    }
}
static class DisplaySessionCheck {
    [STAThread]static int Main(string[] args){return Shell.RunCheck(args[0],args.Length==2?args[1]:null);}
}
