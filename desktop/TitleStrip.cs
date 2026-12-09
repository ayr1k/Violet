using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Shapes;

partial class Shell {
    Action<bool> positionButtons;
    const string DialogSurface="#FFFFFF",DialogTitle="#EEE9FA",WindowEdge="#AC9BC8";
    const int DwmCornerPreference=33, DwmBorderColor=34, DwmRound=2;
    [DllImport("dwmapi.dll",ExactSpelling=true)]
    static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);

    static FrameworkElement DialogFrame(Window window,FrameworkElement body,bool controls=false){
        window.Background=B(DialogSurface);
        var title=TitleStrip(window,controls);
        return new Border{Background=window.Background,BorderBrush=B(WindowEdge),BorderThickness=new Thickness(1),
            Child=StackTop(title,body)};
    }
    // WindowChrome keeps caption dragging, double-click, resize and the system menu.
    static FrameworkElement TitleStrip(Window window,bool controls,bool main=false){
        int height=main?52:44;
        window.UseLayoutRounding=true;
        WindowChrome.SetWindowChrome(window,new WindowChrome{
            // A minimal glass frame leaves clipping to the desktop compositor instead of an aliased HWND region.
            CaptionHeight=height-(controls?6:0),GlassFrameThickness=new Thickness(1),CornerRadius=new CornerRadius(0),
            ResizeBorderThickness=new Thickness(controls?6:0),UseAeroCaptionButtons=false});
        window.SourceInitialized+=(s,e)=>{
            var hwnd=new WindowInteropHelper(window).Handle;
            int radius=DwmRound;
            if(DwmSetWindowAttribute(hwnd,DwmCornerPreference,ref radius,sizeof(int))!=0)return;
            var color=((SolidColorBrush)B(WindowEdge)).Color;
            int border=color.R|(color.G<<8)|(color.B<<16);
            DwmSetWindowAttribute(hwnd,DwmBorderColor,ref border,sizeof(int));
        };
        if(window.Icon==null)window.Icon=Resource("Mark",64);
        var strip=new Grid{Height=height,Background=B(main?"#F2EFFF":DialogTitle)};
        var dots=Row();dots.HorizontalAlignment=HorizontalAlignment.Left;
        dots.Margin=new Thickness(main?16:10,2,0,0);
        WindowChrome.SetIsHitTestVisibleInChrome(dots,true);
        Func<string,string,string,Action,Button> dot=(title,fill,shape,action)=>{
            var glyph=new System.Windows.Shapes.Path{Data=Geometry.Parse(shape),Stroke=B("#74231D"),
                StrokeThickness=1.4,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
                Width=10,Height=10,Opacity=0};
            if(dots.Children.Count>0)glyph.Stroke=B(dots.Children.Count==1?"#735000":"#09582C");
            var disk=new Grid{Width=15,Height=15};
            disk.Children.Add(new Ellipse{Fill=B(fill),Stroke=B("#18000000"),StrokeThickness=1});
            disk.Children.Add(glyph);
            var button=new Button{Content=disk,Style=(Style)Application.Current.FindResource("WindowAction"),
                Focusable=false,ToolTip=title,Width=26,Height=32};
            AutomationProperties.SetName(button,title);
            button.Click+=(s,e)=>action();
            Action reveal=()=>glyph.Opacity=dots.IsMouseOver||button.IsKeyboardFocused?1:0;
            dots.MouseEnter+=(s,e)=>reveal();dots.MouseLeave+=(s,e)=>reveal();
            button.IsKeyboardFocusWithinChanged+=(s,e)=>reveal();
            dots.Children.Add(button);return button;
        };
        dot("关闭","#FF625A","M2,2 L8,8 M8,2 L2,8",window.Close);
        if(controls){
            dot("最小化","#FFBF3D","M1.6,5 L8.4,5",()=>window.WindowState=WindowState.Minimized);
            var zoom=dot("最大化","#32C75B","M2,5 L2,2 5,2 M5,8 L8,8 8,5",
                ()=>window.WindowState=window.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized);
            window.StateChanged+=(s,e)=>{
                bool max=window.WindowState==WindowState.Maximized;
                zoom.ToolTip=max?"还原":"最大化";AutomationProperties.SetName(zoom,(string)zoom.ToolTip);
                ((System.Windows.Shapes.Path)((Grid)zoom.Content).Children[1]).Data=Geometry.Parse(max?
                    "M1,4 L4,4 4,1 M6,9 L6,6 9,6":"M2,5 L2,2 5,2 M5,8 L8,8 8,5");
            };
        }
        var label=T(window.Title,main?18:15,Ink,true);
        label.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("Title"){Source=window});
        var shell=window as Shell??window.Owner as Shell??Application.Current.MainWindow as Shell;
        if(main){
            var brand=Row(new Image{Source=window.Icon,Width=27,Height=27},label.Space(9,0,0,0));
            brand.HorizontalAlignment=HorizontalAlignment.Center;strip.Children.Add(brand);
            shell.brand=brand;strip.Children.Add(shell.BuildStrip());
        }else{
            double edge=controls?92:44;
            label.Margin=new Thickness(edge,0,edge,0);label.TextAlignment=TextAlignment.Center;
            label.ToolTip=window.Title;strip.Children.Add(label);
        }
        var close=dots.Children[0];
        Action<bool> position=right=>{
            if(main)shell.tabBar.Margin=new Thickness(right?12:102,2,right?114:36,0);
            dots.HorizontalAlignment=right?HorizontalAlignment.Right:HorizontalAlignment.Left;
            int edge=main?16:10;
            dots.Margin=new Thickness(right?0:edge,2,right?edge:0,0);
            if(controls&&dots.Children.IndexOf(close)!=(right?2:0)){
                dots.Children.Remove(close);dots.Children.Insert(right?2:0,close);
            }
        };
        if(main)shell.positionButtons=position;
        position(shell!=null&&shell.prefs.WindowsButtons);
        strip.Children.Add(dots);
        return strip;
    }
}
