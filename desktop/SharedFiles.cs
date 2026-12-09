using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

// A share belongs to the system disk, even if its display name is reused.
// No background watcher, network service or host directory mount.
sealed class SharedFiles {
    internal readonly string Local,Remote;
    readonly string root,name,disk;
    internal readonly Dictionary<string,string> Upload=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    internal readonly List<string> Download=new List<string>();
    internal int Skipped;
    int scanned;
    long bytes;
    public SharedFiles(string root,string name,string disk,bool alpine,bool linux=false){
        if(!Regex.IsMatch(disk,@"\A[a-f0-9]{32}\z"))throw new InvalidDataException("系统盘标识无效。");
        this.root=root;this.name=name;this.disk=disk;
        Local=Child(Child(root,"shared"),disk);
        Remote=linux?"/Violet/Shared/":alpine?"/root/Violet/Shared/":"/sdcard/Download/Violet/Shared/";
    }
    static void Plain(string path){
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("无法共享链接或重解析点。");
    }
    static string Child(string parent,string part){
        Plain(parent);
        string path=Path.Combine(parent,part);
        Directory.CreateDirectory(path);
        Plain(path);return path;
    }
    internal static bool Valid(string path){
        var parts=path.Split('/');
        return parts.Length<=16&&Encoding.UTF8.GetByteCount(path)<=768&&parts.All(p=>
            p.Length>0&&p[0]!='.'&&p.Trim()==p&&!p.EndsWith(".")&&Encoding.UTF8.GetByteCount(p)<=200&&
            p.IndexOfAny(Path.GetInvalidFileNameChars())<0&&!p.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)&&
            !Regex.IsMatch(p,@"^(con|prn|aux|nul|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³]) *(\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant));
    }
    void Scan(string source,string relative){
        if(++scanned>4096)throw new InvalidDataException("目录项目过多，请分批发送。");
        var attrs=File.GetAttributes(source);
        if(!Valid(relative)||(attrs&(FileAttributes.Hidden|FileAttributes.System|FileAttributes.ReparsePoint))!=0){Skipped++;return;}
        if((attrs&FileAttributes.Directory)!=0){
            foreach(var p in Directory.EnumerateFileSystemEntries(source))Scan(p,relative+"/"+Path.GetFileName(p));
            return;
        }
        long size=new FileInfo(source).Length;
        if(size<1||size>BatchFiles.Limit){Skipped++;return;}
        if(Upload.ContainsKey(relative))throw new InvalidDataException("存在同名的拖入项目，请分批发送。");
        Upload.Add(relative,source);
    }
    internal void Plan(string[] dropped,IEnumerable<string> remote){
        var existing=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string file in remote){
            if(!Valid(file)){Skipped++;continue;}
            if(!existing.Add(file))throw new InvalidDataException("客户机中有仅大小写不同的同名路径，请先重命名。");
        }
        foreach(string path in dropped??Directory.EnumerateFileSystemEntries(Local))
            Scan(path,Path.GetFileName(path));
        foreach(string file in existing){
            if(Upload.Remove(file)){Skipped++;continue;}
            if(dropped!=null)continue;
            string dst=Path.Combine(Local,file.Replace('/','\\'));
            if(!BatchFiles.SafeName(Path.GetFileName(dst))||dst.Length>248||File.Exists(dst)||Directory.Exists(dst)){Skipped++;continue;}
            Download.Add(file);
        }
        foreach(var p in Upload.Values)bytes+=new FileInfo(p).Length;
        if(Upload.Count+Download.Count>256||bytes>2147483648L)throw new InvalidDataException("每次最多补齐 256 个文件，发送总量不超过 2 GiB。请分批操作。");
    }
    public void Prepare(string[] dropped){
        var index=Bridge.Call("guest_share_list",new{name,if_disk_id=disk},name);
        Plan(dropped,index.Items("paths").Cast<string>());
    }
    public Map Send(string relative){
        string source=Upload[relative];
        Plain(source);
        for(var d=Directory.GetParent(source);d!=null;d=d.Parent)Plain(d.FullName);
        using(var stage=new BatchFiles(root)){
            string file;
            using(var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read))
                file=stage.Copy(input,input.Length,false);
            return Bridge.Call("guest_share_push",new{name,file,relative,if_disk_id=disk},name);
        }
    }
    public Map Fetch(string relative){
        if(!Download.Contains(relative)||!Valid(relative))throw new InvalidDataException("无效的共享路径。");
        var parts=relative.Split('/');
        string dir=Child(Child(root,"shared"),disk);
        for(int j=0;j<parts.Length-1;j++)dir=Child(dir,parts[j]);
        string dst=Path.Combine(dir,parts.Last());
        var r=BatchFiles.Pull(root,name,disk,Remote+relative,false);
        // Publish only after the CLI has verified SHA-256. A collision keeps the
        // opaque download in outbox and never overwrites a local edit.
        for(var d=new DirectoryInfo(dir);d!=null;d=d.Parent)Plain(d.FullName);
        File.Move(r.S("path"),dst);
        r["path"]=dst;
        return r;
    }
}
