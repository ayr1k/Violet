using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

// Keep the original handles open from inspection through confirmation. Archive member
// names are display strings only. Neither the archive nor the guest chooses a host path.
sealed class PackagePlan : IDisposable {
    sealed class Part {
        internal string Title;
        internal long Size;
        internal Func<Stream> Open;
    }
    readonly List<FileStream> sources=new List<FileStream>();
    readonly List<Part> parts=new List<Part>();
    ZipArchive archive;
    public string[] Titles {get{return parts.Select(p=>p.Title).ToArray();}}
    public long Total {get{return parts.Sum(p=>p.Size);}}
    public bool Universal {get;private set;}
    public static bool IsApk(string path){return String.Equals(Path.GetExtension(path),".apk",StringComparison.OrdinalIgnoreCase);}
    public static bool IsBundle(string path){
        return new[]{".xapk",".apks",".apkm"}.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase);
    }
    public static bool IsPackage(string path){return IsApk(path)||IsBundle(path);}
    static void CheckDirectory(Stream file,bool apk=false){
        // Bound the outer ZIP directory before ZipArchive allocates an object per entry.
        if(file.Length<22||file.Length>2147483648L)throw new InvalidDataException("应用包大小异常，上限为 2 GiB。");
        var tail=new byte[(int)Math.Min(65557L,file.Length)];
        file.Position=file.Length-tail.Length;
        for(int at=0;at<tail.Length;){
            int n=file.Read(tail,at,tail.Length-at);
            if(n==0)throw new EndOfStreamException();
            at+=n;
        }
        for(int i=tail.Length-22;i>=0;i--){
            if(BitConverter.ToUInt32(tail,i)!=0x06054b50||i+22+BitConverter.ToUInt16(tail,i+20)!=tail.Length)continue;
            int count=BitConverter.ToUInt16(tail,i+10);
            long size=BitConverter.ToUInt32(tail,i+12),offset=BitConverter.ToUInt32(tail,i+16);
            if(BitConverter.ToUInt32(tail,i+4)!=0||count<1||count>(apk?32768:1024)||BitConverter.ToUInt16(tail,i+8)!=count||
               size>(apk?8388608:2097152)||offset+size!=file.Length-tail.Length+i)
                throw new InvalidDataException("不支持分卷、ZIP64 或目录过大的应用包。");
            file.Position=0;return;
        }
        throw new InvalidDataException("无法识别应用包，请确认文件完整且未加密。");
    }
    readonly SortedSet<string> abis=new SortedSet<string>(StringComparer.Ordinal);
    public bool IncompleteScan {get;private set;}
    public string[] Abis {get{return abis.ToArray();}}
    public bool ArmOnly {get{return !IncompleteScan&&abis.Count>0&&abis.All(a=>a=="arm64-v8a"||a=="armeabi-v7a"||a=="armeabi");}}
    // Read library paths only. Nested archives have a bounded decompression budget;
    // lack of a reliable answer is not an install failure.
    void Libraries(Stream stream){
        CheckDirectory(stream,true);
        using(var apk=new ZipArchive(stream,ZipArchiveMode.Read,true)){
            foreach(var e in apk.Entries){
                if(!e.FullName.StartsWith("lib/",StringComparison.Ordinal)||!e.FullName.EndsWith(".so",StringComparison.Ordinal))continue;
                string[] path=e.FullName.Split('/');
                if(path.Length==3&&Regex.IsMatch(path[1],@"\A[a-z0-9_-]{1,24}\z"))abis.Add(path[1]);
            }
        }
    }
    void Scan(){
        long budget=64L*1024*1024;
        foreach(var part in parts){
            try{
                if(archive==null){
                    var source=part.Open();
                    try{Libraries(source);}finally{source.Position=0;}
                }else{
                    if(part.Size>budget||part.Size>32*1024*1024){IncompleteScan=true;continue;}
                    budget-=part.Size;
                    using(var stream=part.Open()){
                        byte[] data=new byte[(int)part.Size];
                        for(int at=0;at<data.Length;){
                            int read=stream.Read(data,at,data.Length-at);
                            if(read==0)throw new EndOfStreamException();
                            at+=read;
                        }
                        if(stream.ReadByte()!=-1)throw new InvalidDataException();
                        using(var inner=new MemoryStream(data,false))Libraries(inner);
                    }
                }
            }catch(InvalidDataException){IncompleteScan=true;}
            catch(IOException){IncompleteScan=true;}
            catch(NotSupportedException){IncompleteScan=true;}
        }
    }
    public string Advice(bool bliss){
        if(IncompleteScan)return "部分应用包未能完整识别架构，请核对分包版本。";
        if(ArmOnly)return bliss?"仅包含 ARM 库，需要系统转译。部分游戏或图形功能可能无法运行。":"仅包含 ARM 库，当前系统可能无法加载。建议使用 x86 版本或在 Android 13 上尝试。";
        if(abis.Contains("x86")||abis.Contains("x86_64"))return "包含 x86 系列原生库，仍需满足应用的系统版本要求。";
        return abis.Count==0?"未发现标准目录下的原生库，安装结果以 Android 为准。":"未发现 x86 系列原生库，请核对设备支持的架构。";
    }
    static string Member(string path){
        if(path.Length>512||path.Contains("\\")||path.Contains(":")||path.StartsWith("/")||
           path.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)||
           path.TrimEnd('/').Split('/').Any(p=>p.Length==0||p=="."||p==".."||p.EndsWith(" ")||p.EndsWith(".")))
            throw new InvalidDataException("应用包包含不安全的文件名。");
        return path;
    }
    void ReadBundle(FileStream file){
        CheckDirectory(file);
        archive=new ZipArchive(file,ZipArchiveMode.Read,true);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries=new List<ZipArchiveEntry>();
        foreach(var e in archive.Entries){
            string path=Member(e.FullName);
            if(!seen.Add(path))throw new InvalidDataException("应用包内有重复路径。");
            if(path.EndsWith(".obb",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("此应用包含 OBB 数据，暂不支持自动导入。未安装任何 APK。");
            if(IsApk(path))entries.Add(e);
        }
        var universal=entries.Where(e=>String.Equals(e.FullName,"universal.apk",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(universal.Length==1){entries=universal.ToList();Universal=true;}
        if(entries.Count<1||entries.Count>32)throw new InvalidDataException("应用包须包含 1 至 32 个 APK，或一个 universal.apk。");
        if(entries.Count>1){
            if(entries.Select(e=>Path.GetDirectoryName(e.FullName)).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=1||
               entries.Any(e=>Regex.IsMatch(e.FullName,@"(^|/)(standalone[s]?/|standalone[-_])",RegexOptions.IgnoreCase)))
                throw new InvalidDataException("应用包中有多组变体，请选择一个通用 APK 或手动选择匹配的分包。");
        }
        foreach(var e in entries.OrderBy(e=>String.Equals(e.Name,"base.apk",StringComparison.OrdinalIgnoreCase)?0:1)){
            var entry=e;
            Add(e.FullName,e.Length,()=>entry.Open());
        }
        if(Total>2147483648L)throw new InvalidDataException("解包后的 APK 总大小超过 2 GiB。");
    }
    void Add(string title,long size,Func<Stream> open){
        if(size<4||size>BatchFiles.Limit)throw new InvalidDataException("单个 APK 须完整且不超过 512 MiB。");
        parts.Add(new Part{Title=title,Size=size,Open=open});
    }
    public static PackagePlan Inspect(string[] files){
        var plan=new PackagePlan();
        try{
            bool bundle=files.Length==1&&IsBundle(files[0]);
            if(files.Length<1||files.Length>32||(!bundle&&!files.All(IsApk))||
                files.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length)
                throw new InvalidDataException("请选择一个应用包，或同一个应用的 1 至 32 个不同 APK。");
            foreach(string path in files){
                var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                plan.sources.Add(file);
                if(bundle)plan.ReadBundle(file);
                else plan.Add(Path.GetFileName(path),file.Length,()=>file);
            }
            plan.Scan();
            return plan;
        }catch{plan.Dispose();throw;}
    }
    public Map Install(string root,string name,string disk,bool start,Action<string> report){
        using(var stage=new BatchFiles(root)){
            int index=0;
            foreach(var part in parts){
                report("正在校验应用包    "+(++index)+" / "+parts.Count);
                using(var input=part.Open())stage.Copy(input,part.Size,true);
            }
            if(start){
                report("正在启动 "+name+"…");
                Bridge.Call("instance_start",new{name,display="embedded",if_disk_id=disk});
            }
            report("正在等待 Android 就绪…");
            Bridge.Call("android_wait",new{name,timeout=120,if_disk_id=disk},name);
            report("正在安装到 "+name+"…");
            string[] files=stage.Names.ToArray();
            return files.Length==1?Bridge.Call("apk_install",new{name,file=files[0],if_disk_id=disk},name):
                Bridge.Call("apk_install_set",new{name,files,if_disk_id=disk},name);
        }
    }
    public void Dispose(){
        try{if(archive!=null)archive.Dispose();}
        finally{foreach(var f in sources)f.Dispose();}
    }
}
