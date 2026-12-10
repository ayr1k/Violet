using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading;

// Immutable release catalog. The extension or name of an imported file is never trusted.
sealed partial class Media {
    // The standalone Framework compiler can otherwise inherit SSL3/TLS1.0 defaults.
    // Let Windows negotiate TLS for both catalog downloads and signed updates.
    static Media(){
        AppContext.SetSwitch("Switch.System.Net.DontEnableSystemDefaultTlsVersions",false);
        AppContext.SetSwitch("Switch.System.Net.DontEnableSchUseStrongCrypto",false);
        ServicePointManager.SecurityProtocol=SecurityProtocolType.SystemDefault;
    }
    public string Id{get;set;}
    public string Title{get;set;}
    public string FileName{get;set;}
    public string Url{get;set;}
    public string Hash{get;set;}
    public long Length{get;set;}
    // Some publishers list a rounded ISO size. These entries have a hard
    // transfer ceiling instead of a guessed length. All require the pinned digest.
    public long MaxBytes{get;set;}
    public string SizeLabel{get;set;}
    public string Family{get;set;}
    public string Purpose{get;set;}
    public string Category{get;set;}
    public string Lineage{get;set;}
    public string Distribution{get;set;}
    public string Version{get;set;}
    public string Tags{get;set;}
    public bool OfficialOnly{get;set;}
    public string Mode{get;set;}
    public int Cpu{get;set;}
    public int MemoryMiB{get;set;}
    public int DiskGiB{get;set;}
    public long Limit{get{return Length>0?Length:MaxBytes;}}
    public string SizeText{get{return Length>0?String.Format("{0:N0} MiB",Length/1048576.0):SizeLabel;}}
    public bool Linux{get{return Family=="Linux";}}
    public bool Virgl{get{return Id=="Android13";}}
    public static readonly Media[] Discoveries=LoadCatalog();
    public static readonly Media[] Catalog=Discoveries.Where(item=>!item.OfficialOnly).ToArray();
    static Media[] LoadCatalog(){
        using(var stream=System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("MediaCatalog"))
        using(var reader=new StreamReader(stream))
        {
            var items=new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Media[]>(reader.ReadToEnd());
            var ids=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in items){
                Uri source;
                if(!ids.Add(item.Id)||new[]{item.Id,item.Title,item.Category,item.Lineage,item.Distribution,item.Version}.Any(String.IsNullOrWhiteSpace)||
                    !Uri.TryCreate(item.Url,UriKind.Absolute,out source)||source.Scheme!="https"||source.UserInfo!="")
                    throw new InvalidDataException("内置发行版条目无效。");
                if(item.OfficialOnly){
                    if(!String.IsNullOrEmpty(item.FileName)||!String.IsNullOrEmpty(item.Hash)||item.Limit!=0)
                        throw new InvalidDataException("官网条目不能配置应用内下载。");
                    continue;
                }
                if(String.IsNullOrEmpty(item.FileName)||!files.Add(item.FileName)||String.IsNullOrEmpty(item.Hash)||
                    (item.Length>0)==(item.MaxBytes>0)||item.Limit>8L*1024*1024*1024||
                    (!item.Engine&&item.Hash.Length!=64)||(item.Engine&&item.Hash.Length!=128)||
                    item.Hash.Any(c=>!Uri.IsHexDigit(c))||
                    Path.GetFileName(item.FileName)!=item.FileName)
                    throw new InvalidDataException("内置镜像条目无效。");
            }
            return items;
        }
    }
    public bool Engine{get{return Id=="QEMU";}}
    public static string Extractor(){
        var root=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return new[]{@"7-Zip\7z.exe",@"NVIDIA Corporation\NVIDIA App\7z.exe"}.Select(x=>Path.Combine(root,x)).FirstOrDefault(File.Exists);
    }
    public static string Runtime{get{return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"runtime","qemu");}}
    public static void Transfer(string source,Stream output,long max,CancellationToken token,Action<long> progress){
        Action<Stream> copy=input=>{
            var buffer=new byte[256*1024];long total=0;int n;
            while((n=input.Read(buffer,0,buffer.Length))>0){
                token.ThrowIfCancellationRequested();
                if((total+=n)>max)throw new InvalidDataException("文件超过允许大小。");
                output.Write(buffer,0,n);progress(total);
            }
        };
        if(Path.IsPathRooted(source)){
            using(var input=File.OpenRead(source))copy(input);
            return;
        }
        var url=new Uri(source);
        for(int redirect=0;redirect<8;redirect++){
            if(url.Scheme!="https"||url.UserInfo!="")throw new IOException("只允许 HTTPS 下载。");
            var req=(HttpWebRequest)WebRequest.Create(url);
            req.UserAgent="Violet/1.1.3";req.AllowAutoRedirect=false;req.Timeout=15000;req.ReadWriteTimeout=20000;
            token.ThrowIfCancellationRequested();
            using(token.Register(req.Abort))
            using(var res=Response(req,token)){
                int status=(int)res.StatusCode;
                if(status>=300&&status<400){url=new Uri(url,res.Headers["Location"]);continue;}
                if(status!=200||res.ContentLength>max)throw new IOException("下载响应异常。");
                using(var input=res.GetResponseStream())copy(input);
                return;
            }
        }
        throw new IOException("下载重定向过多。");
    }
    static HttpWebResponse Response(HttpWebRequest req,CancellationToken token){
        try{return (HttpWebResponse)req.GetResponse();}
        catch(WebException e){
            if(e.Response!=null)e.Response.Close();
            token.ThrowIfCancellationRequested();
            string reason;
            switch(e.Status){
                case WebExceptionStatus.TrustFailure:reason="证书验证失败，请检查系统时间和网络代理。";break;
                case WebExceptionStatus.SecureChannelFailure:reason="TLS 握手失败，请检查 Windows 更新和网络代理。";break;
                case WebExceptionStatus.Timeout:reason="连接超时，请检查网络后重试。";break;
                case WebExceptionStatus.NameResolutionFailure:reason="无法解析域名，请检查网络或 DNS。";break;
                case WebExceptionStatus.ProtocolError:reason="服务器拒绝了下载请求。";break;
                default:reason="连接失败，请检查网络或代理。";break;
            }
            throw new WebException(req.RequestUri.Host+"  "+reason+" ("+e.Status+")",e,e.Status,null);
        }
    }
    public bool Acquire(string root,string source,string seven,CancellationToken token,Action<string> progress,bool repair){
        try{Prepare(root,source,seven,token,progress,repair);return false;}
        catch(WebException e){
            token.ThrowIfCancellationRequested();
            if(source!=Url||repair)throw;
            string home=Environment.GetEnvironmentVariable("USERPROFILE");
            if(string.IsNullOrEmpty(home)||!Path.IsPathRooted(home))home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if(string.IsNullOrEmpty(home))throw;
            string cache=Path.Combine(home,"Downloads",FileName);
            if(!File.Exists(cache))
                throw new IOException(e.Message+"\n可从发行版发现中心选择「导入」，使用以下文件：\n"+FileName,e);
            progress("网络不可用，正在校验下载目录中的文件…");
            // Never execute a candidate directly. Prepare stages and verifies the full digest first.
            try{Prepare(root,cache,seven,token,progress,false);}
            catch(OperationCanceledException){throw;}
            catch(Exception local){throw new IOException(e.Message+"\n本地文件 "+FileName+" 未能导入："+local.Message,local);}
            return true;
        }
    }
    void Fetch(string source,FileStream output,CancellationToken token,Action<long> report,Action<string> progress){
        try{
            if(source==Url&&Limit>=16L*1024*1024&&ParallelFetch(output,token,progress))return;
            Transfer(source,output,Limit,token,report);
        }
        catch(WebException first){
            token.ThrowIfCancellationRequested();
            if(source!=Url||first.Status==WebExceptionStatus.TrustFailure||first.Status==WebExceptionStatus.ProtocolError)throw;
            // Respect a configured Windows proxy. Do not silently switch to a direct connection.
            var proxy=WebRequest.DefaultWebProxy;
            if(proxy!=null&&!proxy.IsBypassed(new Uri(source)))throw;
            progress("正在通过备用 HTTPS 通道重试…");
            output.SetLength(0);output.Position=0;
            using(var child=Bridge.Start("fetch-media "+Id)){
                child.StandardInput.Close();
                var errors=child.StandardError.ReadToEndAsync();
                Action stop=()=>{try{if(!child.HasExited)child.Kill();}catch(InvalidOperationException){}};
                try{
                    using(token.Register(stop)){
                        var input=child.StandardOutput.BaseStream;
                        int n;long total=0;var block=new byte[256*1024];
                        while((n=input.Read(block,0,block.Length))>0){
                            token.ThrowIfCancellationRequested();
                            if((total+=n)>Limit)throw new InvalidDataException("文件超过允许大小。");
                            output.Write(block,0,n);report(total);
                        }
                        child.WaitForExit();token.ThrowIfCancellationRequested();
                        if(child.ExitCode!=0){
                            string detail=errors.Result;
                            if(detail.Contains("certificate"))throw new WebException("备用通道的证书验证失败。",first,WebExceptionStatus.TrustFailure,null);
                            throw new WebException(first.Message+" 备用 HTTPS 通道也未能完成下载。",first,first.Status,null);
                        }
                    }
                }finally{stop();}
            }
        }
    }
    public void Verify(string path,CancellationToken token,Action<string> progress){
        using(var input=File.OpenRead(path))
        using(var alg=Hash.Length==128?(HashAlgorithm)SHA512.Create():SHA256.Create()){
            if(input.Length<=0||input.Length>Limit||(Length>0&&input.Length!=Length))throw new InvalidDataException("文件长度不符，请检查版本。");
            byte[] buf=new byte[1024*1024];int n;
            while((n=input.Read(buf,0,buf.Length))>0){
                token.ThrowIfCancellationRequested();alg.TransformBlock(buf,0,n,null,0);
                if(input.Position%(32*1024*1024)==0)progress("校验中   "+(100*input.Position/input.Length)+"%");
            }
            alg.TransformFinalBlock(buf,0,0);
            if(BitConverter.ToString(alg.Hash).Replace("-","").ToLowerInvariant()!=Hash)throw new InvalidDataException("摘要不匹配，已拒绝使用此文件。");
        }
    }
    public void Prepare(string root,string source,string seven,CancellationToken token,Action<string> progress,bool repair=false){
        token.ThrowIfCancellationRequested();
        string dir=Engine?Path.GetDirectoryName(Runtime):Path.Combine(root,"images");
        Directory.CreateDirectory(dir);
        string dest=Path.Combine(dir,FileName);
        if(!Engine&&File.Exists(dest)){Verify(dest,token,progress);return;}
        if(Engine){
            if(!repair&&File.Exists(Path.Combine(Runtime,"qemu-system-x86_64.exe")))return;
            if(Directory.Exists(Runtime)&&(File.GetAttributes(Runtime)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("引擎目录指向链接，请手动检查路径。");
            if(!repair&&Directory.Exists(Runtime))throw new IOException("引擎目录不完整。请先将 runtime\\qemu 改名备份，再重试。");
            if(!File.Exists(seven))throw new IOException("请安装 7-Zip 或指定 7z.exe 后重试。");
        }
        string tmp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".partial"),stage=tmp+".extract";
        try{
            var meter=new TransferMeter(source==Url?"下载":"导入",progress);
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,256*1024))
                Fetch(source,stream,token,n=>meter.Report(n,Length),progress);
            progress("正在校验文件…");
            Verify(tmp,token,progress);token.ThrowIfCancellationRequested();
            if(!Engine){File.Move(tmp,dest);return;}
            progress("正在解包 QEMU…");
            using(var p=Process.Start(new ProcessStartInfo(seven,"x \""+tmp+"\" \"-o"+stage+"\" -y -bso0 -bsp0"){UseShellExecute=false,CreateNoWindow=true})){
                var watch=Stopwatch.StartNew();
                while(!p.WaitForExit(200)){
                    if(!token.IsCancellationRequested&&watch.Elapsed.TotalMinutes<5)continue;
                    p.Kill();p.WaitForExit();token.ThrowIfCancellationRequested();throw new TimeoutException("解包超时。");
                }
                if(p.ExitCode!=0||!File.Exists(Path.Combine(stage,"qemu-system-x86_64.exe")))throw new IOException("解包失败，请检查 7-Zip 和磁盘空间。");
            }
            token.ThrowIfCancellationRequested();
            if(repair&&Directory.Exists(Runtime)){
                if(Bridge.Call("inventory").Obj("instances").Values.Cast<System.Collections.Generic.Dictionary<string,object>>().Any(x=>x.Obj("run")!=null))
                    throw new IOException("请先关闭所有实例。");
                string backup=Runtime+"-backup-"+Guid.NewGuid().ToString("N");
                Directory.Move(Runtime,backup);
                try{Directory.Move(stage,Runtime);}
                catch{Directory.Move(backup,Runtime);throw;}
            }else Directory.Move(stage,Runtime);
        }finally{
            if(File.Exists(tmp))File.Delete(tmp);
            if(Directory.Exists(stage))Directory.Delete(stage,true);
        }
    }
    public static int Offline(string[] args){
        try{
            string root=Bridge.Call("inventory").S("root");
            foreach(var id in args[3].Split(',')){
                bool repair=id=="RepairQEMU";
                var item=Catalog.Single(x=>x.Id.Equals(repair?"QEMU":id,StringComparison.OrdinalIgnoreCase));
                item.Prepare(root,Path.GetFullPath(Path.Combine(args[1],item.FileName)),args[2]=="auto"?Extractor():args[2],CancellationToken.None,s=>{},repair);
            }
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}
    }
}
