using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

// Exercise the real WPF Image/Viewer in a hidden test window. No user input or clipboard.
static class DisplayBench {
    static int LauncherFrames(string name){
        var result=Bridge.Call("guest_exec",new{name,command="dumpsys gfxinfo com.android.launcher3 | grep 'Total frames rendered' | head -1"},name);
        var match=System.Text.RegularExpressions.Regex.Match(result.S("stdout"),@"Total frames rendered:\s+(\d+)");
        return match.Success?int.Parse(match.Groups[1].Value):-1;
    }
    [STAThread] static int Main(string[] args){
        if(args.Length!=3||args[0]!="bench")return 2;
        string name=args[0],mode=args[1];
        var host=new Window{Width=1000,Height=660,ShowActivated=false,ShowInTaskbar=false,Opacity=0};
        var img=new Image{Stretch=Stretch.Uniform};host.Content=img;
        var app=new Application();
        var stamps=new List<double>();
        var watch=new Stopwatch();
        var metrics=new List<string>();
        bool measuring=false;
        string error=null;
        Viewer viewer=null;
        host.Loaded+=async (s,e)=>{
            int code=1;
            try{
                var profile=Bridge.Call("inventory").Obj("instances").Obj(name);
                if(profile==null||profile.Obj("run")==null||profile.S("kind")!="android")throw new Exception("Dedicated running test profile required");
#if LEGACY
                viewer=new Viewer(img,name,a=>error=a,mode=="light",0,m=>metrics.Add(m),mode!="rfb",mode=="demand");
#else
                viewer=new Viewer(img,name,a=>error=a,mode=="light",0,m=>metrics.Add(m),mode!="rfb"&&mode!="direct",mode=="demand",mode=="compact",mode=="direct");
#endif
                for(int i=0;i<160&&img.Source==null&&error==null;i++)await Task.Delay(100);
                if(error!=null||img.Source==null)throw new Exception(error??"no source");
                EventHandler observed=(o,a)=>{if(measuring)stamps.Add(watch.Elapsed.TotalMilliseconds);};
                var current=img.Source;
                current.Changed+=observed;
                var prop=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(Image.SourceProperty,typeof(Image));
                prop.AddValueChanged(img,(o,a)=>{
                    if(current==img.Source)return;
                    current.Changed-=observed;
                    current=img.Source;current.Changed+=observed;
                    if(measuring)stamps.Add(watch.Elapsed.TotalMilliseconds);
                });
                await Task.Delay(1600);
                int guestBefore=await Task.Run(()=>LauncherFrames(name));
#if !LEGACY
                long rx=viewer.ReceivedFrames,submitted=viewer.FrameNumber,replaced=viewer.ReplacedFrames,misses=viewer.LockMisses;
#endif
                var cpu=Process.GetCurrentProcess().TotalProcessorTime;
                watch.Start();measuring=true;
                var r=await Task.Run(()=>Bridge.Call("guest_exec",new{name,command="for i in 1 2 3 4 5 6; do input keyevent 187; sleep 0.62; input keyevent 3; sleep 0.62; done"},name));
                measuring=false;watch.Stop();
                cpu=Process.GetCurrentProcess().TotalProcessorTime-cpu;
#if !LEGACY
                rx=viewer.ReceivedFrames-rx;submitted=viewer.FrameNumber-submitted;
                replaced=viewer.ReplacedFrames-replaced;misses=viewer.LockMisses-misses;
#endif
                int guestAfter=await Task.Run(()=>LauncherFrames(name));
                if(error!=null||r.S("code")!="0"||stamps.Count<2)throw new Exception(error??"no observations "+r.S("stdout")+" count="+stamps.Count);
                double seconds=watch.Elapsed.TotalSeconds;
                var gaps=stamps.Skip(1).Select((t,i)=>t-stamps[i]).OrderBy(t=>t).ToArray();
                File.WriteAllText(args[2],new JavaScriptSerializer().Serialize(new{mode,rendering=profile.S("gpu"),window="WPF hidden",seconds,updates=stamps.Count,
                    launcher_frames=guestBefore<0||guestAfter<guestBefore?-1:guestAfter-guestBefore,
                    host_cpu_ms=Math.Round(cpu.TotalMilliseconds),
#if !LEGACY
                    received=rx,submitted,replaced,misses,surfaces=viewer.SurfaceCount,
                    received_fps=Math.Round(rx/seconds,2),submitted_fps=Math.Round(submitted/seconds,2),
#endif
                    updates_per_second=Math.Round(stamps.Count/seconds,2),p95_ms=Math.Round(gaps[(int)(0.95*(gaps.Length-1))],2),max_ms=Math.Round(gaps.Last(),2),metrics}));
                var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create((System.Windows.Media.Imaging.BitmapSource)img.Source));
                using(var stream=File.Create(Path.ChangeExtension(args[2],".png")))png.Save(stream);
                code=0;
            }catch(Exception ex){File.WriteAllText(args[2],ex.ToString());}
            finally{if(viewer!=null)viewer.Dispose();app.Shutdown(code);}
        };
        return app.Run(host);
    }
}
