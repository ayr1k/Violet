using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

sealed partial class Media {
    sealed class TransferMeter {
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly string label;
        readonly Action<string> show;
        long tick=-500,bytes;
        double rate;
        public TransferMeter(string title,Action<string> progress){label=title;show=progress;}
        public void Report(long n,long total){
            long now=clock.ElapsedMilliseconds;
            if(n<bytes){tick=now-500;bytes=0;rate=0;}
            if(now-tick<350&&n!=total)return;
            double sample=(n-bytes)*1000.0/Math.Max(1,now-tick);
            rate=rate==0?sample:rate*.65+sample*.35;
            tick=now;bytes=n;
            show(label+(total>0?"  "+(100*n/total)+"%":"")+"  ·  "+(n/1048576)+" MiB  ·  "+
                (rate>=1048576?(rate/1048576).ToString("0.0")+" MiB/s":(rate/1024).ToString("0")+" KiB/s"));
        }
    }
    const int Segment=8*1024*1024;
    // Only a validated HTTPS 206 response may supply a piece of the staged file.
    internal static long RangeSize(string header,long first,int count,long max,long total){
        string prefix="bytes "+first+"-"+(first+count-1)+"/";
        long n;
        if(header==null||!header.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||
           !long.TryParse(header.Substring(prefix.Length),System.Globalization.NumberStyles.None,
               System.Globalization.CultureInfo.InvariantCulture,out n)||n>max||n<first+count||(total!=0&&n!=total))
            throw new InvalidDataException("下载源返回的文件范围不一致。");
        return n;
    }
    static long ReadRange(Uri url,long start,int count,long max,long expected,byte[] data,
                          CancellationToken token,out Uri final,Action<int> advance=null){
        for(int hop=0;hop<8;hop++){
            token.ThrowIfCancellationRequested();
            if(url.Scheme!="https"||url.UserInfo!="")throw new InvalidDataException("只允许 HTTPS 下载。");
            var req=(HttpWebRequest)WebRequest.Create(url);
            req.AllowAutoRedirect=false;req.UserAgent="Violet/1.1.2";req.Timeout=15000;req.ReadWriteTimeout=20000;
            req.ServicePoint.ConnectionLimit=Math.Max(8,req.ServicePoint.ConnectionLimit);
            req.AddRange(start,start+count-1);
            using(token.Register(req.Abort))
            using(var res=Response(req,token)){
                int status=(int)res.StatusCode;
                if(status>=300&&status<400){url=new Uri(url,res.Headers["Location"]);continue;}
                if(status!=206||(res.ContentLength>=0&&res.ContentLength!=count)||
                   (!String.IsNullOrEmpty(res.ContentEncoding)&&res.ContentEncoding!="identity"))
                    throw new InvalidDataException("下载源不支持分段。");
                long total=RangeSize(res.Headers["Content-Range"],start,count,max,expected);
                using(var input=res.GetResponseStream())ReadPiece(input,count,data,token,advance);
                final=url;return total;
            }
        }
        throw new InvalidDataException("下载重定向过多。");
    }
    internal static void ReadPiece(Stream input,int count,byte[] data,CancellationToken token,Action<int> advance){
        int pos=0;
        while(pos<count){
            token.ThrowIfCancellationRequested();
            int n=input.Read(data,pos,count-pos);
            if(n<=0)throw new EndOfStreamException();
            pos+=n;if(advance!=null)advance(pos);
        }
        if(input.ReadByte()!=-1)throw new InvalidDataException("分段长度异常。");
    }
    internal delegate void PartReader(long offset,int count,byte[] buffer,CancellationToken token);
    internal static void CopySegments(Stream output,long length,int segment,int lanes,PartReader read,
                                      CancellationToken token,Action<long> report){
        long next=0,done=0;
        object gate=new object();
        using(var stop=CancellationTokenSource.CreateLinkedTokenSource(token)){
            Exception failure=null;
            Action worker=()=>{
                try{
                    byte[] buffer=new byte[segment];
                    while(!stop.IsCancellationRequested){
                        long offset=Interlocked.Add(ref next,segment)-segment;
                        if(offset>=length)break;
                        int count=(int)Math.Min(segment,length-offset);
                        for(int attempt=0;;attempt++){
                            try{read(offset,count,buffer,stop.Token);break;}
                            catch(Exception ex){
                                var web=ex as WebException;
                                if(attempt>=2||(!(ex is IOException)&&web==null)||
                                   (web!=null&&(web.Status==WebExceptionStatus.TrustFailure||web.Status==WebExceptionStatus.ProtocolError)))throw;
                                if(stop.Token.WaitHandle.WaitOne(250*(attempt+1)))stop.Token.ThrowIfCancellationRequested();
                            }
                        }
                        lock(gate){
                            stop.Token.ThrowIfCancellationRequested();
                            output.Position=offset;output.Write(buffer,0,count);done+=count;report(done);
                        }
                    }
                }catch(Exception ex){
                    if(Interlocked.CompareExchange(ref failure,ex,null)==null)stop.Cancel();
                }
            };
            var tasks=new Task[lanes-1];
            for(int k=0;k<tasks.Length;k++)
                tasks[k]=Task.Factory.StartNew(worker,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            worker();Task.WaitAll(tasks);
            token.ThrowIfCancellationRequested();
            if(failure!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            if(done!=length)throw new EndOfStreamException();
        }
    }
    bool ParallelFetch(FileStream output,CancellationToken token,Action<string> progress){
        try{
            Uri endpoint;
            long total=ReadRange(new Uri(Url),0,1,Limit,Length,new byte[1],token,out endpoint);
            if(total<16L*1024*1024)return false;
            var meter=new TransferMeter("分段下载",progress);
            // Track unique bytes, including in-flight pieces, so slow connections
            // get live feedback and retried bytes never inflate the progress.
            var high=new int[(int)((total+Segment-1)/Segment)];
            long received=0;
            CopySegments(output,total,Segment,4,(start,count,bytes,ct)=>{
                Uri final;
                int index=(int)(start/Segment);
                ReadRange(endpoint,start,count,Limit,total,bytes,ct,out final,pos=>{
                    lock(high){
                        if(pos<=high[index])return;
                        received+=pos-high[index];high[index]=pos;
                        meter.Report(received,total);
                    }
                });
            },token,n=>{});
            return true;
        }catch(Exception ex){
            token.ThrowIfCancellationRequested();
            var web=ex as WebException;
            if(web!=null&&(web.Status==WebExceptionStatus.TrustFailure||
                web.Status==WebExceptionStatus.SecureChannelFailure||web.Status==WebExceptionStatus.NameResolutionFailure))throw;
            if(!(ex is InvalidDataException)&&!(ex is EndOfStreamException)&&!(ex is IOException)&&web==null)throw;
            // The origin may ignore Range, reject concurrent requests or rotate mirrors.
            output.SetLength(0);output.Position=0;
            progress("正在切换到单连接下载…");return false;
        }
    }
}
