using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Dedicated test guest only. Its probe reports what Android actually delivered.
static class PointerCheck {
    const string Name="bench";
    static string Guest(string command){
        var r=Bridge.Call("guest_exec",new{name=Name,command},Name);
        if(r.S("code")!="0")throw new Exception(r.S("stdout"));
        return r.S("stdout");
    }
    static void Check(bool ok,string what){if(!ok)throw new Exception(what);}
    static Point Target(double u,double v,Image view,int w,int h,int fw,int fh){
        double fit=Math.Min(fw/(double)w,fh/(double)h);
        double x=Math.Floor(w*fit),y=Math.Floor(h*fit);
        double scale=Math.Min(view.ActualWidth/fw,view.ActualHeight/fh);
        return new Point((view.ActualWidth-fw*scale)/2+(Math.Floor((fw-x)/2)+u*x)*scale,
                         (view.ActualHeight-fh*scale)/2+(Math.Floor((fh-y)/2)+v*y)*scale);
    }
    static async Task Run(Image img,Window host,string mode,string preset,int w,int h,bool gpu,string path){
        await Task.Run(()=>{
            Bridge.Call("android_display",new{name=Name,preset},Name);
            Guest("am start -n org.violet.probe/.MainActivity >/dev/null 2>&1; sleep 0.6; dumpsys window | grep mCurrentFocus | grep -q org.violet.probe");
        });
        host.Width=mode=="compact"?801:1136;host.Height=mode=="compact"?729:664;
        string failure=null;img.Source=null;
        using(var viewer=new Viewer(img,Name,s=>failure=s,false,0,s=>{},gpu,mode=="demand",mode=="compact",!gpu&&mode!="rfb")){
            for(int j=0;j<160&&img.Source==null&&failure==null;j++)await Task.Delay(50);
            await Task.Delay(650);
            Check(img.Source!=null&&failure==null,failure??"no display");
            var src=(BitmapSource)img.Source;int fw=src.PixelWidth,fh=src.PixelHeight;
            if(mode!="rfb"&&mode!="demand"){
                int ex=mode=="compact"?(preset=="phone"?540:960):preset=="phone"?720:1280;
                int ey=mode=="compact"?(preset=="phone"?960:preset=="desktop"?540:600):preset=="phone"?1280:preset=="desktop"?720:800;
                Check(fw==ex&&fh==ey,"unexpected stream dimensions "+fw+"x"+fh);
            }
            Check(img.ActualHeight>0&&img.ActualWidth>0,"empty viewport");
            Func<double,double,Point> pos=(x,y)=>Target(x,y,img,w,h,fw,fh);
            string marker="start"+Guid.NewGuid().ToString("N");
            await Task.Run(()=>Guest("log -t VioletPointer "+marker));
            double[] xx={.13,.87,.5,.13,.87},yy={.17,.17,.5,.83,.83};
            for(int k=0;k<xx.Length;k++){
                var point=pos(xx[k],yy[k]);
                Check(viewer.PointerAt(point,1,false),"down");
                Check(viewer.PointerAt(point,0,true),"up");
                await Task.Delay(65);
                if(k==2){host.Width=985;host.Height=752;await Task.Delay(120);}
            }
            var center=pos(.5,.5);
            viewer.PointerAt(center,1,false);viewer.PointerAt(pos(.64,.58),1,true);viewer.PointerAt(pos(.68,.64),0,true);
            await Task.Delay(80);
            viewer.PointerAt(center,8,false);viewer.PointerAt(center,0,false);
            await Task.Delay(80);
            if(Math.Abs((double)fw/fh-(double)w/h)>.01){
                Point bar=fw*(double)h>fh*(double)w?new Point(img.ActualWidth*.03,img.ActualHeight*.5):new Point(img.ActualWidth*.5,img.ActualHeight*.01);
                viewer.PointerAt(bar,1,false);viewer.PointerAt(center,1,true);viewer.PointerAt(center,0,true);
            }
            await Task.Delay(260);
            string log=await Task.Run(()=>Guest("logcat -s VioletPointer -d | sed -n '/"+marker+"/,$p' | grep 'action=ACTION_'  | cut -c 1-200 | tail -52"));
            File.WriteAllText(Path.Combine(path,mode+"-"+preset+".txt"),log);
            var matches=Regex.Matches(log,@"action=ACTION_DOWN,.*?x\[0\]=([0-9.]+), y\[0\]=([0-9.]+)");
            Check(matches.Count==6,"unexpected DOWN count "+matches.Count+" "+mode+"/"+preset);
            double max=0;
            for(int k=0;k<5;k++){
                double x=double.Parse(matches[k].Groups[1].Value,CultureInfo.InvariantCulture);
                double y=double.Parse(matches[k].Groups[2].Value,CultureInfo.InvariantCulture);
                max=Math.Max(max,Math.Max(Math.Abs(x-xx[k]*w),Math.Abs(y-yy[k]*h)));
            }
            Check(max<=1.1,"offset "+max+" "+mode+"/"+preset);
            Check(log.Contains("ACTION_MOVE,")&&log.Contains("ACTION_SCROLL,")&&Regex.Matches(log,"ACTION_UP,").Count==6,"drag, scroll or release missing");
            Check(failure==null,failure);
            File.AppendAllText(Path.Combine(path,"result.txt"),string.Format(CultureInfo.InvariantCulture,"{0} {1} {2}x{3} -> {4}x{5}: 5 points, max error {6:0.###} px, drag, release, scroll OK\n",mode,preset,fw,fh,w,h,max));
        }
        await Task.Delay(230);
    }
    static async Task SwitchLive(Window host,bool gpu,string path){
        Viewer viewer=null;
        string failure=null;
        try{
            foreach(string preset in new[]{"tablet","phone","desktop","tablet"}){
                await Task.Run(()=>Bridge.Call("android_display",new{name=Name,preset},Name));
                if(viewer!=null)viewer.Dispose();
                var img=new Image{Stretch=Stretch.Uniform};
                host.Content=img;
                viewer=new Viewer(img,Name,s=>failure=s,false,0,s=>{},gpu,false,false,!gpu);
                for(int n=0;n<100&&img.Source==null&&failure==null;n++)await Task.Delay(50);
                await Task.Delay(750);
                Check(failure==null&&img.Source!=null,failure??"no frame after live switch");
                int w=preset=="phone"?720:preset=="desktop"?1600:1280;
                int h=preset=="phone"?1280:preset=="desktop"?900:800;
                var src=(BitmapSource)img.Source;
                var bytes=new byte[src.PixelWidth*src.PixelHeight*3];
                src.CopyPixels(bytes,src.PixelWidth*3,0);
                int row=src.PixelHeight/2*src.PixelWidth*3;
                int x=0;
                while(x<src.PixelWidth&&bytes[row+x*3]==0&&bytes[row+x*3+1]==0&&bytes[row+x*3+2]==0)x++;
                Check(src.PixelWidth==(preset=="phone"?720:1280)&&src.PixelHeight==(preset=="phone"?1280:preset=="desktop"?720:800),"stale resolution after "+preset);
                Check(x<=1,"stale projection after "+preset+" left="+x);
                var pt=Target(.75,.65,img,w,h,src.PixelWidth,src.PixelHeight);
                string marker="switch"+Guid.NewGuid().ToString("N");
                await Task.Run(()=>Guest("log -t VioletPointer "+marker));
                Check(viewer.PointerAt(pt,1,false)&&viewer.PointerAt(pt,0,true),"viewer not ready");
                await Task.Delay(225);
                string log=await Task.Run(()=>Guest("logcat -s VioletPointer -d | sed -n '/"+marker+"/,$p' | grep 'action=ACTION_DOWN,' | tail -1"));
                var m=Regex.Match(log,@"x\[0\]=([0-9.]+), y\[0\]=([0-9.]+)");
                Check(m.Success,"missing live click "+preset);
                double dx=Math.Abs(double.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture)-w*.75);
                double dy=Math.Abs(double.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture)-h*.65);
                Check(dx<=1.1&&dy<=1.1,"live switch drift "+preset);
                File.AppendAllText(Path.Combine(path,"result.txt"),"Live "+preset+" frame + click OK\n");
            }
        }finally{if(viewer!=null)viewer.Dispose();}
    }
    [STAThread]static int Main(string[] args){
        var app=new Application();
        var img=new Image{Stretch=Stretch.Uniform};
        var host=new Window{Content=img,Opacity=0,ShowInTaskbar=false,ShowActivated=false,Width=1136,Height=664};
        host.Loaded+=async (s,e)=>{
            try{
                var profile=Bridge.Call("inventory").Obj("instances").Obj(Name);
                Check(profile!=null&&profile.Obj("run")!=null,"test VM required");
                bool gpu=profile.S("gpu")=="True";
                string mode=gpu?"stream":profile.S("iso").Contains("Bliss")?"direct":"rfb";
                if(mode!="rfb")await SwitchLive(host,gpu,args[0]);
                host.Content=img;
                await Run(img,host,mode,"tablet",1280,800,gpu,args[0]);
                await Run(img,host,mode,"phone",720,1280,gpu,args[0]);
                await Run(img,host,mode,"desktop",1600,900,gpu,args[0]);
                if(gpu||mode=="direct")await Run(img,host,"compact","phone",720,1280,gpu,args[0]);
                if(mode!="rfb")await Run(img,host,"compact","desktop",1600,900,gpu,args[0]);
                if(mode!="rfb")await Run(img,host,"compact","tablet",1280,800,gpu,args[0]);
                if(gpu)await Run(img,host,"demand","phone",720,1280,true,args[0]);
                if(mode=="direct")await Run(img,host,"rfb","phone",720,1280,false,args[0]);
                if(mode!="rfb")await Run(img,host,mode,"native",1280,800,gpu,args[0]);
                app.Shutdown(0);
            }catch(Exception ex){File.AppendAllText(Path.Combine(args[0],"result.txt"),ex.ToString());app.Shutdown(1);}
        };
        return app.Run(host);
    }
}
