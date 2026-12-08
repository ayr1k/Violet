using System;
using System.IO;
using System.Reflection;
using System.Linq;

// Load the actual shipped .NET Framework desktop binary and embedded verification key.
static class UpdateCheck {
    static void Refuse(Action check){
        try{check();}catch(TargetInvocationException e){if(e.InnerException is InvalidDataException)return;throw;}
        throw new Exception("Accepted tampered update");
    }
    static int Main(string[] args){
        try{
            var type=Assembly.LoadFile(args[0]).GetType("ReleaseFeed",true);
            string source=args[1],bad=args[2];
            Func<string,object> read=dir=>type.GetMethod("Read").Invoke(null,new object[]{dir});
            var feed=read(source);
            Func<string,string> stage=dir=>(string)type.GetMethod("Stage").Invoke(feed,new object[]{dir});
            string name=(string)type.GetProperty("file").GetValue(feed,null);
            string path=stage(source);
            if(!File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(Path.Combine(source,name))))throw new Exception("Staged setup mismatch");
            File.Delete(path);Directory.Delete(Path.GetDirectoryName(path));
            Directory.CreateDirectory(bad);
            const string file="Violet-update.json";
            var json=File.ReadAllText(Path.Combine(source,file)).Replace(feed.GetType().GetProperty("version").GetValue(feed,null).ToString(),"9.9.9");
            File.WriteAllText(Path.Combine(bad,file),json);
            Refuse(()=>read(bad));
            File.WriteAllText(Path.Combine(bad,file),File.ReadAllText(Path.Combine(source,file)).Replace("\"v2\"","\"unknown\""));
            Refuse(()=>read(bad));
            File.WriteAllText(Path.Combine(bad,name),"corrupt");
            Refuse(()=>stage(bad));
            Console.WriteLine("Signed update, staging, feed and executable tampering checks passed.");return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
