using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;
using Microsoft.Win32;
using Map=System.Collections.Generic.Dictionary<string,object>;
partial class Shell {
    void ForceStop(string name){
        if(Confirm("仅在系统无响应时使用。强制关闭 "+name+" 可能造成未保存的数据丢失或文件系统损坏。继续？"))
            Run("instance_force_stop",new{name,confirm=name,if_birth=Vms.Obj(name).Obj("run").S("born")},"已请求强制关机");
    }
    bool androidBusy;
    async void AndroidAction(string name,string note,Func<Map> work,Action<Map> done=null,bool changingDisplay=false){
        if(androidBusy||busy){message.Text="正在处理上一项操作，请稍后重试。";return;}
        androidBusy=true;message.Text=note;
        var adjusting=changingDisplay&&active==name&&page==1?screen:null;
        if(adjusting!=null)adjusting.IsEnabled=false;
        Map result=null;
        try{
            result=await Task.Run(work);
            if(result.ContainsKey("code")&&Convert.ToInt32(result["code"])!=0)throw new IOException(result.S("stdout"));
            message.Text="";
            if(screen!=null&&active==name&&page==1)screen.Focus();
        }catch(Exception e){
            if(adjusting!=null&&adjusting==screen&&viewer!=null)ReconnectDisplay();
            message.Text="操作未完成，请确认客户机已经启动并就绪。";Error(e);return;
        }
        finally{androidBusy=false;}
        if(done!=null)done(result);
    }
    void SetText(string name,string initial=""){
        string disk=DiskId(name);
        var f=new Form(this,"替换输入框内容");
        var text=f.Field("先在 Android 中选中一个输入框",initial);
        text.AcceptsReturn=true;text.Height=116;text.TextWrapping=TextWrapping.Wrap;
        text.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        f.Hint("替换当前输入框的全部文字。支持中文和表情，留空可清空。仅限普通文本，不要输入密码或敏感信息。");
        f.Loaded+=(s,e)=>text.Focus();
        if(f.ShowDialog()!=true)return;
        string value=text.Text.Replace("\r\n","\n");
        if(System.Text.Encoding.UTF8.GetByteCount(value)>3072){message.Text="文字超过 3072 字节，请缩短后重试。";return;}
        AndroidAction(name,"正在发送文字…",()=>Bridge.Call("android_set_text",new{name,text=value,if_disk_id=disk},name),r=>message.Text="已替换输入框内容。");
    }
    void AndroidKey(string name,string key){
        AndroidAction(name,"",()=>Bridge.Call("android_key",new{name,key},name));
    }
    void Apps(string name){appVm=name;Go(6);}
    bool HasAndroidCompositor(string name){
        return Persistent(name)&&ContainsQuery(Vms.Obj(name).S("iso"),"bliss-v16.");
    }
    string AndroidDisplayDisk(string name){
        return !String.IsNullOrEmpty(name)&&Vms.ContainsKey(name)&&HasAndroidCompositor(name)?DiskId(name):"";
    }
    void Resolution(string name){
        var f=new Form(this,"分辨率与缩放 · "+name);
        var choice=f.Pick("Android 逻辑显示",ResolutionOptions);
        f.Hint(HasAndroidCompositor(name)?"手动选择预设后，此实例使用原始分辨率传输。选「还原默认」可恢复显示设置。":
            "此实例通过 RFB 接收物理画面。预设会调整 Android 内的逻辑大小和界面缩放。");
        if(f.ShowDialog()==true)ApplyResolution(name,choice.SelectedIndex);
    }
    static readonly string[] ResolutionOptions={"还原默认","手机 · 720 × 1280","平板 · 1280 × 800","桌面 · 1600 × 900",
        "手机 · 1080 × 1920","桌面 · 1920 × 1080","桌面 · 2560 × 1440","平板 · 2560 × 1600","桌面 · 3840 × 2160  (4K)"};
    void ApplyResolution(string name,int index){
        string preset=new[]{"native","phone","tablet","desktop","phone_fhd","fhd","qhd","tablet_qhd","uhd"}[index];
        string disk=AndroidDisplayDisk(name);
        AndroidAction(name,"正在调整显示…",()=>Bridge.Call("android_display",new{name,preset},name),r=>{
            if(disk!=""&&disk==AndroidDisplayDisk(name)){
                var original=Home.prefs.OriginalResolutionDisks;
                bool changed;
                if(preset=="native")changed=original.Remove(disk);
                else if(original.Contains(disk))changed=false;
                else{original.Add(disk);changed=true;}
                if(changed&&Home.preferencesPath!=null)Home.SavePreferences();
            }
            var owner=HostOf(name);
            if(owner!=null&&owner.page==1&&owner.active==name&&owner.viewer!=null)owner.ReconnectDisplay();
            message.Text="已应用   "+ResolutionOptions[index];
        },true);
    }
    Form CompatibilityForm(string name,Map info){
        var f=new Form(this,"兼容性检查 · "+name,"完成"){Width=535};
        string bridge=info.S("native_bridge"),audio=info.S("audio"),abis=info.S("abis");
        bool translated=bridge!=""&&bridge!="0";
        var vm=Vms.Obj(name);
        Func<string,TextBlock> detail=value=>{
            var t=T(value,14,Muted);t.TextWrapping=TextWrapping.Wrap;return t;
        };
        f.Add(SettingGroup("应用架构 · Android SDK "+info.S("sdk"),
            detail(abis==""?"设备未报告支持的架构":abis.Replace(",", "   ·   ")),
            detail(translated?"转译库   "+bridge+"\n应用仍需满足图形和系统版本要求。":"未检测到转译库，优先选择 x86 或 x86_64 应用。")));
        f.Add(SettingGroup("图形与显示",detail(info.S("graphics")==""?"未读取到图形驱动":info.S("graphics")),detail(info.S("display")),
            detail(vm.S("gpu")=="True"?"画面异常时，关机后可在实例设置切换到软件渲染。":"画面异常时，可在显示设置尝试兼容模式。")));
        string output=vm.S("audio")!="True"?"声音已关闭，可在关机后启用。":vm.S("audio_buffered")=="True"?"Windows 扬声器 · 48 kHz · 80 毫秒缓冲":"Windows 扬声器 · 标准";
        f.Add(SettingGroup("声音输出",detail(output),detail(audio==""?"客户机未报告声卡":audio)));
        f.Hint("SELinux   "+info.S("selinux")+"    ·    仅安装来源可信的应用。");
        return f;
    }
    void HardwareInfo(string name){
        AndroidAction(name,"正在读取兼容性信息…",()=>Bridge.Call("android_info",new{name},name),
            r=>{if(!inTray&&Vms.ContainsKey(name))CompatibilityForm(name,r).ShowDialog();});
    }
    void AndroidStatus(string name){
        AndroidAction(name,"正在检查…",()=>Bridge.Call("android_status",new{name},name),
            r=>MessageBox.Show(this,"Android "+r.S("release")+"\n"+r.S("abi")+"\n\n"+r.S("disk"),name));
    }
}
