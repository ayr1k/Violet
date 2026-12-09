using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text;
using System.Collections.Generic;

// RFB 3.8 over an instance-scoped Windows AF_UNIX stream. No TCP listener.
sealed partial class Viewer : IDisposable {
    readonly Process pipe,mouse;
    readonly Stream pointer;
    readonly Stream input,output;
    readonly Image surface;
    readonly Action<string> fault;
    readonly object gate=new object();
    volatile bool disposed, ready;
    WriteableBitmap bitmap;
    readonly HashSet<uint> keys=new HashSet<uint>();
    volatile int w,h;
    readonly int bpp,limit;
    readonly bool gpu,compact,balanced,hextile;
    readonly string labelPrefix;
    // WPF can retain several outstanding bitmap locks, especially when occluded.
    // Extra surfaces are allocated on contention only. There is still one waiting
    // frame, and only bounded continuous Android streams get the larger pool.
    readonly List<WriteableBitmap> surfaces=new List<WriteableBitmap>(8);
    int SurfaceLimit{get{return (long)w*h>4000000?2:bpp==3&&(long)w*h<=1280*800?8:4;}}
    internal int SurfaceCount{get{return surfaces.Count;}}
    byte[] previous;
    long received,replaced;
    public long ReceivedFrames{get{return Interlocked.Read(ref received);}}
    public long ReplacedFrames{get{return Interlocked.Read(ref replaced);}}
    public long LockMisses{get;private set;}
    public long FrameNumber{get;private set;}
    // Queue a single newest complete frame. A busy compositor must not stall the pipe.
    readonly object frameGate=new object();
    readonly Stack<byte[]> free=new Stack<byte[]>();
    byte[] waiting;
    bool pending;
    long nextPresentation;
    System.Windows.Threading.DispatcherTimer retry;
    readonly Action firstFrame;
    public bool HasFrame{get{return ready&&!disposed;}}
    void RetryPresentation(int ms){
        if(retry==null){
            retry=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background);
            retry.Tick+=(s,e)=>{retry.Stop();PresentNewest();};
        }
        retry.Interval=TimeSpan.FromMilliseconds(Math.Max(1,ms));retry.Start();
    }
    void QueueFrame(byte[] data){
        lock(frameGate){
            if(disposed)return;
            if(waiting!=null){free.Push(waiting);Interlocked.Increment(ref replaced);}
            waiting=data;
            if(pending)return;
            pending=true;
        }
        surface.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render,new Action(PresentNewest));
    }
    void PresentNewest(){
        if(disposed)return;
        long now=clock.ElapsedTicks;
        if(limit>0&&now<nextPresentation){
            RetryPresentation((int)Math.Ceiling((nextPresentation-now)*1000.0/Stopwatch.Frequency));
            return;
        }
        byte[] data;
        lock(frameGate){data=waiting;waiting=null;}
        if(disposed||data==null)return;
        bool rendered;
        try{rendered=Present(data);}
        catch(Exception ex){fault(ex.Message);Dispose();return;}
        if(rendered&&limit>0){
            long period=Stopwatch.Frequency/limit;
            nextPresentation=Math.Max(now,nextPresentation+period);
            if(nextPresentation==now)nextPresentation+=period;
        }
        lock(frameGate){
            if(!rendered&&waiting==null)waiting=data;
            else{
                if(!rendered)Interlocked.Increment(ref replaced);
                free.Push(data);
            }
            pending=waiting!=null;
            if(!pending)return;
        }
        // A final frame must survive even if the producer stops. Yield to input.
        if(rendered){
            surface.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(PresentNewest));return;
        }
        RetryPresentation(4);
    }
    WriteableBitmap NewSurface(){
        var b=new WriteableBitmap(w,h,96,96,bpp==2?PixelFormats.Bgr565:bpp==3?PixelFormats.Rgb24:PixelFormats.Bgr32,null);
        surfaces.Add(b);return b;
    }
    bool Present(byte[] data){
        // WPF may hold the previous surface for an entire compositor cycle, notably
        // when a window is occluded. Never wait on that lock with the UI thread.
        WriteableBitmap next=null;
        var immediate=new Duration(TimeSpan.Zero);
        foreach(var candidate in surfaces){
            if(candidate.TryLock(immediate)){next=candidate;break;}
        }
        if(next==null&&surfaces.Count<SurfaceLimit){next=NewSurface();next.Lock();}
        if(next==null){
            LockMisses++;
            if(bpp==3||!gpu)return false; // Retry without blocking the dispatcher.
            next=bitmap;next.Lock();
        }
        try{next.WritePixels(new Int32Rect(0,0,w,h),data,w*bpp,0);}
        finally{next.Unlock();}
        if(bitmap!=next){bitmap=next;surface.Source=next;}
        if(!ready){
            ready=true;
            interval=clock.ElapsedMilliseconds;
            stats.Start();
            if(firstFrame!=null)firstFrame();
        }
        FrameNumber++;return true;
    }
    // Accumulate complete RFB deltas in a bounded shadow buffer. Never throw away
    // a region when the UI falls behind. Only the presentation is coalesced.
    readonly object regionGate=new object();
    readonly List<Int32Rect> dirty=new List<Int32Rect>(64);
    bool regionPending,fullUpload;
    int dirtyBytes;
    System.Windows.Threading.DispatcherTimer regionRetry;
    void ApplyRegions(){
        lock(regionGate){
            if(tiles.Count==1&&tiles[0].Area.Width==w&&tiles[0].Area.Height==h){
                var old=previous;
                previous=pixels;pixels=old;
                fullUpload=true;dirty.Clear();
            }else{
                foreach(var t in tiles){
                    var a=t.Area;int stride=a.Width*bpp;
                    if(a.Width==w)Buffer.BlockCopy(pixels,t.Offset,previous,a.Y*stride,a.Height*stride);
                    else for(int y=0;y<a.Height;y++)
                        Buffer.BlockCopy(pixels,t.Offset+y*stride,previous,((a.Y+y)*w+a.X)*bpp,stride);
                    if(fullUpload)continue;
                    dirtyBytes+=a.Height*stride;
                    if(dirty.Count>=64||dirtyBytes>=w*h*bpp/2){fullUpload=true;dirty.Clear();}
                    else dirty.Add(a);
                }
            }
            if(regionPending){Interlocked.Increment(ref replaced);return;}
            regionPending=true;
        }
        if(surface.Dispatcher.CheckAccess())SubmitRegions();
        else surface.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(SubmitRegions));
    }
    void SubmitRegions(){
        if(disposed)return;
        try{
            lock(regionGate){
                if(!regionPending)return;
                if(!fullUpload&&bitmap!=null&&bitmap.TryLock(new Duration(TimeSpan.Zero))){
                    try{
                        foreach(var a in dirty)
                            bitmap.WritePixels(a,previous,w*bpp,(a.Y*w+a.X)*bpp);
                    }finally{bitmap.Unlock();}
                    FrameNumber++;
                }else if(!Present(previous)){
                    if(regionRetry==null){
                        regionRetry=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background){
                            Interval=TimeSpan.FromMilliseconds(4)};
                        regionRetry.Tick+=(s,e)=>{regionRetry.Stop();SubmitRegions();};
                    }
                    regionRetry.Start();return;
                }
                dirty.Clear();dirtyBytes=0;fullUpload=regionPending=false;
            }
        }catch(Exception ex){fault(ex.Message);}
    }
    readonly Action<string> report;
    readonly Stopwatch clock=Stopwatch.StartNew();
    struct Tile { public Int32Rect Area; public int Offset; }
    readonly List<Tile> tiles=new List<Tile>();
    byte[] pixels=new byte[0];
    int used;
    readonly System.Windows.Threading.DispatcherTimer stats=new System.Windows.Threading.DispatcherTimer(
        System.Windows.Threading.DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(1)};
    long interval,traffic,lastReceived,lastShown,lastReplaced,lastMisses;
    public string PerformanceText{get;private set;}
    void SampleRates(object sender,EventArgs e){
        if(disposed)return;
        long now=clock.ElapsedMilliseconds;
        double seconds=Math.Max(1,now-interval)/1000.0;
        long arrived=ReceivedFrames,merged=ReplacedFrames;
        double rx=(arrived-lastReceived)/seconds,fps=(FrameNumber-lastShown)/seconds;
        double mib=Interlocked.Exchange(ref traffic,0)/(1048576.0*seconds);
        string mode=bpp==3?(compact?"流畅":balanced?"均衡":"连续"):gpu?"按需":"RFB";
        string title=labelPrefix+mode+"   ·   "+w+" × "+h+"   ·   "+(bpp*8)+" 位";
        PerformanceText=title+string.Format("\n接收 {0:0.#}   ·   提交 {1:0.#} 帧/秒\n{2:0.0} MiB/s   ·   替换 {3} 帧   ·   等待 {4} 次",
            rx,fps,mib,merged-lastReplaced,LockMisses-lastMisses);
        interval=now;lastReceived=arrived;lastShown=FrameNumber;lastReplaced=merged;lastMisses=LockMisses;
        report(title+string.Format("   ·   {0:0.#} 帧/秒   ·   {1:0.0} MiB/s",fps,mib));
    }
    readonly object pointerLock=new object();
    readonly LinkedList<byte[]> moves=new LinkedList<byte[]>();
    bool closing;
    void FlushPixels(){
        if(used==0)return;
        Interlocked.Increment(ref received);
        if(gpu)UI(()=>Present(pixels));
        else ApplyRegions();
        tiles.Clear();used=0;
    }
    readonly RfbHextile hextileDecoder=new RfbHextile();
    void Paint(int x,int y,int a,int b,bool tiled=false){
        int n=checked(a*b*bpp);
        if(n>pixels.Length-used){
            FlushPixels();
            if(n>pixels.Length)pixels=new byte[Math.Max(n,256*1024)];
        }
        int wire=n;
        if(tiled)wire=hextileDecoder.Read(input,pixels,used,a,b,bpp);
        else ReadInto(pixels,used,n);
        tiles.Add(new Tile{Area=new Int32Rect(x,y,a,b),Offset=used});
        used+=n;Interlocked.Add(ref traffic,wire);
        if(tiles.Count==512)FlushPixels();
    }
    byte buttons;
    readonly HashSet<MouseButton> mappedMouse=new HashSet<MouseButton>();
    readonly HashSet<Key> mappedKeys=new HashSet<Key>();
    KeyDriver bindings;
    internal void Bind(KeyProfile profile,int width,int height){
        ReleaseInput();bindings=profile==null?null:new KeyDriver(profile,width,height,SendPointer);
    }
    internal void ReleaseInput(){
        clipboardEpoch++;
        clipboardKeys.Clear();
        lock(pointerLock){
            capturedClipboardKeys.Clear();
            if(capturedKeys.Release(moves))Monitor.Pulse(pointerLock);
        }
        if(bindings!=null)bindings.Cancel();
        mappedMouse.Clear();mappedKeys.Clear();
        foreach(var k in keys)SendKey(k,false);
        keys.Clear();
        if(buttons!=0){buttons=0;SendPointer(0,lastX,lastY);}
        if(surface.IsMouseCaptured)surface.ReleaseMouseCapture();
    }
    internal bool BindKey(Key key,bool down,bool repeat){
        if(!down&&mappedKeys.Remove(key)){
            if(bindings!=null)bindings.Input(key.ToString(),false);
            return true;
        }
        if(!down||!HasFrame||bindings==null)return false;
        if(repeat)return mappedKeys.Contains(key);
        if(!bindings.Input(key.ToString(),true))return false;
        mappedKeys.Add(key);return true;
    }
    internal bool BindMouse(MouseButton button,bool down){
        if(!down&&!mappedMouse.Remove(button))return false;
        if(bindings==null||!HasFrame||!bindings.Input("Mouse"+button,down))return false;
        if(down)mappedMouse.Add(button);
        return true;
    }
    public Viewer(Image view,string name,Action<string> fail,bool light,int fps,Action<string> metrics,bool virgl,bool demand,bool compactMode=false,bool direct=false,Action onFirstFrame=null,Func<string,string> exchangeClipboard=null,bool androidClipboard=false,Action<string> clipboardStatus=null,bool balancedMode=false,bool tiledRfb=true) {
        this.exchangeClipboard=exchangeClipboard;
        this.androidClipboard=androidClipboard;
        this.clipboardStatus=clipboardStatus;
        firstFrame=onFirstFrame;
        stats.Tick+=SampleRates;
        gpu=virgl||direct;
        compact=compactMode&&!demand&&!light;
        balanced=balancedMode&&!compact&&!demand&&!light;
        hextile=tiledRfb;
        labelPrefix=virgl?"VirGL   ·   ":direct?"Android   ·   ":"";
        bpp=light?2:gpu&&!demand?3:4;limit=fps;report=metrics;
        surface=view; fault=fail;
        pipe=Bridge.Start((direct&&!virgl?"compositor ":"viewer ")+name);
        mouse=Bridge.Start("pointer "+name);pointer=mouse.StandardInput.BaseStream;
        // Avoid a pipe syscall per field of the RFB rectangle headers.
        input=gpu?pipe.StandardOutput.BaseStream:new BufferedStream(pipe.StandardOutput.BaseStream,65536);
        output=pipe.StandardInput.BaseStream;
        surface.Focusable=true;
        surface.MouseDown+=(s,e)=>{
            if(BindMouse(e.ChangedButton,true)){
                surface.Focus();if(!surface.CaptureMouse())BindMouse(e.ChangedButton,false);
                e.Handled=true;return;
            }
            byte mask=(byte)(e.ChangedButton==MouseButton.Right?4:1);
            if(!PointerAt(e.GetPosition(surface),mask,false))return;
            surface.Focus();buttons=mask;
            if(!surface.CaptureMouse()){buttons=0;SendPointer(0,lastX,lastY);}
        };
        surface.MouseMove+=(s,e)=>Pointer(e,buttons);
        surface.LostMouseCapture+=(s,e)=>{
            foreach(var b in new List<MouseButton>(mappedMouse))BindMouse(b,false);
            if(buttons!=0){buttons=0;Pointer(e,0);}
        };
        surface.MouseUp+=(s,e)=>{
            if(BindMouse(e.ChangedButton,false))e.Handled=true;
            else{buttons=0;Pointer(e,0);}
            if(mappedMouse.Count==0&&buttons==0)surface.ReleaseMouseCapture();
        };
        surface.MouseWheel+=(s,e)=>{Pointer(e,(byte)(buttons|(e.Delta>0?8:16)));Pointer(e,buttons);e.Handled=true;};
        surface.PreviewKeyDown+=(s,e)=>KeyEvent(e,true);
        surface.PreviewKeyUp+=(s,e)=>KeyEvent(e,false);
        surface.LostKeyboardFocus+=(s,e)=>ReleaseInput();
        new Thread(PointerLoop){IsBackground=true,Name="Violet pointer"}.Start();
        new Thread(ReadLoop){IsBackground=true,Name="Violet display"}.Start();
    }
    byte[] Read(int n) {
        if(n<0||n>67108864)throw new InvalidDataException("Display packet too large");
        var b=new byte[n];
        ReadInto(b,0,n);
        return b;
    }
    void ReadInto(byte[] b,int offset,int n){
        for(int pos=0;pos<n;){
            int count=input.Read(b,offset+pos,n-pos);
            if(count==0) throw new EndOfStreamException("实例已断开");
            pos+=count;
        }
    }
    int U8(){int v=input.ReadByte(); if(v<0)throw new EndOfStreamException("实例已断开"); return v;}
    int U16(){return U8()*256+U8();}
    int I32(){return (U16()<<16)|U16();}
    void Send(params byte[] b) {
        lock(gate){
            if(disposed)return;
            try {output.Write(b,0,b.Length);output.Flush();}
            catch(IOException){if(!ready&&!disposed)throw;}
        }
    }
    void UI(Action a){if(!disposed)surface.Dispatcher.Invoke(new Action(()=>{if(!disposed)a();}));}
    void Size(int x,int y) {
        if(x<1||y<1||x>8192||y>8192||x*y>16777216)throw new InvalidDataException("Unsupported resolution");
        FlushPixels();
        SendPointer(130,x,y);
        var shadow=gpu?null:new byte[checked(x*y*bpp)];
        UI(()=>{
            if(regionRetry!=null)regionRetry.Stop();
            lock(regionGate){
                dirty.Clear();dirtyBytes=0;fullUpload=regionPending=false;
                previous=shadow;w=x;h=y;surfaces.Clear();bitmap=null;
            }
        });
    }
    void ReadAndroid(){
        UI(()=>report(labelPrefix+"正在等待 Android 桌面就绪，首次启动可能需要几分钟…"));
        if(bpp==3){
            Send((byte)(compact?7:balanced?8:6));
            var bounds=Read(8);
            Size(BitConverter.ToInt32(bounds,0),BitConverter.ToInt32(bounds,4));
            if(disposed)return;
            int size=checked(w*h*3);
            UI(()=>report(labelPrefix+w+" × "+h+"   ·   RGB24   ·   连续显示"));
            while(!disposed){
                byte[] frame;
                lock(frameGate){frame=free.Count>0?free.Pop():null;}
                if(frame==null)frame=new byte[size];
                ReadInto(frame,0,size);
                Interlocked.Add(ref traffic,size);
                // Throttle presentation, never ingestion. The last frame of a short
                // interaction must still reach the screen if the guest goes idle.
                Interlocked.Increment(ref received);
                QueueFrame(frame);
            }
            return;
        }
        while(!disposed){
            long start=clock.ElapsedTicks;
            Send((byte)bpp);
            var header=Read(8);
            int width=BitConverter.ToInt32(header,0),height=BitConverter.ToInt32(header,4);
            if(width!=w||height!=h)Size(width,height);
            if(disposed)return;
            Paint(0,0,width,height);
            FlushPixels();
            ThrottleRequest(start);
        }
    }
    void ThrottleRequest(long start){
        if(limit==0)return;
        int wait=(int)Math.Ceiling(1000.0/limit-1000.0*(clock.ElapsedTicks-start)/Stopwatch.Frequency);
        if(wait>0)Thread.Sleep(wait);
    }
    void ReadLoop() {
        try {
            if(gpu){ReadAndroid();return;}
            string version=Encoding.ASCII.GetString(Read(12));
            if(version!="RFB 003.008\n")throw new InvalidDataException("需要 RFB 3.8");
            Send(Encoding.ASCII.GetBytes(version));
            if(Array.IndexOf(Read(U8()),(byte)1)<0)throw new InvalidDataException("本地显示握手失败");
            Send(1);if(I32()!=0)throw new InvalidDataException("显示连接被拒绝");
            Send(1);Size(U16(),U16());Read(16);Read(I32());
            if(bpp==2)Send(0,0,0,0,16,16,0,1,0,31,0,63,0,31,11,5,0,0,0,0);
            else Send(0,0,0,0,32,24,0,1,0,255,0,255,0,255,16,8,0,0,0,0);
            // Prefer Hextile. Always support Raw and the DesktopSize pseudo-encoding.
            if(hextile)Send(2,0,0,3,0,0,0,5,0,0,0,0,255,255,255,33);
            else Send(2,0,0,2,0,0,0,0,255,255,255,33);
            bool incremental=false;
            while(!disposed) {
                long start=clock.ElapsedTicks;
                Send(3,(byte)(incremental?1:0),0,0,0,0,(byte)(w>>8),(byte)w,(byte)(h>>8),(byte)h);
                incremental=true;
                int type=U8();
                while(type!=0) {
                    if(type==3){Read(3);Read(I32());}
                    else if(type!=2)throw new InvalidDataException("Unsupported RFB message "+type);
                    type=U8();
                }
                U8();int count=U16();
                for(int j=0;j<count;j++) {
                    int x=U16(),y=U16(),a=U16(),b=U16(),enc=I32();
                    if(enc==-223){Size(a,b);incremental=false;continue;}
                    if((enc!=0&&(enc!=5||!hextile))||x+a>w||y+b>h)throw new InvalidDataException("Invalid display rectangle");
                    if(a*b==0)continue;
                    Paint(x,y,a,b,enc==5);
                }
                FlushPixels();
                ThrottleRequest(start);
            }
        } catch(Exception e) {if(!disposed)surface.Dispatcher.BeginInvoke(new Action(()=>{if(!disposed)fault(e.Message);}));}
    }
    internal static bool MapPoint(Point p,double width,double height,int pixelsWide,int pixelsHigh,bool captured,out int x,out int y){
        x=y=0;
        if(width<1||height<1||pixelsWide<1||pixelsHigh<1)return false;
        double scale=Math.Min(width/pixelsWide,height/pixelsHigh);
        double u=(p.X-width/2)/(pixelsWide*scale)+0.5;
        double v=(p.Y-height/2)/(pixelsHigh*scale)+0.5;
        if(!captured&&(u<0||v<0||u>=1||v>=1))return false;
        x=(int)Math.Round(Math.Max(0,Math.Min(1,u))*32767);
        y=(int)Math.Round(Math.Max(0,Math.Min(1,v))*32767);
        return true;
    }
    int lastX,lastY;
    void Pointer(MouseEventArgs e,byte mask){
        PointerAt(e.GetPosition(surface),mask,surface.IsMouseCaptured);
    }
    internal bool PointerAt(Point p,byte mask,bool captured){
        if(!ready||disposed)return false;
        int x,y;
        if(!MapPoint(p,surface.ActualWidth,surface.ActualHeight,w,h,captured,out x,out y))return false;
        lastX=x;lastY=y;
        if(bindings!=null&&bindings.Direct(mask,x,y,w,h))return true;
        SendPointer(mask,x,y);
        return true;
    }
    byte queuedButtons;
    byte[] lastMotion;
    void SendPointer(byte mask,int x,int y){
        lock(pointerLock){
            if(closing)return;
            // Coalesce motion only. Keep every button and wheel transition in order.
            var b=new byte[]{mask,(byte)(x>>8),(byte)x,(byte)(y>>8),(byte)y};
            bool motion=(mask<8&&mask==queuedButtons)||(mask>=160&&mask<=169);
            if(lastMotion!=null&&lastMotion[0]!=mask)lastMotion=null;
            if(motion&&moves.Last!=null&&moves.Last.Value==lastMotion)moves.Last.Value=b;
            else moves.AddLast(b);
            lastMotion=motion?b:null;
            if(mask<128)queuedButtons=(byte)(mask&5);
            Monitor.Pulse(pointerLock);
        }
    }
    void PointerLoop(){
        try{
            while(true){
                byte[] b;
                lock(pointerLock){
                    while(moves.Count==0&&!closing)Monitor.Wait(pointerLock);
                    if(moves.Count==0)return;
                    b=moves.First.Value;moves.RemoveFirst();
                }
                pointer.Write(b,0,b.Length);pointer.Flush();
            }
        }catch(IOException){
            if(!disposed)surface.Dispatcher.BeginInvoke(new Action(()=>{if(!disposed)fault("指针连接中断，请重新连接。");}));
        }finally{
            lock(pointerLock){closing=true;moves.Clear();}
            try{pointer.Close();}catch(IOException){}
            mouse.Dispose();
        }
    }
    static uint Symbol(Key k){
        if(k>=Key.A&&k<=Key.Z)return (uint)(97+k-Key.A);
        if(k>=Key.D0&&k<=Key.D9)return (uint)(48+k-Key.D0);
        if(k>=Key.F1&&k<=Key.F12)return (uint)(0xffbe+k-Key.F1);
        switch(k) {
            case Key.Enter:return 0xff0d;case Key.Tab:return 0xff09;case Key.Back:return 0xff08;
            case Key.Space:return 32;case Key.Escape:return 0xff1b;case Key.Delete:return 0xffff;
            case Key.Home:return 0xff50;case Key.End:return 0xff57;
            case Key.Left:return 0xff51;case Key.Up:return 0xff52;case Key.Right:return 0xff53;case Key.Down:return 0xff54;
            case Key.LeftShift:case Key.RightShift:return 0xffe1;
            case Key.LeftCtrl:case Key.RightCtrl:return 0xffe3;
            case Key.LeftAlt:case Key.RightAlt:return 0xffe9;
            case Key.OemMinus:return 45;case Key.OemPlus:return 61;case Key.OemQuestion:return 47;
            case Key.OemPeriod:return 46;case Key.OemComma:return 44;case Key.OemSemicolon:return 59;
            case Key.OemQuotes:return 39;case Key.OemTilde:return 96;case Key.OemPipe:return 92;
            case Key.OemOpenBrackets:return 91;case Key.OemCloseBrackets:return 93;default:return 0;
        }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint MapVirtualKey(uint code,uint kind);
    static uint Scan(Key k){
        uint scan=MapVirtualKey((uint)KeyInterop.VirtualKeyFromKey(k),4);
        return (scan&127)|((scan&0xff00)==0xe000?128u:0u);
    }
    // Both RFB and compositor displays have a separate QMP input channel.
    // Use physical scan codes here so left/right modifiers and Win survive.
    readonly CapturedKeys capturedKeys=new CapturedKeys();
    internal void CapturedScan(byte scan,bool down){
        lock(pointerLock){
            if(closing||disposed||!ready||scan==0)return;
            if(CapturedClipboardKey(scan,down))return;
            if(capturedKeys.Queue(moves,scan,down))Monitor.Pulse(pointerLock);
        }
    }
    void SendKey(uint k,bool down){
        if(!ready)return;
        if(!gpu){Send(4,(byte)(down?1:0),0,0,0,0,(byte)(k>>8),(byte)k);return;}
        lock(pointerLock){
            if(closing)return;
            moves.AddLast(new byte[]{(byte)(down?129:128),(byte)k,0,0,0});
            Monitor.Pulse(pointerLock);
        }
    }
    void KeyEvent(KeyEventArgs e,bool down){
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        if(BindKey(key,down,e.IsRepeat)){e.Handled=true;return;}
        if(ClipboardKey(key,down,e.IsRepeat)){e.Handled=true;return;}
        uint k=gpu?Scan(key):Symbol(key);
        if(k==0)return;
        if(down)keys.Add(k);else if(!keys.Remove(k))return;
        SendKey(k,down);e.Handled=true;
    }
    public void Dispose(){
        if(disposed)return;
        ReleaseInput();
        disposed=true;
        stats.Stop();stats.Tick-=SampleRates;
        if(retry!=null)retry.Stop();
        if(regionRetry!=null)regionRetry.Stop();
        lock(pointerLock){closing=true;Monitor.Pulse(pointerLock);}
        try{output.Close();}catch(IOException){}
        if(!pipe.HasExited)try{pipe.Kill();}catch(InvalidOperationException){}
        pipe.Dispose();
    }
}
