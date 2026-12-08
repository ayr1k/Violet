using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;

// The manager and the offline Violet client share a single per-user Run value.
// Neither discovery nor a status read creates a key or changes a login preference.
static class VioStartup {
    const string Key=@"Software\Microsoft\Windows\CurrentVersion\Run", Name="VioDroid";
    internal const string Flag="--autostart";
    internal static string Command(string exe){
        if(string.IsNullOrEmpty(exe)||!System.Text.RegularExpressions.Regex.IsMatch(exe,@"\A[A-Za-z]:\\")||
           exe.IndexOf('"')>=0||!string.Equals(Path.GetFileName(exe),"VioDroid.exe",StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择本机上的 VioDroid.exe。");
        return "\""+Path.GetFullPath(exe)+"\" "+Flag;
    }
    internal static bool Same(string value,string exe){
        return string.Equals(value,Command(exe),StringComparison.OrdinalIgnoreCase);
    }
    internal static string Change(string current,string exe,bool enabled){
        string command=Command(exe);
        if(enabled&&command.Length>260)throw new IOException("程序路径过长，请改用较短的本地路径。");
        if(current!=null&&!Same(current,exe)){
            if(!enabled)return current;
            throw new IOException("另一目录已注册 VioDroid 启动项，请先在原程序中关闭自启动。");
        }
        return enabled?command:null;
    }
#if MANAGED
    // Integration tests never access Windows login settings.
    internal static string Simulated;
    internal static string Current {get{return Simulated;}}
    internal static void Set(string exe,bool enabled){Simulated=Change(Simulated,exe,enabled);}
#else
    static string Read(RegistryKey k){
        if(k==null)return null;
        object value=k.GetValue(Name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value==null?null:value as string??"<foreign>";
    }
    internal static string Current {get{using(var k=Registry.CurrentUser.OpenSubKey(Key))return Read(k);}}
    internal static void Set(string exe,bool enabled){
        using(var k=enabled?Registry.CurrentUser.CreateSubKey(Key):Registry.CurrentUser.OpenSubKey(Key,true)){
            string current=Read(k),next=Change(current,exe,enabled);
            if(current==next)return;
            if(next==null)k.DeleteValue(Name,false);
            else k.SetValue(Name,next,RegistryValueKind.String);
            if(Read(k)!=next)throw new IOException("Windows 没有保存启动设置。");
        }
    }
#endif
    internal static bool? State(string exe){
        try{return Same(Current,exe);}catch(Exception){return null;}
    }
    internal static CheckBox Toggle(string label){
        var box=new CheckBox{Content=label,VerticalAlignment=VerticalAlignment.Center,FontSize=13,
            Cursor=System.Windows.Input.Cursors.Hand,Foreground=new SolidColorBrush(Color.FromRgb(46,54,80)),
            ToolTip="登录 Windows 后在托盘启动 VioDroid，已配置的 Android 环境会一起启动。"};
        var row=new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
        var rail=new FrameworkElementFactory(typeof(Border),"rail");
        rail.SetValue(FrameworkElement.WidthProperty,34.0);rail.SetValue(FrameworkElement.HeightProperty,20.0);
        rail.SetValue(Border.CornerRadiusProperty,new CornerRadius(10));
        rail.SetValue(Border.BackgroundProperty,new SolidColorBrush(Color.FromRgb(180,190,208)));
        var dot=new FrameworkElementFactory(typeof(Border),"dot");
        dot.SetValue(Border.CornerRadiusProperty,new CornerRadius(7));dot.SetValue(Border.BackgroundProperty,Brushes.White);
        dot.SetValue(FrameworkElement.MarginProperty,new Thickness(3));dot.SetValue(FrameworkElement.WidthProperty,14.0);
        dot.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);
        rail.AppendChild(dot);row.AppendChild(rail);
        var caption=new FrameworkElementFactory(typeof(ContentPresenter));
        caption.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        caption.SetValue(FrameworkElement.MarginProperty,new Thickness(9,0,0,0));row.AppendChild(caption);
        var template=new ControlTemplate(typeof(CheckBox)){VisualTree=row};
        var on=new Trigger{Property=ToggleButton.IsCheckedProperty,Value=true};
        on.Setters.Add(new Setter(Border.BackgroundProperty,new SolidColorBrush(Color.FromRgb(16,113,231)),"rail"));
        on.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Right,"dot"));
        template.Triggers.Add(on);
        var disabled=new Trigger{Property=UIElement.IsEnabledProperty,Value=false};
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty,0.52));template.Triggers.Add(disabled);
        box.Template=template;
        System.Windows.Automation.AutomationProperties.SetName(box,label);
        return box;
    }
}
