using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

// Pin the manager and its companion engine together for subsequent cold starts.
static class VioLocal {
    internal static string Digest(string exe){
        if(string.IsNullOrEmpty(exe)||!Regex.IsMatch(exe,@"\A[A-Za-z]:\\")||exe.IndexOf(':',2)>=0||
           !string.Equals(Path.GetFileName(exe),"VioDroid.exe",StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择本机磁盘上的 VioDroid.exe。");
        exe=Path.GetFullPath(exe);
        var drive=new DriveInfo(Path.GetPathRoot(exe));
        if(drive.DriveType!=DriveType.Fixed&&drive.DriveType!=DriveType.Removable)
            throw new IOException("VioDroid 仅支持本机磁盘。");
        string dir=Path.GetDirectoryName(exe);
        for(var d=new DirectoryInfo(dir);d!=null;d=d.Parent)
            if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("请直接选择原始文件，不要使用链接目录。");
        string engine=Path.Combine(dir,"violet.exe");
        foreach(var f in new[]{exe,engine}){
            if(!File.Exists(f)||(File.GetAttributes(f)&FileAttributes.ReparsePoint)!=0||
                new FileInfo(f).Length<1024||new FileInfo(f).Length>128L*1024*1024)
                throw new IOException("程序不完整，请从已解压的 VioDroid 目录选择程序，并保留配套的 violet.exe。");
        }
        var v=FileVersionInfo.GetVersionInfo(exe);
        if(v.ProductName!="VioDroid"||v.FileMajorPart!=1)throw new IOException("需要支持本地接口 v1 的 VioDroid 1.x。");
        using(var sha=SHA256.Create())using(var a=File.OpenRead(exe))using(var b=File.OpenRead(engine))
            return BitConverter.ToString(sha.ComputeHash(sha.ComputeHash(a).Concat(sha.ComputeHash(b)).ToArray())).Replace("-","");
    }
    internal static void VerifyStartup(string path,string expected){
        if(string.IsNullOrEmpty(expected)||Digest(path)!=expected)
            throw new IOException("请重新选择并确认本地 VioDroid.exe。");
        if(FileVersionInfo.GetVersionInfo(path).FileMinorPart<1)
            throw new IOException("请先升级到 VioDroid 1.1。");
    }
    internal static ProcessStartInfo ColdStart(string path,string expected,VioContract.Request request){
        if(VioContract.Validate(request)!=null||!new[]{"show","start","open","shortcut","install-picker"}.Contains(request.action))
            throw new IOException("此操作需要已连接的本地管理器。");
        if(string.IsNullOrEmpty(path)||string.IsNullOrEmpty(expected))throw new IOException("未连接管理器，请先选择本地程序。");
        if(Digest(path)!=expected)throw new IOException("程序或引擎已更换，请重新选择并确认本地程序。");
        if(request.action=="shortcut"){
            var v=FileVersionInfo.GetVersionInfo(path);
            if(v.FileMinorPart<1||(v.FileMinorPart==1&&v.FileBuildPart<8))
                throw new IOException("请先升级到 VioDroid 1.1.8 并重新关联。");
        }
        string args=request.action=="show"?"":"--"+request.action;
        if(request.action=="open"||request.action=="shortcut")args+=" "+request.package+" "+request.disk;
        return new ProcessStartInfo(path,args){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(path)};
    }
    internal static bool Compatible(VioContract.Reply r){
        return r!=null&&r.protocol==VioContract.Version&&r.code=="ok"&&r.version!=null&&r.version.StartsWith("1.",StringComparison.Ordinal)
            &&r.capabilities!=null&&r.capabilities.Contains("status");
    }
}
