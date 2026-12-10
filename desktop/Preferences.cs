using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Shell {
    public sealed class Preferences {
        public bool WindowsButtons {get;set;}
        public bool ExitOnClose {get;set;}
        public bool ToolsOnSide {get;set;}
        public bool HideMetrics {get;set;}
        public List<string> Toolbar {get;set;}
        public bool ListView {get;set;}
        public List<string> InstanceOrder {get;set;}
        public bool Light {get;set;}
        public bool Compact {get;set;}
        public bool FullStream {get;set;}
        public List<string> OriginalResolutionDisks {get;set;}
        public string VioPath {get;set;}
        public string VioDigest {get;set;}
        public string UpdateSource {get;set;}
        public bool AutoCheck {get;set;}
        public bool DemandFrames {get;set;}
        public int Limit {get;set;}
        public int RecordingRate {get;set;}
        public List<string> Pins {get;set;}
        public List<WindowPin> WindowPins {get;set;}
        public Preferences(){Toolbar=DefaultToolbar();RecordingRate=12;Pins=new List<string>();OriginalResolutionDisks=new List<string>();}
    }
    Preferences prefs=new Preferences();
    string preferencesPath;
    void LoadPreferences(){
        string path=Path.Combine(RootPath,"desktop.json");
        if(preferencesPath==path)return;
        preferencesPath=path;
        try{
            if(!File.Exists(path)||new FileInfo(path).Length>1048576)return;
            var data=new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(path));
            if(data!=null&&data.Pins!=null&&new[]{0,30,60}.Contains(data.Limit)){
                if(data.OriginalResolutionDisks==null)data.OriginalResolutionDisks=new List<string>();
                prefs=data;
            }
        }catch(Exception){message.Text="显示偏好无法读取，已使用默认值。";}
    }
    void SavePreferences(){
        string tmp=preferencesPath+"."+Guid.NewGuid().ToString("N");
        try{
            File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(prefs));
            if(File.Exists(preferencesPath))File.Replace(tmp,preferencesPath,null);
            else File.Move(tmp,preferencesPath);
        }catch(Exception e){Error(e);}
        finally{try{if(File.Exists(tmp))File.Delete(tmp);}catch(IOException){}}
    }
    void DisplayOptions(){
        var f=new Form(this,"内嵌显示");
        string disk=page==1?AndroidDisplayDisk(active):"";
        bool original=disk!=""&&prefs.OriginalResolutionDisks.Contains(disk);
        bool wasLight=prefs.Light&&!original;
        var quality=f.Pick("像素格式",new[]{"标准 · 默认 32 位，Android 13 连续显示为 24 位","轻量 · 16 位 RGB565"});
        quality.SelectedIndex=wasLight?1:0;
        var stream=f.Pick("Android 13 画面传输",new[]{"均衡 · 长边最高 1280","流畅 · 长边最高 960","原始分辨率 · 最高 4K","兼容 · 按需取帧 / RFB"});
        int source=original?2:prefs.DemandFrames?3:prefs.Compact?1:prefs.FullStream?2:0;
        stream.SelectedIndex=source;
        stream.IsEnabled=!wasLight;
        quality.SelectionChanged+=(s,e)=>stream.IsEnabled=quality.SelectedIndex==0;
        var fps=f.Pick("显示帧率上限",new[]{"不限","30 帧 / 秒","60 帧 / 秒"});
        fps.SelectedIndex=Array.IndexOf(new[]{0,30,60},prefs.Limit);
        var rate=f.Pick("录制帧率 · 下次录制生效",new[]{"12 帧 / 秒","24 帧 / 秒","30 帧 / 秒"});
        rate.SelectedIndex=Math.Max(0,Array.IndexOf(new[]{12,24,30},prefs.RecordingRate));
        f.Hint("轻量模式按需回传 16 位画面。切换显示时录制会保留原画幅，按比例居中。高帧率会增加 CPU 和磁盘占用。");
        if(f.ShowDialog()!=true)return;
        bool changed=stream.SelectedIndex!=source
            ||wasLight!=(quality.SelectedIndex==1)||prefs.Limit!=new[]{0,30,60}[fps.SelectedIndex];
        prefs.RecordingRate=new[]{12,24,30}[rate.SelectedIndex];
        if(!original||stream.SelectedIndex!=2||quality.SelectedIndex==1){
            if(original)prefs.OriginalResolutionDisks.Remove(disk);
            prefs.DemandFrames=stream.SelectedIndex==3;
            prefs.FullStream=stream.SelectedIndex==2;
            prefs.Compact=stream.SelectedIndex==1;
            prefs.Light=quality.SelectedIndex==1;
        }
        prefs.Limit=new[]{0,30,60}[fps.SelectedIndex];
        SavePreferences();
        if(changed)foreach(var w in Hosts.ToArray())if(w.page==1&&w.viewer!=null)w.ReconnectDisplay();
        if(page!=1)Go(page);
    }
    bool Paused(string n){return Vms.Obj(n).Obj("run").S("paused")=="True";}
    void TogglePause(string name){
        bool resume=Paused(name);
        Run(resume?"instance_resume":"instance_pause",new{name,if_birth=Vms.Obj(name).Obj("run").S("born")},resume?"实例已恢复。":"已暂停，内存仍为实例保留。");
    }
    async void Statistics(string name){
        try{
            var r=await Task.Run(()=>Bridge.Call("instance_stats",new{name}));
            Func<string,double> mib=k=>Convert.ToDouble(r[k])/1048576.0;
            MessageBox.Show(this,string.Format("进程 {0}    ·    {1}\n\n工作集  {2:N0} MiB    峰值  {3:N0} MiB\n累计 CPU 时间  {4:N1} 秒\n进程读取  {5:N1} MiB    写入  {6:N1} MiB",
                r["pid"],r["status"],mib("working_set_bytes"),mib("peak_working_set_bytes"),Convert.ToDouble(r["cpu_ms"])/1000,mib("read_bytes"),mib("written_bytes")),"运行统计 · "+name);
        }catch(Exception e){Error(e);}
    }
}
