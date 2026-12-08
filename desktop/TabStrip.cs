using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Automation;

partial class Shell {
    readonly StackPanel tabRow=Row();
    readonly ScrollViewer tabScroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden,CanContentScroll=false};
    FrameworkElement brand,tabBar;
    Button dragButton;
    Point dragStart;
    bool dragging;
    Popup ghost;
    string stripKey;
    FrameworkElement BuildStrip(){
        var home=Tool("返回实例列表","\uE80F",()=>{
            if(Home.Occupied||!Home.CanChangeTab())return;
            Home.FocusWindow();Home.Go(0);
        });
        home.Content=Row(new Image{Source=Icon,Width=24,Height=24},T("  Violet",16,Ink,true));
        home.Width=96;home.FocusVisualStyle=null;
        WindowChrome.SetIsHitTestVisibleInChrome(home,true);
        tabScroll.Content=tabRow;
        tabScroll.PreviewMouseWheel+=(s,e)=>{tabScroll.ScrollToHorizontalOffset(tabScroll.HorizontalOffset-e.Delta);e.Handled=true;};
        var more=Tool("启动或移入实例","\uE710",()=>{});more.Width=34;more.FocusVisualStyle=null;
        more.Click+=(s,e)=>AddMenu(more);
        WindowChrome.SetIsHitTestVisibleInChrome(more,true);
        var panel=new DockPanel{LastChildFill=true};
        DockPanel.SetDock(home,Dock.Left);panel.Children.Add(home);
        DockPanel.SetDock(more,Dock.Right);panel.Children.Add(more);
        panel.Children.Add(tabScroll);
        panel.VerticalAlignment=VerticalAlignment.Center;
        tabBar=panel;tabBar.Visibility=Visibility.Collapsed;
        return panel;
    }
    void RefreshStrip(){
        if(tabBar==null)return;
        positionButtons(prefs.WindowsButtons);
        string key=String.Join(";",tabs.Select(n=>n+":"+RunToken(n)+(Home.pinned.Contains(n)?"*":"")+(page==1&&n==active?"+":"")));
        if(key==stripKey)return;
        stripKey=key;
        CancelDrag();
        brand.Visibility=tabs.Count==0?Visibility.Visible:Visibility.Collapsed;
        tabBar.Visibility=tabs.Count==0?Visibility.Collapsed:Visibility.Visible;
        tabRow.Children.Clear();
        if(manager!=null)Title=(active??"实例窗口")+"  ·  Violet";
        foreach(string name in tabs){
            bool selected=page==1&&active==name,pin=Home.pinned.Contains(name);
            string status=!Running(name)?"已关机":Paused(name)?"已暂停":"运行中";
            string color=!Running(name)?"#ABA8BE":Paused(name)?"#F1AC39":"#29BD79";
            var mark=Box(null,color,5);mark.Width=mark.Height=8;mark.VerticalAlignment=VerticalAlignment.Center;
            var label=T(name,14,selected?Purple:Ink,selected);
            label.MaxWidth=146;
            var body=Row(mark,label.Space(9,0,0,0));
            if(pin)body.Children.Add(I("\uE718",13,Purple).Space(10,0,0,0));
            var button=new Button{Content=body,Tag=name,Height=36,MinHeight=36,MinWidth=94,
                MaxWidth=214,Padding=new Thickness(13,0,13,0),FocusVisualStyle=null,Margin=new Thickness(2,0,2,0),
                HorizontalContentAlignment=HorizontalAlignment.Left,Background=B(selected?White:"#E9E5FA"),
                ToolTip=name+"  ·  "+status+(pin?"  ·  已固定":"")+"\n拖动排序或移出窗口，右键管理标签"};
            AutomationProperties.SetName(button,name+" "+status+(pin?" 已固定":""));
            WindowChrome.SetIsHitTestVisibleInChrome(button,true);
            button.Click+=(s,e)=>{if(CanChangeTab())SelectTab(name);};
            button.PreviewMouseLeftButtonDown+=(s,e)=>{
                if(!CanChangeTab())return;
                e.Handled=true;dragStart=e.GetPosition(button);
                if(button.CaptureMouse())dragButton=button;
            };
            button.PreviewMouseMove+=(s,e)=>{
                if(dragButton!=button)return;
                if(e.LeftButton!=MouseButtonState.Pressed){CancelDrag();return;}
                var point=e.GetPosition(button);
                if(!dragging&&(Math.Abs(point.X-dragStart.X)>SystemParameters.MinimumHorizontalDragDistance||
                    Math.Abs(point.Y-dragStart.Y)>SystemParameters.MinimumVerticalDragDistance)){
                    dragging=true;
                    ghost=new Popup{PlacementTarget=button,Placement=PlacementMode.Relative,AllowsTransparency=true,IsHitTestVisible=false,
                        Child=Box(T(name,14,White,true),Purple,10,10)};
                    button.Opacity=.55;
                }
                if(dragging){ghost.HorizontalOffset=point.X+14;ghost.VerticalOffset=point.Y+12;ghost.IsOpen=true;}
            };
            button.PreviewMouseLeftButtonUp+=(s,e)=>{
                if(dragButton!=button)return;
                e.Handled=true;bool drop=dragging;var point=button.PointToScreen(e.GetPosition(button));CancelDrag();
                if(drop)QueueDrop(name,point);
                else if(CanChangeTab())SelectTab(name);
            };
            button.LostMouseCapture+=(s,e)=>{if(dragButton==button)CancelDrag();};
            button.PreviewMouseRightButtonUp+=(s,e)=>{e.Handled=true;TabMenu(name,button);};
            tabRow.Children.Add(button);
            if(selected)button.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
                new Action(()=>{if(button.Parent==tabRow&&!retiring)button.BringIntoView();}));
        }
    }
    void CancelDrag(){
        var b=dragButton;dragButton=null;dragging=false;
        if(ghost!=null){ghost.IsOpen=false;ghost=null;}
        if(b!=null){b.Opacity=1;if(b.IsMouseCaptured)b.ReleaseMouseCapture();}
    }
    void QueueDrop(string name,Point pixels){
        // Let WPF finish mouse capture, popup teardown and the source window's
        // mouse-up before showing the new top-level window.
        int ticket=++Home.focusEpoch;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>{
            if(!check){
                var foreground=KeyboardCapture.GetForegroundWindow();
                if(!Hosts.Any(w=>w.IsVisible&&w.HandleOf()==foreground))return;
            }
            if(ticket==Home.focusEpoch&&!retiring&&IsVisible&&tabs.Contains(name)&&
                !Home.exiting&&!Home.exitApproved&&WindowState!=WindowState.Minimized)
                DropTab(name,pixels);
        }));
    }
    void DropTab(string n,Point pixels){
        // Capture stays within Violet. No drag data is exported via OLE.
        foreach(var w in Hosts.Where(h=>h.IsVisible&&!h.full&&h.WindowState!=WindowState.Minimized).OrderByDescending(h=>h.IsActive)){
            var local=w.PointFromScreen(pixels);
            if(local.X<0||local.X>w.ActualWidth||local.Y<0||local.Y>52)continue;
            if(w.tabs.Count==0){MoveTab(n,w);return;}
            double x=w.tabRow.PointFromScreen(pixels).X;
            int at=w.tabRow.Children.OfType<Button>().Count(b=>x>b.TranslatePoint(new Point(b.ActualWidth/2,0),w.tabRow).X);
            MoveTab(n,w,at);return;
        }
        var position=PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice.Transform(pixels);
        MoveTab(n,null,-1,new Point(position.X-155,position.Y-24));
    }
    static void MenuAction(ContextMenu menu,string text,string icon,Action run){
        var item=new MenuItem{Header=text,Icon=I(icon,15,Purple)};
        item.Click+=(s,e)=>run();menu.Items.Add(item);
    }
    void TabMenu(string name,Button source){
        var menu=new ContextMenu{PlacementTarget=source,Placement=PlacementMode.Bottom};
        bool pin=Home.pinned.Contains(name);
        MenuAction(menu,pin?"取消固定":"固定到此窗口",pin?"\uE77A":"\uE718",()=>TogglePin(name));
        MenuAction(menu,"移至新窗口","\uE8A7",()=>MoveTab(name,null));
        foreach(var target in Hosts.Where(w=>w!=this)){
            string label=target==Home?"移回主窗口":"移至窗口 · "+String.Join("、",target.tabs.Take(3));
            MenuAction(menu,label,"\uE8C4",()=>MoveTab(name,target));
        }
        menu.Items.Add(new Separator());
        MenuAction(menu,"实例设置","\uE713",()=>InstanceSettings(name));
        if(Running(name))MenuAction(menu,"关机","\uE7E8",()=>Stop(name));
        else MenuAction(menu,"启动实例","\uE768",()=>Launch(name));
        menu.IsOpen=true;
    }
    void AddMenu(Button source){
        var menu=new ContextMenu{PlacementTarget=source,Placement=PlacementMode.Bottom};
        if(tabScroll.ScrollableWidth>0){
            foreach(string t in tabs)MenuAction(menu,"切换 · "+t,"\uE8A7",()=>{if(CanChangeTab())SelectTab(t);});
            menu.Items.Add(new Separator());
        }
        foreach(string name in Vms.Keys.OrderByDescending(Running).ThenBy(x=>x)){
            var owner=HostOf(name);
            if(owner==this&&Running(name))continue;
            if(owner==null||owner==this)
                MenuAction(menu,"启动 · "+name,"\uE768",()=>Launch(name));
            else MenuAction(menu,"移入 · "+name,"\uE8C4",()=>owner.MoveTab(name,this));
        }
        if(menu.Items.Count!=0&&!(menu.Items[menu.Items.Count-1] is Separator))menu.Items.Add(new Separator());
        MenuAction(menu,"查看全部实例","\uE80F",()=>{Home.FocusWindow();Home.Go(0);});
        menu.IsOpen=true;
    }
}
