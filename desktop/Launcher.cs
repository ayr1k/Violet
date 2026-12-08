using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Shell {
    string[] pendingLaunch;
    string DiskId(string name){return Vols.Obj(name+"-os").S("id");}
    static void ValidateApp(string name,string package,string id){
        if(!Regex.IsMatch(name,@"\A[a-z0-9_-]{1,40}\z")||!Regex.IsMatch(package,@"\A[A-Za-z0-9_.]{1,220}\z")||!package.Contains(".")||!Regex.IsMatch(id,@"\A[0-9a-f]{32}\z"))
            throw new InvalidDataException("应用或实例标识无效。");
    }
    async void OpenApp(string name,string package,string id){
        if(busy||androidBusy){message.Text="正在处理上一项操作，请稍后重试。";return;}
        try{
            ValidateApp(name,package,id);
            if(!Persistent(name)||DiskId(name)!=id)throw new InvalidOperationException("原实例已移除或磁盘已更换。请从应用页重新创建快捷方式。");
            if(Paused(name))throw new InvalidOperationException("请先恢复已暂停的实例。");
            busy=true;pane.IsEnabled=false;
            message.Text=(Running(name)?"正在打开 ":"正在启动 "+name+" 并打开 ")+AppLabel(package)+"…";
            var result=await Task.Run(()=>Bridge.Call("app_open",new{name,package,disk_id=id},name));
            state=await Task.Run(()=>Bridge.Call("inventory"));
            appVm=name;ShowInstance(name);
            if(result.S("confirmed")!="True")message.Text="已发送启动请求。请在 Android 内查看权限提示或应用状态。";
        }catch(Exception e){message.Text="未能打开应用。";Error(e);}
        finally{busy=false;pane.IsEnabled=true;}
    }
    static string DisplayLabel(Map app){
        string s=app.S("label");
        return string.IsNullOrWhiteSpace(s)?AppLabel(app.S("package")):s;
    }
    static BitmapImage AppBitmap(Map app){
        string png=app.S("icon_png");
        if(png.Length==0||png.Length>32768)return null;
        try{
            var data=Convert.FromBase64String(png);
            using(var ms=new MemoryStream(data)){
                var icon=new BitmapImage();
                icon.BeginInit();icon.StreamSource=ms;icon.CacheOption=BitmapCacheOption.OnLoad;
                icon.DecodePixelWidth=72;icon.DecodePixelHeight=72;icon.EndInit();icon.Freeze();return icon;
            }
        }catch(Exception){return null;}
    }
    string CatalogPath(string name){
        return Path.Combine(RootPath,"catalog",DiskId(name)+".json");
    }
    static Map CachedApps(string path){
        if(!File.Exists(path)||new FileInfo(path).Length>12582912)return null;
        return new JavaScriptSerializer{MaxJsonLength=12582912}.Deserialize<Map>(File.ReadAllText(path));
    }
    static void CacheApps(string path,Map catalog){
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(tmp,new JavaScriptSerializer{MaxJsonLength=12582912}.Serialize(catalog));
            if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
        }catch(IOException){}catch(UnauthorizedAccessException){}
        finally{try{if(File.Exists(tmp))File.Delete(tmp);}catch(IOException){}}
    }
    void DesktopLink(string name,Map app){
        try{
            string folder=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var path=WriteShortcut(folder,name,app);
            message.Text="快捷方式已保存在桌面    "+Path.GetFileName(path);
        }catch(Exception e){Error(e);}
    }
    string WriteShortcut(string folder,string name,Map app){
        string pkg=app.S("package"),id=DiskId(name);
        ValidateApp(name,pkg,id);
        if(string.IsNullOrWhiteSpace(folder)||!Directory.Exists(folder))throw new IOException("桌面目录不可用。");
        string title=new string(DisplayLabel(app).Where(c=>char.IsLetterOrDigit(c)||c==' '||c=='-'||c=='_').Take(48).ToArray()).Trim();
        if(title.Length==0)title="Android";
        string stem=Path.Combine(folder,title+" ("+name+")");
        string path=stem+".lnk";
        for(int index=2;File.Exists(path);index++)path=stem+" "+index+".lnk";
        string exe=Assembly.GetExecutingAssembly().Location;
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
        string scratch=Path.Combine(folder,"Violet-"+Guid.NewGuid().ToString("N")+".lnk");
        try{
            dynamic link=shell.CreateShortcut(scratch);
            link.TargetPath=exe;link.WorkingDirectory=Path.GetDirectoryName(exe);
            link.Arguments="--launch "+name+" "+pkg+" "+id;
            link.Description="Violet · "+name+" · "+pkg;
            var image=AppBitmap(app);
            if(image!=null){
                string directory=Path.Combine(RootPath,"catalog",id);
                Directory.CreateDirectory(directory);
                string icon=Path.Combine(directory,SafeIconName(pkg)+".ico");
                using(var mem=new MemoryStream()){
                    var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(image));enc.Save(mem);
                    using(var f=new BinaryWriter(File.Create(icon))){
                        f.Write(new byte[]{0,0,1,0,1,0,72,72,0,0,1,0,32,0});f.Write((int)mem.Length);f.Write(22);f.Write(mem.ToArray());
                    }
                }
                link.IconLocation=icon+",0";
            }
            link.Save();File.Move(scratch,path);
        }finally{if(File.Exists(scratch))File.Delete(scratch);}
        return path;
    }
    static string SafeIconName(string package){
        using(var sha=System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(package))).Replace("-","").Substring(0,32);
    }
}
