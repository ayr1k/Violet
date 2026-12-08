using System;
using System.Reflection;
using System.Threading;
using System.Windows;

// Compile with the independent manager sources and MANAGED (no engine).
// Load the actual Violet desktop assembly separately to exercise both codecs.
// Never run the dispatcher: only receipt is tested, no queued action is executed.
static class VioDroidInterop {
    const BindingFlags Local=BindingFlags.NonPublic|BindingFlags.Instance;
    static int Main(string[] args){
        try{
            Bridge.Root=args[1];
            var assembly=Assembly.LoadFile(args[0]);
            var client=assembly.GetType("VioContract",true);
            var make=client.GetNestedType("Request",BindingFlags.NonPublic).GetMethod("Make");
            var send=client.GetMethod("Send",BindingFlags.Static|BindingFlags.NonPublic);
            var compatible=assembly.GetType("VioLocal",true).GetMethod("Compatible",BindingFlags.Static|BindingFlags.NonPublic);
            var channel="violet-interop-"+Guid.NewGuid().ToString("N");
            string disk=new string('a',32),pkg="org.example.notes";
            int received=0,engineCalls=0;
            var server=new Thread(()=>{
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                var session=new Session((op,input)=>{Interlocked.Increment(ref engineCalls);throw new Exception("Unexpected engine call");});
                var dashboard=new Dashboard(session);
                VioContract.Serve(channel,()=>received<18,q=>{
                    if(received==2){
                        session.Disk=disk;session.IsOS=true;session.Ready=true;session.Birth="1";
                        session.Apps.Add(new AppEntry{Package=pkg,Label="Notes",Launchable=true});
                        typeof(Dashboard).GetField("loaded",Local).SetValue(dashboard,true);
                    }
                    received++;
                    return dashboard.Handle(q);
                });
                app.Dispatcher.InvokeShutdown();
            }){IsBackground=true};
            server.SetApartmentState(ApartmentState.STA);server.Start();
            Action<string,string,string,string,string> test=(op,package,key,expected,state)=>{
                var req=make.Invoke(null,new object[]{op,package,key});
                var r=send.Invoke(null,new object[]{req,channel,5000});
                if(r==null||(string)r.GetType().GetProperty("code").GetValue(r,null)!=expected||
                    (string)r.GetType().GetProperty("state").GetValue(r,null)!=state||
                    (op=="status"&&!(bool)compatible.Invoke(null,new[]{r})))throw new Exception("Unexpected response to "+op);
                Console.WriteLine("PASS "+op+" / "+state+" / "+expected);
            };
            test("status",null,null,"ok","loading");
            test("start",null,null,"busy","loading");
            test("status",null,null,"ok","ready");
            foreach(var option in new[]{true,false}){
                test(option?"startup-on":"startup-off",null,null,"accepted","ready");
                var req=make.Invoke(null,new object[]{"status",null,null});
                var reply=send.Invoke(null,new object[]{req,channel,5000});
                if((bool)reply.GetType().GetProperty("startup").GetValue(reply,null)!=option)
                    throw new Exception("Login setting did not round-trip");
                Console.WriteLine("PASS synchronized login "+option);
            }
            test("open",pkg,new string('b',32),"stale-disk","ready");
            test("open","org.example.other",disk,"not-found","ready");
            test("open",pkg,disk,"accepted","ready");
            test("shortcut",pkg,new string('b',32),"stale-disk","ready");
            test("shortcut","org.example.other",disk,"not-found","ready");
            test("shortcut",pkg,disk,"accepted","ready");
            test("shortcut",pkg,disk,"accepted","ready");
            var links=System.IO.Directory.GetFiles(Desktop.Folder,"*.lnk");
            if(links.Length!=1)throw new Exception("Missing or duplicate link");
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            dynamic link=shell.CreateShortcut(links[0]);
            if(link.TargetPath!=Desktop.Exe||link.Arguments!="--open "+pkg+" "+disk)throw new Exception("Wrong shortcut target");
            Console.WriteLine("PASS desktop link created once with expected activation target");
            foreach(string op in new[]{"show","start","stop","install-picker"})test(op,null,null,"accepted","ready");
            if(!server.Join(5000)||engineCalls!=0||received!=18)throw new Exception("Incomplete or unexpected engine access");
            Console.WriteLine("Passed 18 cross-assembly requests, no engine calls.");return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
