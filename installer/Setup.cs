using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
[assembly:AssemblyVersion("1.1.0.0")]
[assembly:AssemblyInformationalVersion("1.1.0")]

static class Setup {
    static string Hash(string path){
        using(var sha=SHA256.Create())using(var f=File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(f)).Replace("-","").ToLowerInvariant();
    }
    static Dictionary<string,string> Manifest(string path){
        var entries=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(!File.Exists(path))return entries;
        if(new FileInfo(path).Length>1048576)throw new InvalidDataException("清单过大。");
        foreach(var line in File.ReadAllLines(path)){
            var m=Regex.Match(line,@"^([0-9a-f]{64})  ((?:examples/)?[a-zA-Z0-9_-][a-zA-Z0-9_.-]*)$");
            if(!m.Success)throw new InvalidDataException("清单异常。");
            entries.Add(m.Groups[2].Value,m.Groups[1].Value);
        }
        return entries;
    }
    static void Plain(string path){
        if((File.Exists(path)||Directory.Exists(path))&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("请使用普通目录和文件，不能包含链接。");
    }
    static string Root(string path){
        string root=Path.GetFullPath(path).TrimEnd('\\');
        if(root.Length<4||root.StartsWith(@"\\")||!Path.IsPathRooted(path))throw new IOException("选择本机安装子目录。");
        for(var d=new DirectoryInfo(root);d!=null;d=d.Parent)Plain(d.FullName);
        Plain(Path.Combine(root,"data"));
        return root;
    }
    static VmTarget[] Running(string root){
        string state=Path.Combine(root,"data","state.json");
        Plain(state);
        if(!File.Exists(state))return new VmTarget[0];
        if(new FileInfo(state).Length>16777216)throw new InvalidDataException("实例清单过大。");
        var json=new JavaScriptSerializer{MaxJsonLength=16777216};
        return VmTarget.Read(json.Deserialize<Dictionary<string,object>>(File.ReadAllText(state)));
    }
    static void CheckPrograms(string root,bool includeEngine){
        foreach(var name in new[]{"VioletDesktop","VioletClassic","violet","qemu-system-x86_64"}){
            if(!includeEngine&&name=="qemu-system-x86_64")continue;
            foreach(var p in Process.GetProcessesByName(name))using(p){
                try{if(p.MainModule.FileName.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase))
                    throw new IOException(name=="VioletDesktop"?"Violet 仍在运行。请右键单击系统托盘中的 Violet，选择「关闭全部实例并退出」后重试。":"请先关闭此目录下的 "+name+"，再重试。");}
                catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
            }
        }
    }
    static void CheckIdle(string root){
        var targets=Running(root);
        if(targets.Length!=0)throw new IOException("仍在运行，请先关机或打开图形安装器处理。\n"+VmTarget.Describe(targets));
        CheckPrograms(root,true);
    }
    static async Task StopForUpdate(string root,VmTarget[] targets){
        // Never execute an old, potentially modified CLI from the selected directory.
        if(targets.Any(t=>t.Avd))throw new IOException("请先手动关闭 Android Emulator。");
        string work=Path.Combine(Path.GetTempPath(),"Violet-stop-"+Guid.NewGuid().ToString("N"));
        string exe=Path.Combine(work,"violet.exe");
        Directory.CreateDirectory(work);
        try{
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("VioletPayload"))
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Read))
            using(var input=zip.GetEntry("violet.exe").Open())
            using(var output=File.Open(exe,FileMode.CreateNew))input.CopyTo(output);
            await VmTarget.StopAsync(targets,(op,args)=>Bridge.Call(op,args,null,exe,Path.Combine(root,"data")));
            CheckIdle(root);
        }finally{File.Delete(exe);Directory.Delete(work);}
    }
    static void Change(string path,bool remove){
        string root=Root(path);
        string manifest=Path.Combine(root,"SHA256SUMS.txt");
        Plain(manifest);Plain(Path.Combine(root,"examples"));Plain(Path.Combine(root,"data"));
        if(remove&&!File.Exists(manifest))throw new IOException("此目录没有已安装的 Violet。");
        Directory.CreateDirectory(root);
        if(!File.Exists(manifest)&&!File.Exists(Path.Combine(root,"data","state.json"))&&Directory.EnumerateFileSystemEntries(root).Any(f=>!new[]{"runtime","data","examples"}.Contains(Path.GetFileName(f))))
            throw new IOException("请指定空目录或现有 Violet 安装目录。");
        CheckIdle(root);
        var old=Manifest(manifest);
        if(File.Exists(manifest)&&(!old.ContainsKey("violet.exe")||!old.ContainsKey("VioletDesktop.exe")))throw new IOException("无法确认原安装。");
        string work=Path.Combine(root,".setup-"+Guid.NewGuid().ToString("N")),stage=Path.Combine(work,"stage"),backup=Path.Combine(work,"backup");
        Directory.CreateDirectory(Path.Combine(stage,"examples"));Directory.CreateDirectory(Path.Combine(backup,"examples"));
        bool retain=false;
        try{
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("VioletPayload"))
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Read)){
                foreach(var entry in zip.Entries){
                    if(!Regex.IsMatch(entry.FullName,@"^(?:examples/)?[a-zA-Z0-9_-][a-zA-Z0-9_.-]*$"))throw new InvalidDataException();
                    using(var input=entry.Open())using(var output=File.Open(Path.Combine(stage,entry.FullName),FileMode.CreateNew))input.CopyTo(output);
                }
            }
            var files=Manifest(Path.Combine(stage,"SHA256SUMS.txt"));
            foreach(var pair in files)if(Hash(Path.Combine(stage,pair.Key))!=pair.Value)throw new InvalidDataException("安装包损坏。");
            // Only paths from this executable's embedded payload are ever replaced.
            var names=files.Keys.Concat(new[]{"SHA256SUMS.txt"}).ToList();
            foreach(var n in names){
                string target=Path.Combine(root,n);
                Plain(target);
                if(!File.Exists(target)||n=="SHA256SUMS.txt")continue;
                string sha=Hash(target),expected;
                if((old.TryGetValue(n,out expected)&&sha==expected)||sha==files[n])continue;
                throw new IOException("文件有本地修改，已保留。请备份后重试："+n);
            }
            var moved=new Stack<string>();var added=new Stack<string>();
            try{
                CheckIdle(root);
                if(!remove)Directory.CreateDirectory(Path.Combine(root,"examples"));
                foreach(var n in names){
                    string target=Path.Combine(root,n);
                    if(File.Exists(target)){
                        File.Move(target,Path.Combine(backup,n));moved.Push(n);
                    }
                    if(!remove){File.Move(Path.Combine(stage,n),target);added.Push(n);}
                }
            }catch{
                retain=true;
                foreach(var n in added)File.Move(Path.Combine(root,n),Path.Combine(stage,n));
                foreach(var n in moved)File.Move(Path.Combine(backup,n),Path.Combine(root,n));
                retain=false;throw;
            }
        }finally{if(!retain)Directory.Delete(work,true);}
    }
    static void ExclusiveChange(string root,bool remove){
        using(var mutex=new Mutex(false,@"Local\VioletSetup")){
            if(!mutex.WaitOne(0))throw new IOException("另一个安装程序正在运行。");
            try{Change(root,remove);}finally{mutex.ReleaseMutex();}
        }
    }
    static void Shortcut(string dir,bool remove,string folder){
        if(String.IsNullOrWhiteSpace(folder))return;
        string link=Path.Combine(folder,"Violet.lnk");
        string target=Path.Combine(dir,"VioletDesktop.exe");
        if(remove&&!File.Exists(link))return;
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic shortcut=shell.CreateShortcut(link);
        if(File.Exists(link)&&!string.Equals(shortcut.TargetPath,target,StringComparison.OrdinalIgnoreCase))return;
        if(remove){File.Delete(link);return;}
        shortcut.TargetPath=target;shortcut.WorkingDirectory=dir;shortcut.IconLocation=target+",0";shortcut.Save();
    }
    static Form Completion(Icon icon){
        var done=new Form{Text="Violet",Icon=icon,ClientSize=new Size(452,194),
            Font=new Font("Microsoft YaHei UI",10),BackColor=Color.FromArgb(249,247,255),
            StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,
            MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false};
        var open=new Button{Text="打开 Violet",DialogResult=DialogResult.OK,Left=298,Top=128,Width=130,Height=40,
            BackColor=Color.FromArgb(100,57,224),FlatStyle=FlatStyle.Flat,ForeColor=Color.White};
        var close=new Button{Text="完成",DialogResult=DialogResult.Cancel,Left=188,Top=128,Width=98,Height=40};
        done.Controls.AddRange(new Control[]{
            new PictureBox{Image=icon.ToBitmap(),SizeMode=PictureBoxSizeMode.CenterImage,Left=20,Top=23,Width=40,Height=40},
            new Label{Text="Violet 安装完成",Font=new Font(done.Font.FontFamily,17,FontStyle.Bold),Left=64,Top=26,AutoSize=true},
            new Label{Text="点击主窗口的 × 会收起到系统托盘。右键托盘图标可退出。",Left=22,Top=78,AutoSize=true},
            close,open});
        done.AcceptButton=open;done.CancelButton=close;
        return done;
    }
    static int Interactive(){
        Application.EnableVisualStyles();
        var form=new Form{Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath),Text="Violet   ·   1.1.0",ClientSize=new Size(554,264),Font=new Font("Microsoft YaHei UI",10),
            BackColor=Color.FromArgb(249,247,255),StartPosition=FormStartPosition.CenterScreen,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false};
        var path=new TextBox{Left=24,Top=105,Width=418,Text=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Violet")};
        var pick=new Button{Text="浏览…",Left=450,Top=102,Width=80,Height=32};
        pick.Click+=(s,e)=>{using(var dlg=new FolderBrowserDialog{Description="选择空文件夹或现有 Violet 目录"})if(dlg.ShowDialog()==DialogResult.OK)path.Text=dlg.SelectedPath;};
        var shortcut=new CheckBox{Text="创建桌面快捷方式",Checked=true,AutoSize=true,Left=24,Top=151};
        var install=new Button{Text="安装 / 升级",Left=392,Top=201,Width=138,Height=40,BackColor=Color.FromArgb(100,57,224),FlatStyle=FlatStyle.Flat,ForeColor=Color.White};
        var remove=new Button{Text="卸载程序",Left=24,Top=201,Width=120,Height=40};
        form.Controls.AddRange(new Control[]{new Label{Text="安装 Violet",Font=new Font(form.Font.FontFamily,18,FontStyle.Bold),Left=20,Top=16,AutoSize=true},
            new Label{Text="新安装不附带实例。升级或卸载会保留镜像、磁盘和运行引擎。",Left=22,Top=65,AutoSize=true},path,pick,shortcut,install,remove});
        bool working=false;
        form.FormClosing+=(s,e)=>{if(working)e.Cancel=true;};
        Action<bool> go=async erase=>{
            if(erase&&MessageBox.Show("卸载此目录中的 Violet？所有实例、镜像和运行引擎都会保留。","Violet",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            try{
                string root=Root(path.Text);
                CheckPrograms(root,false);
                var targets=Running(root);
                if(targets.Length>0&&MessageBox.Show(form,"检测到后台实例，关机后继续吗？\n"+VmTarget.Describe(targets),
                    "Violet",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                working=true;form.UseWaitCursor=true;
                path.Enabled=pick.Enabled=shortcut.Enabled=install.Enabled=remove.Enabled=false;
                if(targets.Length>0){
                    form.Text="Violet   ·   等待实例关机…";
                    await StopForUpdate(root,targets);
                }
                form.Text="Violet   ·   正在处理文件…";
                ExclusiveChange(root,erase);
                try{
                    Shortcut(root,erase,Environment.GetFolderPath(Environment.SpecialFolder.Programs));
                    if(erase||shortcut.Checked)Shortcut(root,erase,Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
                }catch(Exception e){MessageBox.Show("快捷方式处理失败："+e.Message);}
                working=false;
                form.UseWaitCursor=false;
                if(erase)MessageBox.Show(form,"程序已卸载，用户数据已保留。","Violet");
                else using(var done=Completion(form.Icon)){
                    form.Text="Violet   ·   1.1.0";
                    if(done.ShowDialog(form)==DialogResult.OK){
                        try{Process.Start(new ProcessStartInfo(Path.Combine(root,"VioletDesktop.exe")){WorkingDirectory=root,UseShellExecute=false});}
                        catch(Exception e){MessageBox.Show(form,"已安装，但未能打开 Violet。请从安装目录启动。\n"+e.Message);}
                    }
                }
                form.Close();
            }catch(Exception ex){MessageBox.Show(ex.Message,"Violet");}finally{
                working=false;
                if(!form.IsDisposed){
                    form.UseWaitCursor=false;form.Text="Violet   ·   1.1.0";
                    path.Enabled=pick.Enabled=shortcut.Enabled=install.Enabled=remove.Enabled=true;
                }
            }
        };
        install.Click+=(s,e)=>go(false);remove.Click+=(s,e)=>go(true);Application.Run(form);return 0;
    }
    [STAThread]static int Main(string[] args){
        if(args.Length==0)return Interactive();
        bool upgrade=args.Length==3&&args[0]=="--upgrade";
        try{
            if(upgrade){
                try{using(var p=Process.GetProcessById(int.Parse(args[2])))if(!p.WaitForExit(30000))throw new IOException("管理器仍在运行。");}
                catch(ArgumentException){}
            }else if(args.Length!=2||(args[0]!="--install"&&args[0]!="--remove"))return 2;
            ExclusiveChange(args[1],args[0]=="--remove");
            if(upgrade)Process.Start(Path.Combine(args[1],"VioletDesktop.exe"));
            return 0;
        }catch(Exception ex){if(upgrade)MessageBox.Show(ex.Message,"Violet");else Console.Error.WriteLine(ex.Message);return 1;}
    }
}
