using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

partial class Shell {
    static readonly string[] DiscoveryCategories={"环境依赖","Android","Android 兼容","Linux","Linux 兼容"};
    static readonly string[] DiscoveryDescriptions={
        "QEMU 和解包工具","在电脑上运行 Android","旧版 Android 与应用兼容测试",
        "桌面、服务器和轻量系统","维护镜像与旧硬件适用的发行版"};
    string[] mediaPath=new string[0];
    string mediaSearch="",mediaCategoryLimit,mediaTarget;
    bool mediaAll,mediaTasks;
    int mediaAvailability,mediaSort;

    static string[] DiscoveryPath(Media item){return new[]{item.Category,item.Lineage,item.Distribution};}
    void BrowseMedia(params string[] path){
        mediaPath=path;mediaAll=mediaTasks=false;mediaSearch="";mediaTarget=null;Go(9);
    }
    void RevealMedia(Media item){
        mediaAvailability=0;mediaCategoryLimit=null;mediaSearch="";
        mediaPath=DiscoveryPath(item);mediaAll=mediaTasks=false;mediaTarget=item.Id;Go(9);
    }
    void ShowMediaJobs(){
        mediaTasks=true;mediaTarget=null;Go(9);
    }
    bool MediaReady(Media item,HashSet<string> local){
        return !item.OfficialOnly&&(item.Engine?HasEngine:local.Contains(item.FileName));
    }
    static Version MediaVersion(Media item){
        var numbers=new int[4];
        var match=Regex.Match(item.Version,@"\b[0-9]+(?:\.[0-9]+){0,3}");
        if(match.Success){
            var pieces=match.Value.Split('.');
            for(int i=0;i<pieces.Length;i++)Int32.TryParse(pieces[i],out numbers[i]);
        }
        return new Version(numbers[0],numbers[1],numbers[2],numbers[3]);
    }
    IEnumerable<Media> DiscoveryRows(HashSet<string> local,bool search){
        var terms=mediaSearch.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
        var rows=Media.Discoveries.Where(item=>{
            if(mediaCategoryLimit!=null&&mediaCategoryLimit!=item.Category)return false;
            if(mediaAll&&!search&&item.Category=="环境依赖")return false;
            if(!search&&!mediaAll&&!mediaPath.SequenceEqual(DiscoveryPath(item).Take(mediaPath.Length)))return false;
            bool ready=MediaReady(item,local);
            if((mediaAvailability==1&&!ready)||(mediaAvailability==2&&item.OfficialOnly)||
                (mediaAvailability==3&&!item.OfficialOnly))return false;
            if(!search)return true;
            string labels=String.Join(" ",item.Title,item.Id,item.Category,item.Lineage,item.Distribution,
                item.Version,item.Tags,item.Purpose,item.FileName,item.OfficialOnly?"官网":"应用内下载",ready?"已就绪 已导入":"");
            string compact=labels.Replace(" ","");
            return terms.All(term=>ContainsQuery(labels,term)||ContainsQuery(compact,term));
        });
        switch(mediaSort){
            case 1: return rows.OrderBy(x=>x.Distribution,StringComparer.CurrentCultureIgnoreCase).ThenBy(x=>x.Title,StringComparer.CurrentCultureIgnoreCase);
            case 2: return rows.OrderByDescending(MediaVersion).ThenBy(x=>x.Title,StringComparer.CurrentCultureIgnoreCase);
            case 3: return rows.OrderBy(x=>x.Limit>0?x.Limit:long.MaxValue);
            default:return rows;
        }
    }
    FrameworkElement MediaPage(){
        var tasks=Btn(mediaTasks?"返回目录":"下载任务"+(mediaJobs.Count==0?"":"  "+mediaJobs.Count),()=>{
            if(!mediaTasks){ShowMediaJobs();return;}
            mediaTasks=false;Go(9);
        },"\uE896",mediaTasks);
        TextBox find;
        var search=SearchField("搜索发行版","搜索分类、家族、发行版、版本、用途或文件名",mediaSearch,190,out find);
        var controls=Row();
        if(!mediaTasks)controls.Children.Add(search.Space(0,0,8,0));
        controls.Children.Add(tasks.Space(0,0,8,0));
        controls.Children.Add(Btn("打开镜像目录",()=>Folder("images"),"\uE8B7"));
        var header=Col(ResponsiveHeading("发行版发现中心",controls));
        var local=new HashSet<string>(Images(),StringComparer.OrdinalIgnoreCase);
        var body=Col();
        var sc=Scroll(body);
        Action refresh=()=>{RenderDiscovery(body,local);sc.ScrollToTop();};
        if(!mediaTasks){
            var filters=new WrapPanel();
            var categories=new[]{"所有分类"}.Concat(DiscoveryCategories).ToArray();
            var category=Choice(categories,Array.IndexOf(categories,mediaCategoryLimit??categories[0]));
            AutomationProperties.SetName(category,"分类筛选");
            category.MinWidth=104;category.SelectionChanged+=(s,e)=>{
                mediaCategoryLimit=category.SelectedIndex>0?(string)category.SelectedItem:null;
                if(mediaCategoryLimit!=null&&mediaPath.Length>0&&mediaPath[0]!=mediaCategoryLimit)
                    mediaPath=new string[0];
                refresh();
            };
            var availability=Choice(new[]{"所有来源","已就绪","应用内下载","官网"},mediaAvailability);
            AutomationProperties.SetName(availability,"来源和状态筛选");
            availability.MinWidth=110;availability.SelectionChanged+=(s,e)=>{mediaAvailability=availability.SelectedIndex;refresh();};
            var sort=Choice(new[]{"目录顺序","名称升序","版本号降序","大小升序"},mediaSort);
            AutomationProperties.SetName(sort,"发行版排序");
            sort.MinWidth=106;sort.SelectionChanged+=(s,e)=>{mediaSort=sort.SelectedIndex;refresh();};
            foreach(var field in new[]{category,availability,sort})filters.Children.Add(field.Space(0,0,8,8));
            filters.Children.Add(Btn("全部发行版",()=>{
                mediaAll=true;mediaTasks=false;mediaPath=new string[0];mediaSearch="";mediaTarget=null;
                if(mediaCategoryLimit=="环境依赖")mediaCategoryLimit=null;
                Go(9);
            },"\uE8FD",mediaAll).Space(0,0,8,8));
            header.Children.Add(filters.Space(0,0,0,8));
            find.TextChanged+=(s,e)=>{mediaSearch=find.Text;mediaTarget=null;refresh();};
        }
        RenderDiscovery(body,local);
        mediaScroll=sc;return StackTop(header,sc);
    }
    void RenderDiscovery(StackPanel body,HashSet<string> local){
        foreach(var job in mediaJobs.Values){job.Caption=null;job.CancelButton=null;}
        body.Children.Clear();
        if(mediaTasks){
            body.Children.Add(T("下载任务",19,Ink,true).Space(0,0,0,8));
            MediaJob setup;
            if(mediaJobs.TryGetValue(VioJobId,out setup))body.Children.Add(VioProgress(setup));
            foreach(var item in Media.Catalog.Where(m=>mediaJobs.ContainsKey(m.Id)))
                body.Children.Add(DiscoveryRelease(item,local,false));
            if(mediaJobs.Count==0)body.Children.Add(T("暂无进行中或失败的任务。",14,Muted));
            return;
        }

        bool query=!String.IsNullOrWhiteSpace(mediaSearch);
        var rows=DiscoveryRows(local,query).ToArray();
        var crumb=new WrapPanel();
        crumb.Children.Add(Btn("目录",()=>BrowseMedia(),"\uE80F",mediaPath.Length==0&&!mediaAll&&!query).Space(0,0,6,4));
        for(int i=0;i<mediaPath.Length&&!query;i++){
            var route=mediaPath.Take(i+1).ToArray();
            crumb.Children.Add(Btn(route.Last(),()=>BrowseMedia(route),"",i==mediaPath.Length-1).Space(0,0,6,4));
        }
        if(query||mediaAll)crumb.Children.Add(T(query?"全局搜索":"全部发行版",16,Ink,true).Space(6,6,0,4));
        body.Children.Add(crumb.Space(0,0,0,10));
        if(rows.Length==0){
            body.Children.Add(T(query?"没有匹配的发行版或版本。":"当前筛选下没有条目。",14,Muted).Space(0,10,0,0));
            return;
        }
        if(query||mediaPath.Length==3){
            if(query)body.Children.Add(T(rows.Length+" 项匹配",13,Muted));
            foreach(var item in rows)body.Children.Add(DiscoveryRelease(item,local,query));
            return;
        }
        if(mediaPath.Length==1&&mediaPath[0]=="环境依赖"){
            var hardware=HasWhp?Btn("虚拟化自检",()=>Run("host_probe",null,"")):
                Btn("启用 Windows 虚拟化平台",()=>OpenHelper(Path.Combine(Environment.SystemDirectory,"OptionalFeatures.exe")));
            var tool=Media.Catalog.Single(m=>m.Mode=="alpine");
            body.Children.Add(Row(hardware,Btn("托管与维护镜像",()=>RevealMedia(tool)).Space(8,0,0,0)).Space(0,0,0,10));
        }
        var cards=new WrapPanel();
        if(mediaAll){
            foreach(var group in rows.GroupBy(m=>Tuple.Create(m.Category,m.Lineage,m.Distribution)))
                cards.Children.Add(DiscoveryCard(group.Key.Item3,group.Key.Item1+" / "+group.Key.Item2,
                    group.Count()+" 个版本",()=>BrowseMedia(group.Key.Item1,group.Key.Item2,group.Key.Item3)));
        }else if(mediaPath.Length==0){
            for(int i=0;i<DiscoveryCategories.Length;i++){
                string category=DiscoveryCategories[i];
                int count=rows.Where(m=>m.Category==category).Select(m=>m.Distribution).Distinct().Count();
                if(count>0)cards.Children.Add(DiscoveryCard(category,DiscoveryDescriptions[i],
                    count+(category=="环境依赖"?" 个组件":" 个发行版"),()=>BrowseMedia(category)));
            }
        }else if(mediaPath.Length==1){
            foreach(var group in rows.GroupBy(m=>m.Lineage))
                cards.Children.Add(DiscoveryCard(group.Key,String.Join(" · ",group.Select(m=>m.Distribution).Distinct().Take(4)),
                    group.Select(m=>m.Distribution).Distinct().Count()+" 个条目",()=>BrowseMedia(mediaPath[0],group.Key)));
        }else{
            foreach(var group in rows.GroupBy(m=>m.Distribution))
                cards.Children.Add(DiscoveryCard(group.Key,String.Join(" · ",group.Select(m=>m.Version).Distinct().Take(3)),
                    group.Count()+" 个版本",()=>BrowseMedia(mediaPath[0],mediaPath[1],group.Key)));
        }
        body.Children.Add(cards);
    }
    Button DiscoveryCard(string title,string description,string count,Action open){
        var button=Btn(title,open);
        var detail=T(description,13,Muted);detail.TextTrimming=TextTrimming.CharacterEllipsis;detail.MaxWidth=206;
        button.Content=Col(Pair(T(title,17,Ink,true),I("\uE76C",13,Purple)),
            detail.Space(0,7,0,0),T(count,12,Purple,true).Space(0,10,0,0));
        AutomationProperties.SetName(button,title);
        button.Width=232;button.MinHeight=104;button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        button.Padding=new Thickness(12,10,12,10);
        button.Margin=new Thickness(0,2,10,8);
        return button;
    }
    Border DiscoveryRelease(Media item,HashSet<string> local,bool search){
        bool exists=MediaReady(item,local);
        MediaJob job;
        mediaJobs.TryGetValue(item.Id,out job);
        string status;
        FrameworkElement actions;
        if(job!=null){
            status=job.Status;
            actions=job.Active?(FrameworkElement)Btn("取消",()=>CancelMedia(job)):Row(
                Btn("移除",()=>{mediaJobs.Remove(item.Id);ReloadMedia();}),
                Btn("重试",()=>QueueMedia(item,job.Source,job.Seven,RootPath),"",true).Space(8,0,0,0));
        }else if(item.OfficialOnly){
            status="官网 · "+new Uri(item.Url).Host;
            actions=Btn("打开官网",()=>OpenHelper(item.Url),"\uE8A7");
        }else if(item.Engine&&Directory.Exists(Media.Runtime)){
            status=exists?"QEMU 已就绪":"QEMU 目录需要修复";
            actions=Btn("本地修复",()=>Acquire(item,true,true),"\uE90F");
        }else if(exists){
            status=item.Engine?"QEMU 已就绪":"已导入 · 创建时复核摘要";
            actions=item.Engine?(FrameworkElement)Dot("就绪",true):Btn("创建实例",()=>Guided(item),"\uE710");
        }else{
            status=item.SizeText+"   ·   "+new Uri(item.Url).Host;
            actions=Row(Btn("导入",()=>Acquire(item,true)),Btn("下载",()=>Acquire(item,false),"\uE896",true).Space(8,0,0,0));
        }
        var title=T(item.Title,16,Ink,true);title.TextWrapping=TextWrapping.Wrap;
        var subtitle=T((search?String.Join(" / ",DiscoveryPath(item))+"  ·  ":"")+item.Version+
            (String.IsNullOrEmpty(item.Purpose)?"":"  ·  "+item.Purpose),12,Muted);
        subtitle.TextWrapping=TextWrapping.Wrap;
        var caption=T(status,12,job==null?Muted:job.Active?Purple:"#B34554");caption.TextWrapping=TextWrapping.Wrap;
        if(job!=null){job.Caption=caption;caption.ToolTip=job.Status;}
        var row=Box(Pair(Col(title,subtitle.Space(0,4,6,0),caption.Space(0,5,6,0)),actions),White,12,14);
        row.Tag=item.Id;
        row.ToolTip=item.OfficialOnly?item.Url:item.FileName+"\n"+item.Url+"\n"+item.Hash;
        if(mediaTarget==item.Id){
            row.Loaded+=(s,e)=>row.BringIntoView();mediaTarget=null;
        }
        return row.Space(0,7,0,0);
    }
}
