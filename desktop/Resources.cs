using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Collections.Generic;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Shell {
    readonly DispatcherTimer resourceTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(2)};
    readonly Dictionary<string,Queue<double>> trends=new Dictionary<string,Queue<double>>();
    StackPanel resourcePanel;
    Map previousSample;
    bool sampling;
    static double Num(Map m,string field){return Convert.ToDouble(m[field]);}
    static string GiB(Map m,string k){return m[k]==null?"未知":(Num(m,k)/1073741824).ToString("0.##")+" GiB";}
    static Border StatCard(string title,string number,string sub,bool accent){
        string bg=accent?"#6744D8":White;
        string ink=accent?White:Ink;
        string muted=accent?"#ECE7FF":Muted;
        return Box(Col(T(title,14,muted),T(number,23,ink,true).Space(0,7,0,5),T(sub,13,muted)),bg,14,17);
    }
    FrameworkElement MonitorPage(){
        resourcePanel=Col(T("正在读取主机和实例资源…",14,Muted));
        if(!check){resourceTimer.Start();SampleResources();}
        return StackTop(Heading("资源监控",Row(Dot("每 2 秒更新",true),Tool("立即采样","\uE72C",SampleResources).Space(10,0,0,0))),Scroll(resourcePanel));
    }
    async void SampleResources(){
        if(page!=8||sampling||WindowState==WindowState.Minimized)return;
        var panel=resourcePanel; sampling=true;
        try{
            var data=await Task.Run(()=>Bridge.Call("resource_usage"));
            if(page==8&&panel==resourcePanel){ShowResources(data);message.Text="";}
        }catch(Exception e){if(page==8)message.Text="采样失败    "+e.Message;}
        finally{sampling=false;}
    }
    static Grid Trend(Queue<double> history,double max){
        var g=new Grid{Height=40,ClipToBounds=true};
        if(history.Count<2){g.Children.Add(T("等待下一次采样",12,Muted));return g;}
        var points=history.ToArray();
        var line=new Polyline{Stroke=B(Purple),StrokeThickness=2,StrokeLineJoin=PenLineJoin.Round};
        var fill=new Polygon{Fill=B("#EEE9FF")};
        g.Children.Add(fill);g.Children.Add(line);
        g.SizeChanged+=(s,e)=>{
            line.Points.Clear();fill.Points.Clear();
            fill.Points.Add(new Point(0,40));
            for(int j=0;j<points.Length;j++){
                double x=j*g.ActualWidth/(points.Length-1),y=38-36*Math.Min(1,points[j]/max);
                var pt=new Point(x,y);line.Points.Add(pt);fill.Points.Add(pt);
            }
            fill.Points.Add(new Point(g.ActualWidth,40));
        };
        return g;
    }
    void ShowResources(Map data){
        var panel=resourcePanel;panel.Children.Clear();
        var procs=data.Obj("processes");
        var old=previousSample;
        previousSample=data;
        double ms=old==null?0:Num(data,"time_ms")-Num(old,"time_ms");
        var tiles=new UniformGrid{Columns=3};
        int paused=procs.Keys.Count(n=>procs.Obj(n).S("paused")=="True");
        tiles.Children.Add(StatCard("已启动实例",procs.Count+" 台",paused+" 台暂停   ·   "+data.S("logical_cpus")+" 个逻辑处理器",true).Space(0,0,7,0));
        tiles.Children.Add(StatCard("可用内存",GiB(data,"available_bytes"),"主机共 "+GiB(data,"physical_bytes"),false).Space(5,0,5,0));
        tiles.Children.Add(StatCard("工作区所在盘可用",GiB(data,"disk_free_bytes"),"虚拟盘占用 "+GiB(data,"volume_bytes"),false).Space(7,0,0,0));
        panel.Children.Add(tiles);
        panel.Children.Add(Pair(T("实例进程",19,Ink,true),T("快照占用   "+GiB(data,"checkpoint_bytes"),13,Muted)).Space(0,24,0,12));
        var keys=new HashSet<string>();
        foreach(string n in procs.Keys.OrderBy(n=>n)){
            var p=procs.Obj(n);string key=n+"-"+p.S("pid")+"-"+p.S("born");keys.Add(key);
            var before=old.Obj("processes").Obj(n);
            if(!trends.ContainsKey(key))trends[key]=new Queue<double>();
            var series=trends[key];
            var title=T(n,17,Ink,true);title.ToolTip=n;
            var status=Dot(p.S("paused")=="True"?"已暂停":"运行中",p.S("paused")!="True");
            if(p.S("unavailable")=="True"){panel.Children.Add(Box(Pair(title,T("进程已退出或不可用",14,Muted))));continue;}
            string cpu="—",io="—";
            if(ms>0&&ms<10000&&before!=null&&before.S("born")==p.S("born")&&before.S("pid")==p.S("pid")&&before.S("unavailable")!="True"){
                double cores=Math.Max(0,(Num(p,"cpu_ms")-Num(before,"cpu_ms"))/ms);
                cpu=cores.ToString("0.00")+" 核";
                series.Enqueue(cores);while(series.Count>30)series.Dequeue();
                Func<string,double> rate=k=>Math.Max(0,(Num(p,k)-Num(before,k))*1000/(ms*1048576));
                io=string.Format("{0:0.0} / {1:0.0}",rate("read_bytes"),rate("written_bytes"));
            }else series.Clear();
            var row=new Grid();
            foreach(double width in new[]{1.1,1.15,1.0,1.0})row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(width,GridUnitType.Star)});
            var cells=new FrameworkElement[]{Col(title,status.Space(0,6,0,0)),Col(T("CPU   "+cpu,13,Purple,true),Trend(series,Math.Max(Num(p,"cpu"),series.Count==0?0:series.Max()))),Col(T("工作集",13,Muted),T(GiB(p,"working_set_bytes"),16,Ink,true).Space(0,6,0,0)),Col(T("读 / 写   MiB/s",13,Muted),T(io,16,Ink,true).Space(0,6,0,0))};
            for(int k=0;k<cells.Length;k++){var c=cells[k];Grid.SetColumn(c,k);c.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(c.Space(k==0?0:10,0,6,0));}
            panel.Children.Add(Box(row,White,14,16).Space(0,0,0,10));
        }
        foreach(string k in trends.Keys.Where(x=>!keys.Contains(x)).ToArray())trends.Remove(k);
        if(procs.Count==0)panel.Children.Add(Box(T("暂无正在运行的实例。启动实例后可查看 CPU、内存和读写速率。",14,Muted),White,14,20));
        else{
            var note=T("CPU 按进程时间折算为占用核心数，曲线保留最近 30 次采样。读写速率包含进程的全部 I/O。",12,Muted);
            note.TextWrapping=TextWrapping.Wrap;panel.Children.Add(note.Space(0,5,0,8));
        }
    }
}
