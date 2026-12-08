using System;
using System.IO;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

// The Rust CLI owns validation, locks, storage and the lifetime of VM processes.
static class Bridge {
    public static Process Start(string args,string allow=null,string executable=null,string home=null) {
        var cfg = new ProcessStartInfo(executable??Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "violet.exe"),args) {
            CreateNoWindow=true, UseShellExecute=false, RedirectStandardInput=true, RedirectStandardError=true,
            RedirectStandardOutput=true, StandardOutputEncoding=new UTF8Encoding(false), StandardErrorEncoding=new UTF8Encoding(false)
        };
        if(home!=null)cfg.EnvironmentVariables["VIOLET_HOME"]=home;
        if(allow!=null)cfg.EnvironmentVariables["VIOLET_EXEC"]=allow;
        return Process.Start(cfg);
    }
    public static Map Call(string op, object args=null,string allow=null,string executable=null,string home=null) {
        var json=new JavaScriptSerializer{MaxJsonLength=16777216};
        using(var p=Start(op+" --json-stdin",allow,executable,home)) {
            var buf=Encoding.UTF8.GetBytes(json.Serialize(args??new {}));
            p.StandardInput.BaseStream.Write(buf,0,buf.Length);
            p.StandardInput.Close();
            var err=p.StandardError.ReadToEndAsync();
            var result=p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if(p.ExitCode!=0) {
                string e=err.Result;
                try {e=json.Deserialize<Map>(e)["error"].ToString();} catch {}
                throw new InvalidOperationException(e);
            }
            return json.Deserialize<Map>(result);
        }
    }
    public static object[] Items(this Map m,string key){
        var list=m[key] as System.Collections.IList;
        if(list==null)throw new InvalidDataException("Expected list: "+key);
        var values=new object[list.Count];list.CopyTo(values,0);return values;
    }
    public static string S(this Map m,string key) {return m!=null && m.ContainsKey(key)?Convert.ToString(m[key]):"";}
    public static Map Obj(this Map m,string key){return m!=null&&m.ContainsKey(key)?m[key] as Map:null;}
}
