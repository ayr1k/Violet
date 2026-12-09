using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;

// Only the embedded public key may authorize a setup file. Both paths use identical checks.
sealed class ReleaseFeed {
    public string keyId{get;set;}
    public string version{get;set;}
    public string file{get;set;}
    public string sha256{get;set;}
    public string signature{get;set;}
    // Beta N precedes the stable release with the same three-part version.
    internal static Version Order(string text){
        var m=System.Text.RegularExpressions.Regex.Match(text??"",@"\A(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})(?:b([1-9][0-9]{0,3}))?\z");
        if(!m.Success)throw new InvalidDataException("更新版本格式不正确。");
        return new Version(int.Parse(m.Groups[1].Value),int.Parse(m.Groups[2].Value),int.Parse(m.Groups[3].Value),
            m.Groups[4].Success?int.Parse(m.Groups[4].Value):10000);
    }
    static string Source(string root,string name){
        Uri uri;
        if(Uri.TryCreate(root,UriKind.Absolute,out uri)&&uri.Scheme=="https"&&uri.Query==""&&uri.Fragment=="")
            return root.TrimEnd('/')+"/"+name;
        if(!Path.IsPathRooted(root)||root.StartsWith(@"\\")||Path.GetPathRoot(root).Length!=3)
            throw new InvalidDataException("更新源应为 HTTPS 地址或本地目录的绝对路径。");
        return Path.Combine(root,name);
    }
    public static ReleaseFeed Read(string root){
        using(var buffer=new MemoryStream()){
            Media.Transfer(Source(root,"Violet-update.json"),buffer,65536,CancellationToken.None,n=>{});
            var r=new JavaScriptSerializer().Deserialize<ReleaseFeed>(Encoding.UTF8.GetString(buffer.ToArray()));
            if(r==null)throw new InvalidDataException("更新清单不完整。");
            var order=Order(r.version);
            if(r.file!="Violet-"+r.version+(order.Major==0&&order.Revision==10000?"-dev":"")+"-setup-x64.exe"||r.sha256==null||r.sha256.Length!=64||String.IsNullOrEmpty(r.signature))
                throw new InvalidDataException("更新清单不完整。");
            if(r.keyId!=null&&r.keyId!="v2")throw new InvalidDataException("未知的更新签名密钥。");
            using(var rsa=new RSACryptoServiceProvider()){
                rsa.PersistKeyInCsp=false;
                using(var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(r.keyId=="v2"?"UpdateKey2":"UpdateKey")))rsa.FromXmlString(reader.ReadToEnd());
                if(!rsa.VerifyData(Encoding.UTF8.GetBytes(r.version+"\n"+r.file+"\n"+r.sha256),"SHA256",Convert.FromBase64String(r.signature)))
                    throw new InvalidDataException("更新清单签名无效。");
            }
            return r;
        }
    }
    public string Stage(string root){
        string dir=Path.Combine(Path.GetTempPath(),"Violet-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path=Path.Combine(dir,file);
        try{
            using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
                Media.Transfer(Source(root,file),f,256L*1024*1024,CancellationToken.None,n=>{});
                f.Position=0;
                using(var sha=SHA256.Create())
                    if(BitConverter.ToString(sha.ComputeHash(f)).Replace("-","").ToLowerInvariant()!=sha256)
                        throw new InvalidDataException("更新包校验失败。");
            }
            return path;
        }catch{if(File.Exists(path))File.Delete(path);Directory.Delete(dir);throw;}
    }
}
partial class Shell {
    bool updating;
    void UpdateOptions(){
        var f=new Form(this,"版本更新","保存并检查");
        var source=f.Field("更新目录 · HTTPS 或本地路径",prefs.UpdateSource??"");
        var automatic=f.Pick("启动时检查",new[]{"关闭","自动检查，安装前确认"});
        automatic.SelectedIndex=prefs.AutoCheck?1:0;
        f.Hint("当前版本 1.1.1。选择包含 Violet-update.json 的目录。留空关闭检查。仅接受由本项目签名的更新。");
        if(f.ShowDialog()!=true)return;
        prefs.UpdateSource=source.Text.Trim();prefs.AutoCheck=prefs.UpdateSource!=""&&automatic.SelectedIndex==1;
        SavePreferences();CheckUpdates(false);
    }
    async void CheckUpdates(bool quiet){
        if(updating)return;
        string source=prefs.UpdateSource;
        if(string.IsNullOrWhiteSpace(source)){if(!quiet)message.Text="未设置更新源。";return;}
        updating=true;
        try{
            if(!quiet)message.Text="正在检查更新…";
            var r=await Task.Run(()=>ReleaseFeed.Read(source));
            if(ReleaseFeed.Order(r.version)<=ReleaseFeed.Order("1.1.1")){if(!quiet)message.Text="当前已是最新版本。";return;}
            if(!IsLoaded||inTray)return;
            if(exiting||exchangeActive||busy||androidBusy||jobBusy){message.Text="发现 "+r.version+"，请先完成当前操作。";return;}
            if(MessageBox.Show(this,"下载并安装 Violet "+r.version+"？安装时将关闭管理器，保留实例和镜像。","Violet",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            message.Text="正在获取并校验安装包…";
            string exe=await Task.Run(()=>r.Stage(source));
            if(!IsLoaded||inTray||exiting||!await PrepareExit(true))return;
            Process.Start(new ProcessStartInfo(exe,"--upgrade \""+AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\')+"\" "+Process.GetCurrentProcess().Id){UseShellExecute=false});
            exitApproved=true;Close();
        }catch(Exception e){if(quiet)message.Text="更新检查失败，请在设置中重试。";else Error(e);}
        finally{updating=false;}
    }
}
