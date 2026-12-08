using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Diagnostics;

// This file is compiled into both products. Only allow fixed operations and
// validated package/disk pairs. Never expose guest commands or filesystem paths.
static class VioContract {
    internal const int Version=1;
    internal static readonly SecurityIdentifier Sid=WindowsIdentity.GetCurrent().User;
    internal static readonly string Address="VioDroid-api1-"+Sid.Value+"-"+Process.GetCurrentProcess().SessionId;
    internal sealed class Request {
        public int protocol {get;set;}
        public string id {get;set;}
        public string action {get;set;}
        public string package {get;set;}
        public string disk {get;set;}
        public static Request Make(string op,string pkg=null,string key=null){
            return new Request{protocol=Version,id=Guid.NewGuid().ToString("N"),action=op,package=pkg,disk=key};
        }
    }
    internal sealed class Reply {
        public int protocol {get;set;}
        public string id {get;set;}
        public string code {get;set;}
        public string state {get;set;}
        public string version {get;set;}
        public string disk {get;set;}
        public string catalog {get;set;}
        public int windows {get;set;}
        public bool? startup {get;set;}
        public bool busy {get;set;}
        public string[] capabilities {get;set;}
    }
    internal static string Validate(Request r){
        Guid id;
        if(r==null||!Guid.TryParseExact(r.id,"N",out id))return "invalid";
        if(r.protocol!=Version)return "version";
        if(r.action=="open"||r.action=="shortcut"){
            if(r.package==null||r.package.Length>220||!System.Text.RegularExpressions.Regex.IsMatch(r.package,@"\A[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z][A-Za-z0-9_]*)+\z")
                ||r.disk==null||!System.Text.RegularExpressions.Regex.IsMatch(r.disk,@"\A[a-f0-9]{32}\z"))return "invalid";
        }else if(r.package!=null||r.disk!=null||
            (r.action!="status"&&r.action!="show"&&r.action!="start"&&r.action!="stop"&&r.action!="install-picker"&&r.action!="startup-on"&&r.action!="startup-off"))return "invalid";
        return null;
    }
    static void Write(Stream pipe,object item){
        byte[] data=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(item));
        if(data.Length>4096)throw new InvalidDataException();
        byte[] packet=new byte[data.Length+4];BitConverter.GetBytes(data.Length).CopyTo(packet,0);data.CopyTo(packet,4);
        if(!pipe.WriteAsync(packet,0,packet.Length).Wait(2000))throw new TimeoutException("连接写入超时。");
    }
    static byte[] Read(Stream s,int count,Stopwatch t){
        if(count<1||count>4096)throw new InvalidDataException();
        var data=new byte[count];int pos=0;
        while(pos<count){
            int left=2400-(int)t.ElapsedMilliseconds;
            if(left<=0)throw new TimeoutException("管理器响应超时。");
            var operation=s.ReadAsync(data,pos,count-pos);
            if(!operation.Wait(left))throw new TimeoutException("管理器响应超时。");
            if(operation.Result==0)throw new EndOfStreamException();
            pos+=operation.Result;
        }
        return data;
    }
    static T Read<T>(Stream s){
        var t=Stopwatch.StartNew();
        int count=BitConverter.ToInt32(Read(s,4,t),0);
        return new JavaScriptSerializer{RecursionLimit=8}.Deserialize<T>(new UTF8Encoding(false,true).GetString(Read(s,count,t)));
    }
    internal static Reply Send(Request request,string channel=null,int timeout=400){
        using(var pipe=new NamedPipeClientStream(".",channel??Address,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification)){
            try{pipe.Connect(timeout);}catch(TimeoutException){return null;}
            Write(pipe,request);var response=Read<Reply>(pipe);
            if(response==null||response.id!=request.id||response.protocol!=Version)throw new IOException("VioDroid 接口版本或请求标识不符。");
            return response;
        }
    }
    internal static void Serve(string channel,Func<bool> active,Func<Request,Reply> handle){
        var acl=new PipeSecurity();acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(Sid,PipeAccessRights.FullControl,AccessControlType.Allow));
        while(active()){
            try{
                using(var pipe=new NamedPipeServerStream(channel,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,8192,8192,acl)){
                    pipe.WaitForConnection();
                    var request=Read<Request>(pipe);
                    string error=Validate(request);
                    var reply=error==null?handle(request):new Reply{code=error};
                    reply.id=request==null?null:request.id;reply.protocol=Version;
                    Write(pipe,reply);
                }
            }catch(Exception){Thread.Sleep(40);}
        }
    }
}
