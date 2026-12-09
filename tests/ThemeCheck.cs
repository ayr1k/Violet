using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using System.Collections.Generic;

partial class Shell {
    [DllImport("dwmapi.dll",ExactSpelling=true)]
    static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);

    static void CheckWindowFrame(Window window){
        Pass(WindowChrome.GetWindowChrome(window).GlassFrameThickness==new Thickness(1),"composited window frame");
        if(Environment.OSVersion.Version.Build<22000)return;
        var handle=new WindowInteropHelper(window).Handle;
        int radius;
        Pass(DwmGetWindowAttribute(handle,DwmCornerPreference,out radius,sizeof(int))==0&&radius==DwmRound,
            "Windows 11 receives regular rounded corners");
    }
    static IEnumerable<T> Parts<T>(DependencyObject root) where T:DependencyObject {
        if(root is T)yield return (T)root;
        for(int j=0;j<VisualTreeHelper.GetChildrenCount(root);j++)
            foreach(var part in Parts<T>(VisualTreeHelper.GetChild(root,j)))yield return part;
    }
    static void Pass(bool condition,string label){
        if(!condition)throw new Exception("FAIL "+label);
        Console.WriteLine("PASS "+label);
    }
    static void Shot(FrameworkElement element,string path,FrameworkElement flyout=null,int maxHeight=1024){
        element.UpdateLayout();
        var image=new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth),Math.Min(maxHeight,(int)Math.Ceiling(element.ActualHeight)),96,96,PixelFormats.Pbgra32);
        var canvas=new DrawingVisual();
        using(var context=canvas.RenderOpen()){
            context.DrawRectangle(new VisualBrush(element){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(element.RenderSize)},null,new Rect(element.RenderSize));
            if(flyout!=null){
                var point=element.PointFromScreen(flyout.PointToScreen(new Point()));
                context.DrawRectangle(new VisualBrush(flyout){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(flyout.RenderSize)},null,new Rect(new Point(Math.Round(point.X),Math.Round(point.Y)),flyout.RenderSize));
            }
        }
        image.Render(canvas);Png(image,path+".png");
    }
    static void VerifyCapture(){
        var held=new CapturedKeys();var queue=new LinkedList<byte[]>();
        held.Queue(queue,219,true);held.Queue(queue,18,true);held.Queue(queue,18,true);
        Pass(held.Release(queue)&&!held.Release(queue)&&!held.Queue(queue,18,false)&&
             queue.All(b=>b.Length==5&&(b[0]==129||b[0]==128))&&
             queue.Select(b=>b[0]==129?b[1]:-b[1]).SequenceEqual(new[]{219,18,18,-18,-219}),"Win+E auto repeat and reverse release on Esc");
        var sent=new List<int>();var owner=new IntPtr(1234);int released=0;
        using(var keyboard=new KeyboardCapture(owner,(scan,down)=>sent.Add(down?scan:-scan),()=>released++)){
            foreach(var sample in new[]{new[]{91,91,1,219},new[]{92,92,1,220},new[]{164,56,0,56},new[]{9,15,0,15},
                new[]{115,62,0,62},new[]{121,68,0,68},new[]{122,87,0,87},new[]{163,29,1,157},new[]{46,83,1,211}}){
                int i=sent.Count;
                Pass(keyboard.Route(owner,(uint)sample[0],(uint)sample[1],(uint)sample[2])&&
                    keyboard.Route(owner,(uint)sample[0],(uint)sample[1],(uint)sample[2]|128)&&sent[i]==sample[3]&&sent[i+1]==-sample[3],"scan down/up "+sample[3]);
            }
            int count=sent.Count;
            Pass(keyboard.Route(owner,27,1,0)&&released==1&&count==sent.Count&&!keyboard.Route(owner,91,91,1),"Esc releases once without forwarding");
        }
        using(var keyboard=new KeyboardCapture(owner,(scan,down)=>{throw new Exception("foreign input");},()=>released++))
            Pass(!keyboard.Route(new IntPtr(5),91,91,1)&&released==2&&!keyboard.Route(owner,91,91,1),"focus guard and stale events");
    }
    async Task ExerciseTheme(string dir){
        while(busy||state==null)await Task.Delay(50);
        timer.Stop();
        CheckWindowFrame(this);
        foreach(string k in new[]{"qemu","adb","emulator"})state.Obj("host")[k]="";
        Go(3);await Task.Delay(120);
        var box=Parts<ComboBox>(root).First();
        var placement=Parts<ComboBox>(root).Last();
        Pass(Parts<Button>(nav).All(b=>b.FocusVisualStyle==null&&b.Tag as string=="Navigation"),"sidebar without outline");
        Pass(Report(state).Contains("恢复检查")&&!Report(state).Contains(RootPath),"local diagnostics omit paths");
        var red=Parts<Button>(root).First(b=>AutomationProperties.GetName(b)=="关闭");
        var yellow=Parts<Button>(root).First(b=>AutomationProperties.GetName(b)=="最小化");
        var green=Parts<Button>(root).First(b=>AutomationProperties.GetName(b)=="最大化");
        Pass(box.SelectedIndex==0&&red.ActualWidth>=24&&red.TranslatePoint(new Point(),root).X<40,"settings default and caption hit area");
        Shot(root,Path.Combine(dir,"settings"),null,485);
        box.IsDropDownOpen=true;await Task.Delay(170);
        var popup=(Popup)box.Template.FindName("PART_Popup",box);
        var panel=(FrameworkElement)popup.Child;
        var items=Parts<ComboBoxItem>(panel).ToArray();
        Pass(popup.IsOpen&&panel.ActualWidth>=box.ActualWidth&&items.Length==2&&items[0].IsSelected,"popup width and two options");
        Pass(Parts<TextBlock>(items[0]).Any(t=>t.Text=="最小化到系统托盘")&&Parts<TextBlock>(items[1]).Any(t=>t.Text=="退出 Violet"),"option labels");
        Pass(Parts<System.Windows.Shapes.Path>(items[0]).Single().IsVisible&&!Parts<System.Windows.Shapes.Path>(items[1]).Single().IsVisible,"selected checkmark only");
        Shot(root,Path.Combine(dir,"open"),panel,485);
        box.IsDropDownOpen=false;
        box.SelectedIndex=1;Pass(prefs.ExitOnClose,"preference change");
        box.SelectedIndex=0;Pass(!prefs.ExitOnClose,"preference restored");
        placement.SelectedIndex=1;await Task.Delay(100);
        Func<Button,double> x=b=>b.TranslatePoint(new Point(),root).X;
        Pass(x(red)>x(green)&&x(green)>x(yellow)&&x(yellow)>root.ActualWidth-110,"right yellow green red");
        preferencesPath=null;prefs=new Preferences();LoadPreferences();
        Pass(prefs.WindowsButtons,"layout persisted");
        Shot(root,Path.Combine(dir,"right"));
        placement.SelectedIndex=0;await Task.Delay(70);
        Pass(x(red)<x(yellow)&&x(yellow)<x(green)&&x(red)<40,"left red yellow green");
        var f=new Form(this,"选择镜像","完成"){Opacity=0,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.CenterScreen};
        var edit=f.Pick("启动 ISO",Enumerable.Range(1,45).Select(i=>"image-"+i+".iso"),true);
        f.Show();await Task.Delay(120);
        CheckWindowFrame(f);
        var frame=(Border)f.Content;
        Pass(frame.BorderThickness==new Thickness(1)&&((SolidColorBrush)frame.BorderBrush).Color==((SolidColorBrush)B(WindowEdge)).Color&&
            ((SolidColorBrush)frame.Background).Color==Colors.White,
            "dialog has a distinct white surface and an even outline");
        var text=(TextBox)edit.Template.FindName("PART_EditableTextBox",edit);
        text.Text="other.iso";Pass(edit.Text=="other.iso","editable input");
        edit.IsDropDownOpen=true;await Task.Delay(120);
        var drop=(Popup)edit.Template.FindName("PART_Popup",edit);
        var list=Parts<ScrollViewer>(drop.Child).First();
        Pass(list.ScrollableHeight>0&&list.ActualHeight<=314,"long list scrolls");
        edit.SelectedIndex=44;edit.IsDropDownOpen=false;await Task.Delay(60);
        Pass(edit.Text=="image-45.iso","last item selection");
        f.Close();
        var menu=new ContextMenu{PlacementTarget=box};
        var group=new MenuItem{Header="画面与录制"};
        group.Items.Add(new MenuItem{Header="保存截图",Icon=I("\uE722",15,Purple)});
        group.Items.Add(new MenuItem{Header="录制画面   F9"});
        menu.Items.Add(group);menu.Items.Add(new Separator());menu.Items.Add(new MenuItem{Header="自定义工具栏…"});
        menu.IsOpen=true;await Task.Delay(120);group.IsSubmenuOpen=true;await Task.Delay(150);
        var sub=(Popup)group.Template.FindName("PART_Popup",group);
        Pass(sub.IsOpen&&Parts<MenuItem>(sub.Child).Count()==2,"nested popup");
        Shot((FrameworkElement)sub.Child,Path.Combine(dir,"submenu"));
        group.IsSubmenuOpen=false;menu.IsOpen=false;
        VerifyCapture();
        var view=new Grid();screen=new Image();viewport=new Grid();viewport.Children.Add(screen);view.Children.Add(viewport);
        pane.Child=view;SwitchFullscreen();await Task.Delay(100);
        Pass(inputHint!=null&&!inputHint.IsHitTestVisible&&((TextBlock)inputHint.Child).Text=="按 F11 退出全屏"&&inputHint.HorizontalAlignment==HorizontalAlignment.Right,"full screen hint, input transparent");
        confined=true;UpdateInputHint();
        Pass(((TextBlock)inputHint.Child).Text.Contains("Esc")&&((TextBlock)inputHint.Child).Text.Contains("F11"),"captured hint");
        ReleaseCursor();SwitchFullscreen();await Task.Delay(80);
        Pass(!full&&inputHint==null&&viewport.Parent==view,"fullscreen cleanup");
        var home=Path.GetFullPath(RootPath);
        if(!String.Equals(home,Path.Combine(dir,"home"),StringComparison.OrdinalIgnoreCase)||Vms.Count!=0)
            throw new Exception("Expected an empty disposable workspace");
        await Task.Run(()=>Bridge.Call("instance_create",new{name="qa-private",kind="linux",installed_gib=1}));
        var summary=Report(await Task.Run(()=>Bridge.Call("inventory")));
        Pass(summary.Contains("副本一致")&&!summary.Contains(home)&&!summary.Contains("qa-private"),"verified index, diagnostic privacy");
        File.WriteAllText(Path.Combine(home,"state.json"),"{broken");
        state=null;check=false;Refresh();
        while(busy)await Task.Delay(40);
        check=true;await Task.Delay(90);
        Pass(state==null&&Parts<TextBlock>(pane).Any(t=>t.Text=="无法读取工作区"),"startup recovery page");
        await RestoreConfirmedIndex();await Task.Delay(90);
        Pass(page==0&&Vms.ContainsKey("qa-private")&&Directory.GetFiles(Path.Combine(home,"backups"),"*.damaged").Length==1,"recovered library and preserved original");
        Go(3);await Task.Delay(80);
        green.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pass(WindowState==WindowState.Maximized&&AutomationProperties.GetName(green)=="还原","maximize and restore label");
        green.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pass(WindowState==WindowState.Normal,"restore");
        yellow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pass(WindowState==WindowState.Minimized,"minimize");
        WindowState=WindowState.Normal;
        InstallTray();check=false;red.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(160);
        Pass(inTray&&!IsVisible&&tray.Visible,"red button hides to tray");check=true;
        RestoreManager();await Task.Delay(110);
        Pass(IsVisible&&!red.IsKeyboardFocused&&!red.Focusable&&red.FocusVisualStyle==null&&
            !green.Focusable&&!yellow.Focusable,"tray restore without caption focus frame");
        DisposeTray();
    }
    [STAThread]public static int ThemeMain(string[] args){
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        using(var stream=System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Styles"))
            app.Resources=(ResourceDictionary)System.Windows.Markup.XamlReader.Load(stream);
        var win=new Shell{Opacity=0,ShowInTaskbar=false,ShowActivated=false,check=true};
        win.Loaded+=async (s,e)=>{
            try{await win.ExerciseTheme(args[0]);app.Shutdown(0);}
            catch(Exception ex){Console.WriteLine(ex);app.Shutdown(1);}
        };
        return app.Run(win);
    }
}
static class ThemeCheck {
    [STAThread]static int Main(string[] args){return Shell.ThemeMain(args);}
}
