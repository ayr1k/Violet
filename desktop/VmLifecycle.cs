using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

sealed class VmTarget {
    public string Name,Born;
    public int Pid;
    public bool Paused,Live,Avd;
    public bool Alive(){
        try{
            using(var p=Process.GetProcessById(Pid)){
                return !p.HasExited&&p.StartTime.ToUniversalTime().ToFileTimeUtc().ToString()==Born;
            }
        }catch(ArgumentException){return false;}
        catch(InvalidOperationException){return false;}
    }
    public static VmTarget[] Read(Map state){
        var instances=state.Obj("instances");
        if(instances==null)throw new InvalidDataException("无法读取实例列表，请检查 data/state.json。");
        var list=new List<VmTarget>();
        foreach(var name in instances.Keys){
            var i=instances.Obj(name);
            var r=i.Obj("run");
            if(r==null)continue;
            int pid;long born;
            if(!int.TryParse(r.S("pid"),out pid)||pid<=0||!long.TryParse(r.S("born"),out born)||born<=0)
                throw new InvalidDataException("无法核对实例进程，请先在管理器中检查 "+name);
            var t=new VmTarget{Name=name,Pid=pid,Born=born.ToString(),Paused=r.S("paused")=="True",Avd=i.S("avd")!="",
                Live=i.S("kind")=="android"&&i.S("avd")==""&&(i.Obj("disks")==null||i.Obj("disks").Count==0)};
            if(t.Alive())list.Add(t);
        }
        return list.ToArray();
    }
    public static string Describe(VmTarget[] targets){
        return String.Join("、",targets.Select(t=>t.Name+(t.Paused?"（暂停）":"")+(t.Live?"（Live）":"")))+
            (targets.Any(t=>t.Paused)?"\n已暂停的实例会先恢复，再关机。":"")+
            (targets.Any(t=>t.Live)?"\n注意，Android Live 会立即结束，本次会话数据将丢失。":"");
    }
    // The CLI rechecks the exact creation token under the store lock. A returned
    // shutdown request alone is not proof that the process released its files.
    public static async Task StopAsync(VmTarget[] targets,Func<string,object,Map> invoke,int seconds=45){
        var errors=new Dictionary<VmTarget,string>();
        await Task.Run(()=>{
            foreach(var t in targets){
                if(!t.Alive())continue;
                var args=new{name=t.Name,if_birth=t.Born};
                try{
                    if(t.Paused)invoke("instance_resume",args);
                    invoke("instance_stop",args);
                }catch(Exception e){errors[t]=e.Message;}
            }
        });
        var clock=Stopwatch.StartNew();
        while(true){
            var pending=targets.Where(t=>t.Alive()).ToArray();
            if(pending.Length==0)return;
            // A guest can close its control channel before completing shutdown.
            if(clock.Elapsed.TotalSeconds>=seconds||(clock.Elapsed.TotalSeconds>=6&&pending.All(errors.ContainsKey)))
                throw new IOException("以下实例尚未退出，请在系统内关机后重试。未强制结束进程。\n"+
                    String.Join("\n",pending.Select(t=>t.Name+(errors.ContainsKey(t)?" · "+errors[t]:" · 等待超时"))));
            await Task.Delay(250);
        }
    }
}
