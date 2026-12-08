using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

// Exercise the actual desktop assembly under a legacy Framework entry point.
// No changes to the machine certificate store or to the system proxy.
static class DownloadCheck {
    static Type media;
    static void Transfer(string url,CancellationToken token){
        try{
            media.GetMethod("Transfer").Invoke(null,new object[]{url,Stream.Null,4096L,token,new Action<long>(n=>{})});
        }catch(TargetInvocationException e){throw e.InnerException;}
    }
    static void Hello(bool legacy){
        var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        try{
            string url="https://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port+"/";
            bool noCredentials=false;
            var sender=Task.Run(()=>{
                try{Transfer(url,CancellationToken.None);throw new Exception("Accepted an invalid TLS peer");}
                catch(WebException ex){
                    var os=ex.GetBaseException() as System.ComponentModel.Win32Exception;
                    noCredentials=os!=null&&os.NativeErrorCode==unchecked((int)0x8009030e);
                    Console.WriteLine("TLS test peer rejected: "+ex.Status+" / "+ServicePointManager.SecurityProtocol);
                }
            });
            var incoming=server.AcceptTcpClientAsync();
            if(!incoming.Wait(5000))throw new Exception("No loopback connection");
            using(var client=incoming.Result){
                client.ReceiveTimeout=5000;
                var head=new BinaryReader(client.GetStream()).ReadBytes(11);
                if(head.Length==0)sender.Wait(2000);
                if(!legacy&&ServicePointManager.SecurityProtocol!=SecurityProtocolType.SystemDefault)throw new Exception("Unexpected policy");
                if(!legacy&&head.Length==0&&noCredentials){
                    Console.WriteLine("SKIP Windows TLS wire check: Schannel SEC_E_NO_CREDENTIALS (0x8009030e).");
                    return;
                }
                if(legacy&&head.Length==0){
                    Console.WriteLine("Legacy failed before sending a TLS ClientHello; policy: "+ServicePointManager.SecurityProtocol);
                    sender.Wait(5000);return;
                }
                if(head.Length!=11||head[0]!=22||head[5]!=1||head[9]!=3)throw new Exception("Missing TLS ClientHello: "+BitConverter.ToString(head)+"; policy "+ServicePointManager.SecurityProtocol);
                Console.WriteLine("TLS ClientHello version: 0x03"+head[10].ToString("x2")+"; policy: "+ServicePointManager.SecurityProtocol);
                if(!legacy&&(head[10]<3||ServicePointManager.SecurityProtocol!=SecurityProtocolType.SystemDefault))
                    throw new Exception("Modern TLS negotiation not enabled");
            }
            if(!sender.Wait(20000))throw new Exception("Network worker did not terminate");
        }finally{server.Stop();}
    }
    static void CachedQemu(){
        var item=((Array)media.GetField("Catalog").GetValue(null)).GetValue(0);
        string source=(string)media.GetProperty("Url").GetValue(item,null);
        string seven=(string)media.GetMethod("Extractor").Invoke(null,null);
        string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"data");
        var cached=(bool)media.GetMethod("Acquire").Invoke(item,new object[]{root,source,seven,CancellationToken.None,new Action<string>(s=>{}),false});
        string engine=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,@"runtime\qemu\qemu-system-x86_64.exe");
        if(!File.Exists(engine))throw new Exception("QEMU not prepared");
        if(Directory.GetFiles(Path.GetDirectoryName(Path.GetDirectoryName(engine)),"*.partial").Length!=0)throw new Exception("Staging leaked");
        Console.WriteLine(cached?"QEMU verified and installed from Downloads after connection failure.":"QEMU verified and installed from network.");
    }
    static int Main(string[] args){
        try{
            media=Assembly.LoadFile(args[0]).GetType("Media",true);
            bool legacy=args.Length>1&&args[1]=="legacy";
            Hello(legacy);
            if(legacy)return 0;
            if(ServicePointManager.ServerCertificateValidationCallback!=null)throw new Exception("Certificate override detected");
            try{Transfer("http://127.0.0.1/",CancellationToken.None);throw new Exception("HTTP accepted");}
            catch(IOException){}
            try{Transfer("https://127.0.0.1/",new CancellationToken(true));throw new Exception("Cancellation ignored");}
            catch(OperationCanceledException){}
            Console.WriteLine("Cleartext refused; cancellation honored; platform certificate checks intact.");
            if(args.Length>1&&args[1]=="qemu")CachedQemu();
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
