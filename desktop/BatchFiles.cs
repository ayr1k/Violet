using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

sealed class BatchFiles:IDisposable {
    public const long Limit=536870912;
    readonly string inbox;
    internal readonly List<string> Names=new List<string>();
    public BatchFiles(string root){
        inbox=Path.Combine(root,"inbox");
        if((File.GetAttributes(inbox)&FileAttributes.ReparsePoint)!=0)throw new IOException("inbox 不能是链接。");
    }
    public string Copy(Stream input,long length,bool apk){
        if(length<1||length>Limit)throw new InvalidDataException("每个文件须为 1 字节至 512 MiB。");
        string file=Guid.NewGuid().ToString("N")+(apk?".apk":".bin");
        using(var output=new FileStream(Path.Combine(inbox,file),FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            Names.Add(file);
            long remaining=length;
            if(apk){
                foreach(byte expected in new byte[]{80,75,3,4}){
                    if(input.ReadByte()!=expected)throw new InvalidDataException("APK 头部无效，可能已损坏或加密。");
                    output.WriteByte(expected);remaining--;
                }
            }
            var buf=new byte[65536];
            while(remaining>0){
                int read=input.Read(buf,0,(int)Math.Min(buf.Length,remaining));
                if(read==0)throw new InvalidDataException("文件被截断。");
                output.Write(buf,0,read);remaining-=read;
            }
            if(input.ReadByte()!=-1)throw new InvalidDataException("文件长度与声明不符。");
        }
        return file;
    }
    public void Dispose(){
        foreach(string file in Names){
            try{File.Delete(Path.Combine(inbox,file));}
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    public static Map Push(string root,string name,string disk,string src){
        using(var stage=new BatchFiles(root)){
            string file;
            using(var input=new FileStream(src,FileMode.Open,FileAccess.Read,FileShare.Read))
                file=stage.Copy(input,input.Length,false);
            return Bridge.Call("guest_push",new{name,file,filename=Path.GetFileName(src),if_disk_id=disk},name);
        }
    }
    static readonly HashSet<string> allowed=new HashSet<string>(
        ".txt .md .json .log .png .jpg .jpeg .webp .gif .bmp .heic .avif .mp3 .flac .wav .m4a .ogg .mp4 .mkv .webm .mov .pdf".Split(' '),
        StringComparer.OrdinalIgnoreCase);
    internal static bool SafeName(string leaf){
        if(leaf.Length==0||leaf.Length>150||leaf[0]=='.'||leaf.Trim()!=leaf||
           leaf.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
           leaf.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)||
           Regex.IsMatch(leaf,@"^(con|prn|aux|nul|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³]) *\.",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            return false;
        return allowed.Contains(Path.GetExtension(leaf));
    }
    // A received binary is already hash-verified. Rename only ordinary media or documents,
    // after an explicit desktop choice. The CLI always keeps its opaque .bin output.
    internal static string Publish(string root,string path,string guest){
        string folder=Path.GetFullPath(Path.Combine(root,"outbox"));
        if(!String.Equals(Path.GetDirectoryName(Path.GetFullPath(path)),folder,StringComparison.OrdinalIgnoreCase)||
           !Regex.IsMatch(Path.GetFileName(path),@"\A[0-9a-f]{32}\.bin\z")||
           (File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0||
           (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("无效的接收路径。");
        string leaf=guest.Substring(guest.LastIndexOf('/')+1);
        if(!SafeName(leaf))return path;
        string stem=Path.GetFileNameWithoutExtension(leaf),ext=Path.GetExtension(leaf);
        for(int i=1;i<=999;i++){
            string dest=Path.Combine(folder,i==1?leaf:stem+" ("+i+")"+ext);
            if(dest.Length>250)return path;
            try{File.Move(path,dest);return dest;}
            catch(IOException){if(!File.Exists(dest)&&!Directory.Exists(dest))return path;}
            catch(UnauthorizedAccessException){return path;}
        }
        return path;
    }
    public static Map Pull(string root,string name,string disk,string guest,bool keep){
        var result=Bridge.Call("guest_pull",new{name,guest_path=guest,if_disk_id=disk},name);
        if(keep)result["path"]=Publish(root,result.S("path"),guest);
        return result;
    }
}
