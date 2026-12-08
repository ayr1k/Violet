using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

static class ExchangeTests {
    static void Check(bool ok,string label){
        if(!ok)throw new Exception("Failed: "+label);
        Console.WriteLine("PASS "+label);
    }
    static string Zip(string root,string name,params string[] paths){
        string output=Path.Combine(root,name);
        using(var f=File.Create(output))
        using(var z=new ZipArchive(f,ZipArchiveMode.Create)){
            foreach(var path in paths){
                using(var s=z.CreateEntry(path).Open())s.Write(new byte[]{80,75,3,4,123},0,5);
            }
        }
        return output;
    }
    static void Reject(string label,Action call){
        try{call();}catch(InvalidDataException){Check(true,label);return;}
        throw new Exception("Accepted "+label);
    }
    static string Received(string root,string name){
        string path=Path.Combine(root,"outbox",Guid.NewGuid().ToString("N")+".bin");
        File.WriteAllText(path,"sample");
        return Path.GetFileName(BatchFiles.Publish(root,path,"/sdcard/Download/"+name));
    }
    static void Local(){
        string root=Path.Combine(Path.GetTempPath(),"violet-exchange-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"inbox"));
        Directory.CreateDirectory(Path.Combine(root,"outbox"));
        try{
            foreach(string path in new[]{"../a","x/../b","x/","/a","a\\b","CON/a.txt","a.txt:stream","a/b.","a/ .txt","lpt2","x/.git/a","a\u202etxt"})
                Check(!SharedFiles.Valid(path),"unsafe shared path "+path);
            Reject("invalid disk",()=>new SharedFiles(root,"guest","../x",false));
            var shared=new SharedFiles(root,"guest",new string('a',32),false);
            var other=new SharedFiles(root,"guest",new string('b',32),false);
            Check(shared.Local!=other.Local,"per-disk isolation");
            Directory.CreateDirectory(Path.Combine(shared.Local,"示例"));
            File.WriteAllText(Path.Combine(shared.Local,"示例","1.txt"),"a");
            File.WriteAllText(Path.Combine(shared.Local,"2.txt"),"b");
            shared.Plan(null,new[]{"示例/1.txt","示例/3.txt","bad.lnk","desktop.ini","a/../b.txt"});
            Check(shared.Upload.Keys.Single()=="2.txt"&&shared.Download.Single()=="示例/3.txt"&&shared.Skipped==4,"missing files only");
            Reject("case collision",()=>other.Plan(null,new[]{"A.txt","a.txt"}));
            var arm=Zip(root,"arm.apk","lib/arm64-v8a/libtest.so","lib/armeabi-v7a/libtest.so");
            var intel=Zip(root,"intel.apk","lib/x86_64/libtest.so");
            using(var b=PackagePlan.Inspect(new[]{arm})){
                Check(b.ArmOnly&&b.Abis.Length==2,"ARM32 and ARM64 detection");
                Check(b.Advice(true)!=b.Advice(false),"bridge guidance by OS");
            }
            using(var b=PackagePlan.Inspect(new[]{arm,intel}))Check(!b.ArmOnly&&b.Abis.Length==3,"mixed split ABIs");
            using(var b=PackagePlan.Inspect(new[]{Zip(root,"plain.apk","assets/lib/a.so","classes.dex")}))
                Check(!b.IncompleteScan&&!b.ArmOnly&&b.Abis.Length==0,"no native libraries");
            var nested=Path.Combine(root,"nested.apks");
            using(var z=new ZipArchive(File.Create(nested),ZipArchiveMode.Create))
            using(var output=z.CreateEntry("base.apk").Open())
            using(var source=File.OpenRead(arm))source.CopyTo(output);
            using(var b=PackagePlan.Inspect(new[]{nested}))Check(b.ArmOnly,"nested APK inspection");
            using(var b=PackagePlan.Inspect(new[]{Zip(root,"unknown.xapk","base.apk")}))Check(b.IncompleteScan&&!b.ArmOnly,"malformed inner APK is not classified");
            string flat=Zip(root,"demo.XAPK","meta.json","config.en.apk","base.apk");
            using(var b=PackagePlan.Inspect(new[]{flat}))
                Check(b.Titles.SequenceEqual(new[]{"base.apk","config.en.apk"})&&b.Total==10,"flat XAPK and base ordering");
            string universal=Zip(root,"test.apks","splits/a.apk","universal.apk","standalones/standalone-foo.apk");
            using(var b=PackagePlan.Inspect(new[]{universal}))
                Check(b.Universal&&b.Titles.Length==1,"universal preferred");
            using(var b=PackagePlan.Inspect(new[]{Zip(root,"demo.apkm","app/base.apk","app/split.apk")}))
                Check(b.Titles.Length==2,"APKM one directory");
            Reject("multiple variants",()=>PackagePlan.Inspect(new[]{Zip(root,"bad.apks","a/base.apk","b/base.apk")}));
            Reject("OBB",()=>PackagePlan.Inspect(new[]{Zip(root,"bad.xapk","base.apk","data/main.OBB")}));
            Reject("duplicates",()=>PackagePlan.Inspect(new[]{Zip(root,"bad.xapk","base.apk","BASE.apk")}));
            Reject("traversal",()=>PackagePlan.Inspect(new[]{Zip(root,"bad.xapk","../base.apk")}));
            Reject("backslash",()=>PackagePlan.Inspect(new[]{Zip(root,"bad.xapk","..\\base.apk")}));
            Reject("empty set",()=>PackagePlan.Inspect(new[]{Zip(root,"bad.xapk","icon.png")}));
            Reject("33 parts",()=>PackagePlan.Inspect(new[]{Zip(root,"bad.xapk",Enumerable.Range(1,33).Select(n=>n+".apk").ToArray())}));
            Reject("mixed drag",()=>PackagePlan.Inspect(new[]{flat,"photo.jpg"}));
            Reject("repeated APK",()=>PackagePlan.Inspect(new[]{"a.apk","A.apk"}));
            using(var stage=new BatchFiles(root)){
                var b=new byte[]{80,75,3,4,5};
                Reject("long stream",()=>stage.Copy(new MemoryStream(b),4,true));
                Reject("truncated stream",()=>stage.Copy(new MemoryStream(b),6,true));
                Reject("invalid APK magic",()=>stage.Copy(new MemoryStream(new byte[20]),20,true));
                Reject("oversize stream",()=>stage.Copy(new MemoryStream(b),BatchFiles.Limit+1,false));
                string file=stage.Copy(new MemoryStream(b),5,true);
                Check(File.ReadAllBytes(Path.Combine(root,"inbox",file)).SequenceEqual(b),"staged bytes");
            }
            Check(!Directory.EnumerateFiles(Path.Combine(root,"inbox")).Any(),"partial cleanup");
            Check(Received(root,"北京 01.jpg")=="北京 01.jpg","Unicode");
            Check(Received(root,"北京 01.jpg")=="北京 01 (2).jpg","collision");
            foreach(var n in new[]{"x.ps1","file.lnk","shortcut.url","NUL.txt","COM1.txt","LPT¹.jpg","x\u202egpj.txt","x.txt:alt","a\\b.jpg","desktop.ini",".."})
                Check(Received(root,n).EndsWith(".bin"),"opaque "+n);
        }finally{Directory.Delete(root,true);}
    }
    static void Guest(string vm,string archive,int parts){
        var inv=Bridge.Call("inventory");string root=inv.S("root"),disk=inv.Obj("volumes").Obj(vm+"-os").S("id");
        Check(disk.Length==32&&inv.Obj("instances").Obj(vm).Obj("run")==null,"fresh stopped test profile");
        Check(inv.Obj("instances").Count==1 && !Directory.EnumerateFiles(Path.Combine(root,"inbox")).Any() &&
            !Directory.EnumerateFiles(Path.Combine(root,"outbox")).Any(),"isolated test workspace");
        if(parts==0){
            Check(inv.Obj("instances").Obj(vm).S("alpine")=="True","managed Alpine");
            Bridge.Call("instance_start",new{name=vm,display="embedded",if_disk_id=disk});
            Bridge.Call("guest_wait",new{name=vm},vm);
        }else{
            using(var plan=PackagePlan.Inspect(new[]{archive})){
                Check(plan.Titles.Length==parts,"package count");
                var result=plan.Install(root,vm,disk,true,note=>{});
                Check(parts==1?result.S("code")=="0":result.S("installed")=="True","cold install");
            }
            Check(!Directory.EnumerateFiles(Path.Combine(root,"inbox")).Any(),"install cleaned");
            var details=Bridge.Call("app_info",new{name=vm,package="org.violet.probe"},vm);
            Check(details.S("apk_count")==parts.ToString(),"installed APK count");
        }
        var sample=Path.Combine(root,"北京 🟣.txt");
        using(var f=new StreamWriter(new FileStream(sample,FileMode.CreateNew),Encoding.UTF8))f.Write("Violet 数据\n"+new string('a',131072));
        var paths=new List<string>();
        for(int i=0;i<2;i++)paths.Add(BatchFiles.Push(root,vm,disk,sample).S("guest_path"));
        var seen=Bridge.Call("guest_files",new{name=vm,if_disk_id=disk},vm).Items("paths");
        Check(paths.Distinct().Count()==2&&paths.All(s=>seen.Contains(s)),"two files listed");
        for(int i=0;i<2;i++){
            var reply=BatchFiles.Pull(root,vm,disk,paths[i],true);
            Check(Path.GetFileName(reply.S("path"))==(i==0?"北京 🟣.txt":"北京 🟣 (2).txt"),"received name "+i);
            Check(File.ReadAllBytes(sample).SequenceEqual(File.ReadAllBytes(reply.S("path"))),"roundtrip "+i);
        }
        var opaque=BatchFiles.Pull(root,vm,disk,paths[0],false);
        Check(opaque.S("path").EndsWith(".bin"),"opaque mode");
        Check(!Directory.EnumerateFiles(Path.Combine(root,"inbox")).Any(),"batch cleaned");
    }
    static void ShareGuest(string vm){
        var inv=Bridge.Call("inventory");
        string root=inv.S("root"),disk=inv.Obj("volumes").Obj(vm+"-os").S("id");
        bool alpine=inv.Obj("instances").Obj(vm).S("alpine")=="True";
        Check(vm==(alpine?"worker":"bench")&&inv.Obj("instances").Obj(vm).Obj("run")!=null,"dedicated test guest running");
        var share=new SharedFiles(root,vm,disk,alpine);
        string top="QA-"+Guid.NewGuid().ToString("N").Substring(0,8);
        string folder=Path.Combine(root,top,"测试 照片");
        Directory.CreateDirectory(folder);
        string src=Path.Combine(folder,"春天 🌷.txt"),rel=top+"/测试 照片/春天 🌷.txt";
        string value="Violet 0.8.7\n中文 ✨ ' \" %$ &\r\n";
        File.WriteAllText(src,value+new string('v',131072));
        share.Prepare(new[]{Path.Combine(root,top)});
        Check(share.Upload.Keys.Single()==rel&&share.Download.Count==0,"dragged directory tree");
        var sent=share.Send(rel);
        Check(sent.S("guest_path")==share.Remote+rel,"relative shared destination");
        File.AppendAllText(src,"local change");
        bool rejected=false;
        try{share.Send(rel);}catch(InvalidOperationException){rejected=true;}
        Check(rejected,"duplicate refused in guest");
        var back=new SharedFiles(root,vm,disk,alpine);
        back.Prepare(null);
        Check(back.Download.Contains(rel),"guest directory listed");
        var result=back.Fetch(rel);
        Check(result.S("sha256")==sent.S("sha256")&&File.ReadAllText(result.S("path"))==value+new string('v',131072),"checksum and Unicode roundtrip");
        var repeat=new SharedFiles(root,vm,disk,alpine);
        repeat.Prepare(null);
        Check(!repeat.Download.Contains(rel)&&!repeat.Upload.ContainsKey(rel),"repeat skips existing file");
        if(!alpine){
            foreach(string text in new[]{value,new string('中',1024)}){
                Bridge.Call("android_clipboard_set",new{name=vm,if_disk_id=disk,text},vm);
                var actual=Bridge.Call("android_clipboard_get",new{name=vm,if_disk_id=disk},vm);
                Check(actual.S("text")==text,"Android clipboard exact UTF-8 "+Encoding.UTF8.GetByteCount(text));
            }
            bool tooLarge=false;
            try{Bridge.Call("android_clipboard_set",new{name=vm,if_disk_id=disk,text=new string('中',1025)},vm);}
            catch(InvalidOperationException){tooLarge=true;}
            Check(tooLarge,"clipboard length guard");
        }
    }
    static int Main(string[] args){
        try{
            if(args.Length==0)Local();
            else if(args.Length==2&&args[0]=="--isolated-share")ShareGuest(args[1]);
            else if(args.Length==3&&args[0].StartsWith("check-"))Guest(args[0],args[1],int.Parse(args[2]));
            else throw new ArgumentException("Expected check-<test instance> archive part-count");
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
