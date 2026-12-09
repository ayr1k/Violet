using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Shell {
    Window aiTaskWindow;
    static string AiPhase(Map task) {
        if(task.S("cancel_requested")=="True")return "正在取消";
        switch(task.S("phase")) {
            case "queued": return "排队中";
            case "preparing": return "正在准备 Alpine";
            case "booting": return "正在无窗口启动";
            case "configuring": return "正在配置环境";
            case "running": return "正在执行";
            case "collecting": return "正在接收产物";
            case "stopping": return "正在关闭实例";
            case "succeeded": return "已完成";
            case "failed": return "失败";
            case "cancelled": return "已取消";
            case "interrupted": return "后台执行中断";
            default: return task.S("phase");
        }
    }

    void AiTasks() {
        if(state==null||exiting)return;
        if(Home!=this){Home.AiTasks();return;}
        if(aiTaskWindow!=null){aiTaskWindow.Activate();return;}
        string home=RootPath;
        var dialog=new Window {
            Title="Violet · AI 任务",Icon=Icon,Owner=this,Width=720,Height=565,
            MinWidth=520,MinHeight=440,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            FontFamily=FontFamily,ShowInTaskbar=false
        };
        var picker=new ComboBox{DisplayMemberPath="Label",SelectedValuePath="Id",MinWidth=250};
        var health=T("正在检查运行环境…",13,Muted);health.TextWrapping=TextWrapping.Wrap;
        var status=T("暂无任务",14,Ink);status.TextWrapping=TextWrapping.Wrap;
        var output=Editor("",true);
        var result=Btn("打开结果目录",()=>{});
        var cancel=Btn("取消任务",()=>{});
        result.IsEnabled=cancel.IsEnabled=false;
        string activeId=null, resultDir=null;
        bool refreshingTasks=false,changingList=false,cancelling=false,closed=false;
        result.Click+=(s,e)=>{
            try{if(resultDir!=null)System.Diagnostics.Process.Start(resultDir);}
            catch(Exception ex){status.Text=ex.Message;}
        };
        var options=Btn("复制 Codex 配置",()=>{
            try {
                var json=new JavaScriptSerializer();
                Clipboard.SetText("[mcp_servers.violet]\ncommand = "+
                    json.Serialize(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"violet.exe"))+
                    "\nargs = [\"ai-mcp\"]\n\n[mcp_servers.violet.env]\nVIOLET_HOME = "+
                    json.Serialize(home)+"\nVIOLET_AI_DOWNLOAD = \"1\"\n");
                health.Text="已复制。添加到本机 Codex MCP 配置后，重启连接。";
            } catch(Exception e) { health.Text=e.Message; }
        });
        Func<Task> refresh=async ()=>{
            if(refreshingTasks||closed)return;
            refreshingTasks=true;
            try {
                var tasks=await Task.Run(()=>Bridge.Call("ai_task_list",home:home).Items("tasks").OfType<Map>().ToArray());
                if(closed)return;
                var selected=activeId;
                var list=tasks.Select(t=>new{Id=t.S("id"),Label=t.S("title")+" · "+AiPhase(t)}).ToArray();
                changingList=true;
                picker.ItemsSource=list;
                picker.SelectedValue=list.Any(t=>t.Id==selected)?selected:list.Select(t=>t.Id).FirstOrDefault();
                activeId=picker.SelectedValue as string;
                changingList=false;
                var id=activeId;
                if(id==null){
                    status.Text="暂无任务。连接 Codex 后，可以直接在聊天里提交。";
                    output.Text="";result.IsEnabled=cancel.IsEnabled=false;resultDir=null;return;
                }
                var record=await Task.Run(()=>Bridge.Call("ai_task_status",new{task_id=id},home:home));
                if(closed||activeId!=id)return;
                string code=record.S("exit_code"),error=record.S("error");
                status.Text=AiPhase(record)+(code.Length>0?" · 退出码 "+code:"")+
                    (error.Length>0?"\n"+error:"");
                var log=record.S("log_tail");
                if(output.Text!=log){output.Text=log;output.ScrollToEnd();}
                var artifact=record.Obj("artifact");
                resultDir=artifact==null?null:Path.GetDirectoryName(artifact.S("path"));
                if(artifact!=null)status.Text+="\n产物 "+artifact.S("name")+" · "+artifact.S("bytes")+" 字节";
                result.IsEnabled=resultDir!=null;
                cancel.IsEnabled=!cancelling&&record.S("terminal")!="True"&&record.S("cancel_requested")!="True";
            } catch(Exception e) {
                if(!closed)status.Text=e.Message;
            } finally { refreshingTasks=false;changingList=false; }
        };
        cancel.Click+=async (s,e)=>{
            var id=activeId;
            if(id==null||cancelling)return;
            cancelling=true;cancel.IsEnabled=false;
            try{await Task.Run(()=>Bridge.Call("ai_task_cancel",new{task_id=id},home:home));}
            catch(Exception ex){status.Text=ex.Message;}
            finally{cancelling=false;}
            await refresh();
        };
        picker.SelectionChanged+=async (s,e)=>{
            if(changingList)return;
            activeId=picker.SelectedValue as string;
            await refresh();
        };
        var bar=Pair(picker,Row(options.Space(0,0,8,0),cancel.Space(0,0,8,0),result));
        var top=Col(bar,health.Space(0,12,0,6),status.Space(0,0,0,10));
        dialog.Content=DialogFrame(dialog,StackTop(top,Box(output,"#201D33",10,8)).Space(16,16,16,16),true);
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
        timer.Tick+=async (s,e)=>await refresh();
        dialog.Closed+=(s,e)=>{closed=true;timer.Stop();aiTaskWindow=null;};
        dialog.Loaded+=async (s,e)=>{
            timer.Start();
            await refresh();
            try{
                var info=await Task.Run(()=>Bridge.Call("ai_capabilities",home:home));
                if(!closed)health.Text=info.S("ready")=="True"?"WHP、QEMU 与 Alpine 已就绪。":
                    info.S("engine_ready")=="True"&&info.S("whp")=="True"?"QEMU 已就绪。首次 AI 任务可按连接配置下载 Alpine。":
                    "在镜像中心准备 QEMU 和 Alpine，确认 WHP 已启用。";
            }catch(Exception ex){if(!closed)health.Text=ex.Message;}
        };
        aiTaskWindow=dialog;
        dialog.Show();
    }
}
