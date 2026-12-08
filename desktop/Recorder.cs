using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Threading.Tasks;
using System.Text;

// An indexed, single-stream MJPEG AVI. Encode only guest pixels, never the
// host desktop, microphone, or anything outside the current viewer.
sealed class Recorder : IDisposable {
    public readonly int Rate;
    byte[] canvas,lastJpeg;
    BitmapSource sampledSource;
    long sampledNumber;
    const long Cap=512L*1024*1024;
    readonly BinaryWriter writer;
    readonly int width,height;
    readonly long movie;
    readonly List<int> lengths=new List<int>();
    readonly Stopwatch clock=Stopwatch.StartNew();
    Task pending;
    bool closed;
    volatile bool full;
    public string Target{get;private set;}
    public TimeSpan Elapsed{get{return clock.Elapsed;}}
    long Position{get{return writer.BaseStream.Position;}}
    void Tag(string word){writer.Write(Encoding.ASCII.GetBytes(word));}
    void Put(params int[] values){foreach(int i in values)writer.Write(i);}
    void Patch(long offset,int value){
        long end=Position;
        writer.BaseStream.Position=offset;writer.Write(value);writer.BaseStream.Position=end;
    }
    public Recorder(BitmapSource source,string path,int rate=12){
        Rate=rate==24||rate==30?rate:12;
        width=source.PixelWidth;height=source.PixelHeight;
        if(width<=0||height<=0||width*height>4096*2160)throw new InvalidOperationException("录制上限为 4096 × 2160 像素。");
        Target=path;
        writer=new BinaryWriter(new FileStream(path+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None));
        try{
            Tag("RIFF");Put(0);Tag("AVI ");
            Tag("LIST");Put(192);Tag("hdrl");Tag("avih");Put(56);
            Put(1000000/Rate,0,0,16,0,0,1,width*height*3,width,height,0,0,0,0);
            Tag("LIST");Put(116);Tag("strl");Tag("strh");Put(56);
            Tag("vids");Tag("MJPG");Put(0,0,0,1,Rate,0,0,width*height*3,-1,0,0,width|(height<<16));
            Tag("strf");Put(40,40,width,height,1|(24<<16));Tag("MJPG");Put(width*height*3,0,0,0,0);
            Tag("LIST");Put(0);movie=Position;Tag("movi");
            if(movie!=220)throw new InvalidDataException("AVI header");
            Sample(source);
        }catch{writer.Dispose();throw;}
    }
    // AVI has a single canvas. Fit each new aspect ratio on the encoder thread.
    BitmapSource Fit(BitmapSource shot){
        if(shot.PixelWidth==width&&shot.PixelHeight==height)return shot;
        double scale=Math.Min((double)width/shot.PixelWidth,(double)height/shot.PixelHeight);
        var scaled=new TransformedBitmap(shot,new ScaleTransform(scale,scale));
        var rgb=new FormatConvertedBitmap(scaled,PixelFormats.Bgr32,null,0);
        int w=rgb.PixelWidth,h=rgb.PixelHeight,stride=width*4;
        if(canvas==null)canvas=new byte[stride*(height+1)];
        else Array.Clear(canvas,0,canvas.Length);
        rgb.CopyPixels(new Int32Rect(0,0,w,h),canvas,stride,((height-h)/2*width+(width-w)/2)*4);
        return BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,canvas,stride);
    }
    // Only one compression in flight. Repeat the preceding JPEG over missed time
    // slots and reuse it on idle frames, including while the viewer reconnects.
    public bool Sample(BitmapSource source,long number=-1){
        if(source==null||full||clock.Elapsed.TotalMinutes>=10)return false;
        if(pending!=null&&!pending.IsCompleted)return true;
        if(pending!=null)pending.GetAwaiter().GetResult();
        int index=(int)(clock.ElapsedMilliseconds*Rate/1000);
        if(index<lengths.Count)return true;
        BitmapSource shot=null;
        if(number<0||number!=sampledNumber||source!=sampledSource){
            shot=source.CloneCurrentValue();shot.Freeze();
            sampledSource=source;sampledNumber=number;
        }
        pending=Task.Run(()=>{
            byte[] next=lastJpeg;
            if(shot!=null){
                var enc=new JpegBitmapEncoder{QualityLevel=83};
                enc.Frames.Add(BitmapFrame.Create(Fit(shot)));
                using(var ms=new MemoryStream()){enc.Save(ms);next=ms.ToArray();}
            }
            while(lengths.Count<=index&&!full){
                var jpeg=lengths.Count==index||lastJpeg==null?next:lastJpeg;
                if(Position+8+jpeg.Length+1+16*(lengths.Count+1)+8>Cap){full=true;break;}
                Tag("00dc");Put(jpeg.Length);writer.Write(jpeg);
                if((jpeg.Length&1)!=0)writer.Write((byte)0);
                lengths.Add(jpeg.Length);
            }
            lastJpeg=next;
        });
        return true;
    }
    public void Dispose(){
        if(closed)return;
        closed=true;
        try{
            if(pending!=null)pending.GetAwaiter().GetResult();
            if(lengths.Count==0)throw new InvalidDataException("没有录到可用画面。");
            Patch(movie-4,(int)(Position-movie));
            Tag("idx1");Put(16*lengths.Count);
            int offset=4;
            foreach(int n in lengths){Tag("00dc");Put(16,offset,n);offset+=8+n+(n&1);}
            Patch(48,lengths.Count);Patch(140,lengths.Count);Patch(4,(int)(Position-8));
            writer.Flush();
        }finally{writer.Dispose();}
        File.Move(Target+".partial",Target);
    }
}

partial class Shell {
    Recorder recording;
    Button recordButton;
    readonly DispatcherTimer sampleTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(75)};
    void ToggleRecord(){
        if(recording!=null){EndRecording();return;}
        if(screen==null||screen.Source==null||viewer==null||!viewer.HasFrame||!screen.IsEnabled){message.Text="画面就绪后即可录制。";return;}
        try{
            string dir=Path.Combine(RootPath,"recordings");
            Directory.CreateDirectory(dir);
            string file=active+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+".avi";
            recording=new Recorder((BitmapSource)screen.Source,Path.Combine(dir,file),prefs.RecordingRate);
            sampleTimer.Interval=TimeSpan.FromMilliseconds(800.0/recording.Rate);
            recordButton.Content=I("\uE71A",17,"#C93153");recordButton.ToolTip="停止录制  ·  F9";
            sampleTimer.Start();RecordTick();
        }catch(Exception e){Error(e);}
    }
    void RecordTick(){
        try{
            if(recording==null)return;
            if(full&&overlay!=null)overlay.BorderThickness=new Thickness(2);
            if(!recording.Sample(screen.Source as BitmapSource,viewer.FrameNumber)){EndRecording();return;}
            message.Text="●  录制中    "+recording.Elapsed.ToString(@"mm\:ss")+"    ·    "+recording.Rate+" fps    ·    F9 停止    ·    仅画面，最长 10 分钟或 512 MiB";
        }catch(Exception e){EndRecording();message.Text="录制中断    "+e.Message;}
    }
    void EndRecording(){
        if(recording==null)return;
        sampleTimer.Stop();if(overlay!=null)overlay.BorderThickness=new Thickness(0);
        var r=recording;recording=null;
        recordButton.Content=I("\uE714",17,Purple);recordButton.ToolTip="录制画面  ·  F9";
        try{r.Dispose();message.Text="录制已保存    "+Path.GetFileName(r.Target);}
        catch(Exception e){message.Text="录制未完成    "+e.Message;}
    }
}
