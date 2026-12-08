using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

partial class Shell {
    sealed class KeyEditor:Window {
        readonly Canvas layer=new Canvas{Background=Brushes.Transparent,ClipToBounds=true};
        readonly TextBlock note=T("",13,Muted),selection=T("",15,Ink,true);
        readonly Slider radius=new Slider{Minimum=3,Maximum=35,TickFrequency=1,IsSnapToTickEnabled=true};
        readonly CheckBox enabled=new CheckBox{Content="在此应用中启用映射"};
        readonly Button remove,stick;
        readonly int width,height;
        readonly KeyProfile profile;
        TouchBinding selected;
        bool dragging,updating;
        Point offset;
        Rect Bounds{get{return KeyProfile.Fit(layer.ActualWidth,layer.ActualHeight,width,height);}}
        public KeyEditor(Shell owner,string package,KeyProfile draft,BitmapSource source,int w,int h){
            if(!owner.check)Owner=owner;
            profile=draft;width=w;height=h;
            Title="键鼠映射 · "+package;Width=1080;Height=720;MinWidth=790;MinHeight=550;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;
            Background=B("#F6F4FF");FontFamily=owner.FontFamily;FontSize=14;
            var shot=source.CloneCurrentValue();shot.Freeze();
            var frame=new Grid{Background=B("#0F0E18"),ClipToBounds=true};
            frame.Children.Add(new Image{Source=shot,Stretch=Stretch.Uniform});
            frame.Children.Add(layer);
            enabled.IsChecked=draft.Enabled;
            note.TextWrapping=TextWrapping.Wrap;
            note.TextTrimming=TextTrimming.None;
            var hint=T("单击画面放置触点，再按键盘上的键，或选择下方鼠标键。拖动标记可调整位置。",14,Muted);
            hint.TextWrapping=TextWrapping.Wrap;hint.TextTrimming=TextTrimming.None;
            var mouse=new WrapPanel();
            foreach(string key in TouchBinding.MouseKeys){
                var name=key;var btn=Btn(TouchBinding.Label(key),()=>Assign(name));
                btn.Padding=new Thickness(9,6,9,6);btn.Margin=new Thickness(0,0,5,5);mouse.Children.Add(btn);
            }
            stick=Btn("添加 WASD 摇杆",AddStick,"\uE710");
            remove=Btn("删除选中键位",Delete,"\uE74D");
            radius.ValueChanged+=(s,e)=>{
                if(!updating&&selected!=null&&selected.Key==TouchBinding.Stick){
                    selected.Radius=radius.Value/100;Draw();
                }
            };
            var side=Col(selection,hint.Space(0,10,0,15),mouse,stick.Space(0,12,0,12),
                T("摇杆半径 · 按短边比例",13,Muted),radius.Space(0,7,0,14),remove,
                note.Space(0,12,0,0));
            var sidebar=Box(Scroll(side),White,12,15);sidebar.Width=252;
            var bar=Pair(Col(T("键鼠映射",23,Ink,true),T(package,13,Muted).Space(0,3,0,0)),enabled);
            var cancel=Btn("取消",()=>DialogResult=false);cancel.IsCancel=true;
            var save=Btn("保存",Accept,"",true);
            var footer=Pair(T("单击标记改键   ·   右键或 Delete 删除   ·   Esc 取消",13,Muted),Row(cancel.Space(0,0,8,0),save));
            var layout=new DockPanel{Margin=new Thickness(18)};
            DockPanel.SetDock(bar,Dock.Top);DockPanel.SetDock(footer,Dock.Bottom);
            layout.Children.Add(bar.Space(0,0,0,14));layout.Children.Add(footer.Space(0,14,0,0));
            layout.Children.Add(Pair(frame,sidebar.Space(14,0,0,0)));Content=StackTop(TitleStrip(this,true),layout);
            layer.SizeChanged+=(s,e)=>Draw();
            layer.MouseLeftButtonDown+=(s,e)=>{
                var pt=e.GetPosition(layer);var r=Bounds;
                var hit=Hit(e.OriginalSource as DependencyObject);
                if(hit==null&&!r.Contains(pt))return;
                if(hit==null)Place((pt.X-r.X)/r.Width,(pt.Y-r.Y)/r.Height);
                else Select(hit);
                if(selected==null)return;
                offset=new Point(pt.X-r.X-selected.X*r.Width,pt.Y-r.Y-selected.Y*r.Height);
                dragging=layer.CaptureMouse();e.Handled=true;
            };
            layer.MouseMove+=(s,e)=>{
                if(!dragging||selected==null||e.LeftButton!=MouseButtonState.Pressed)return;
                var pt=e.GetPosition(layer);var r=Bounds;
                MoveTo((pt.X-offset.X-r.X)/r.Width,(pt.Y-offset.Y-r.Y)/r.Height);
            };
            layer.MouseLeftButtonUp+=(s,e)=>{dragging=false;layer.ReleaseMouseCapture();};
            layer.LostMouseCapture+=(s,e)=>dragging=false;
            layer.MouseRightButtonDown+=(s,e)=>{
                var hit=Hit(e.OriginalSource as DependencyObject);
                if(hit!=null){Select(hit);Delete();}e.Handled=true;
            };
            PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Escape)return;
                if(e.Key==Key.Delete){Delete();e.Handled=true;return;}
                if(selected==null||selected.Key==TouchBinding.Stick)return;
                var key=e.Key==Key.System?e.SystemKey:e.Key;
                if(key==Key.F4&&(Keyboard.Modifiers&ModifierKeys.Alt)!=0)return;
                if(!e.IsRepeat)Assign(key.ToString());
                e.Handled=true;
            };
            Select(null);
        }
        TouchBinding Hit(DependencyObject target){
            while(target!=null&&target!=layer){
                var f=target as FrameworkElement;
                if(f!=null&&f.Tag is TouchBinding)return (TouchBinding)f.Tag;
                target=VisualTreeHelper.GetParent(target);
            }
            return null;
        }
        void Select(TouchBinding b){
            if(selected!=null&&selected.Key==null&&selected!=b)profile.Items.Remove(selected);
            selected=b;note.Text="";
            updating=true;
            radius.IsEnabled=b!=null&&b.Key==TouchBinding.Stick;
            radius.Value=radius.IsEnabled?b.Radius*100:10;
            updating=false;remove.IsEnabled=b!=null;Draw();
        }
        public void Place(double x,double y){
            Select(null);
            if(profile.Items.Count>=48){note.Text="已达到 48 个键位上限。";return;}
            var b=new TouchBinding{X=x,Y=y};profile.Items.Add(b);Select(b);
        }
        public void MoveTo(double x,double y){
            if(selected==null)return;
            selected.X=Math.Max(0,Math.Min(1,x));selected.Y=Math.Max(0,Math.Min(1,y));Draw();
        }
        public void AddStick(){
            Select(null);
            if(profile.Items.Any(i=>TouchBinding.Directions.Contains(i.Key))){note.Text="请先移除单独绑定的 W、A、S 或 D。";return;}
            if(profile.Items.Count>=48||profile.Items.Any(i=>i.Key==TouchBinding.Stick))return;
            var b=new TouchBinding{Key=TouchBinding.Stick,X=.2,Y=.73,Radius=.1};
            profile.Items.Add(b);Select(b);
        }
        public void Assign(string key){
            if(selected==null||selected.Key==TouchBinding.Stick){note.Text="请先在画面上选择或新建触点。";return;}
            if(!TouchBinding.Allowed(key)){note.Text="该键不可用。F5 到 F11 留给运行窗口。";return;}
            if(profile.Items.Any(i=>i!=selected&&(i.Key==key||(i.Key==TouchBinding.Stick&&TouchBinding.Directions.Contains(key))))){
                note.Text="该键已经绑定，请选择其他按键。";return;
            }
            selected.Key=key;note.Text="";Draw();
        }
        public void Delete(){
            if(selected!=null)profile.Items.Remove(selected);
            Select(null);
        }
        void Accept(){
            if(profile.Items.Any(i=>i.Key==null)){note.Text="还有未分配的触点，按键绑定或删除后再保存。";return;}
            try{profile.Validate();profile.Enabled=enabled.IsChecked==true;DialogResult=true;}
            catch(InvalidDataException ex){note.Text=ex.Message;}
        }
        void Draw(){
            layer.Children.Clear();var r=Bounds;
            stick.IsEnabled=!profile.Items.Any(i=>i.Key==TouchBinding.Stick);
            selection.Text=selected==null?"已设置 "+profile.Items.Count+" 个键位":selected.Key==null?"请按下一个键":
                selected.Key==TouchBinding.Stick?"WASD · 半径 "+Math.Round(selected.Radius*100)+"%":"当前键位 · "+TouchBinding.Label(selected.Key);
            foreach(var b in profile.Items){
                bool pad=b.Key==TouchBinding.Stick;
                var label=T(b.Key==null?"?":TouchBinding.Label(b.Key),13,White,true);
                label.HorizontalAlignment=HorizontalAlignment.Center;
                var chip=Box(label,b==selected?"#EB663BE6":"#CA17132D",30,0);
                chip.BorderBrush=B(b==selected?"#CFC2FF":White);chip.BorderThickness=new Thickness(2);
                chip.Tag=b;chip.Cursor=Cursors.SizeAll;
                chip.Width=pad?Math.Max(52,b.Radius*2*Math.Min(r.Width,r.Height)):Math.Max(40,label.Text.Length*10+14);
                chip.Height=pad?chip.Width:40;chip.CornerRadius=new CornerRadius(chip.Height/2);
                if(pad&&chip.Width>=76){
                    var rose=new Grid{Margin=new Thickness(6)};
                    foreach(string key in TouchBinding.Directions){
                        var letter=T(key,13,White,true);
                        letter.HorizontalAlignment=key=="A"?HorizontalAlignment.Left:key=="D"?HorizontalAlignment.Right:HorizontalAlignment.Center;
                        letter.VerticalAlignment=key=="W"?VerticalAlignment.Top:key=="S"?VerticalAlignment.Bottom:VerticalAlignment.Center;
                        rose.Children.Add(letter);
                    }
                    var hub=Box(null,"#BFFFFFFF",10);hub.Width=hub.Height=16;
                    rose.Children.Add(hub);chip.Child=rose;
                }
                Canvas.SetLeft(chip,r.X+b.X*r.Width-chip.Width/2);Canvas.SetTop(chip,r.Y+b.Y*r.Height-chip.Height/2);
                layer.Children.Add(chip);
            }
        }
    }
}
