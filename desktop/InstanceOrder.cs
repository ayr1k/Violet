using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

partial class Shell {
    sealed class InstanceCard {
        public const double Gap=12, MinWidth=224, MaxWidth=280;
        public readonly string Name,SearchText;
        public readonly Border Cover;
        public InstanceCard(string name,string searchText,Border cover){
            Name=name;SearchText=searchText;Cover=cover;
        }
        public static double WidthFor(double viewport,bool rows){
            if(rows)return Math.Floor(viewport);
            double compact=Math.Max(MinWidth,Math.Floor(viewport/2)-Gap);
            return Math.Max(0,Math.Min(viewport-Gap,Math.Min(MaxWidth,compact)));
        }
    }

    sealed class InstanceGrid:WrapPanel {
        readonly bool rows;
        public InstanceGrid(bool rows){this.rows=rows;}
        protected override Size MeasureOverride(Size constraint){
            double available=Double.IsInfinity(constraint.Width)?InstanceCard.MaxWidth+InstanceCard.Gap:constraint.Width;
            double width=InstanceCard.WidthFor(available,rows);
            ItemWidth=rows?width:width+InstanceCard.Gap;
            if(!rows){
                double height=Math.Min(192,Math.Max(104,width*.72));
                foreach(Border card in Children)((InstanceCard)card.Tag).Cover.Height=height;
            }
            return base.MeasureOverride(constraint);
        }
    }

    const string InstanceDragFormat="Violet.InstanceOrder";
    bool draggingInstance;

    List<string> OrderedInstances(){
        var defaults=Vms.Keys.OrderByDescending(n=>Vms.Obj(n).S("kind")=="android")
            .ThenByDescending(n=>ContainsQuery(Vms.Obj(n).S("iso"),"bliss-v16.")||Alpine(n)).ThenBy(n=>n);
        return (prefs.InstanceOrder??Enumerable.Empty<string>()).Where(n=>n!=null&&Vms.ContainsKey(n))
            .Concat(defaults).Distinct(StringComparer.Ordinal).ToList();
    }

    bool MoveInstance(string name,string target){
        var order=OrderedInstances();
        int from=order.IndexOf(name),to=order.IndexOf(target);
        if(from<0||to<0||from==to)return false;
        order.RemoveAt(from);order.Insert(to,name);
        prefs.InstanceOrder=order;SavePreferences();
        return true;
    }

    void EnableInstanceDrag(Border card,Func<string> source,Action<string> setSource){
        string name=((InstanceCard)card.Tag).Name;
        card.AllowDrop=true;
        card.Cursor=Cursors.SizeAll;
        var idle=card.BorderBrush;
        var highlight=B(Purple);
        Point? pressed=null;
        card.PreviewMouseLeftButtonDown+=(s,e)=>pressed=e.GetPosition(card);
        card.PreviewMouseLeftButtonUp+=(s,e)=>pressed=null;
        card.MouseLeave+=(s,e)=>pressed=null;
        card.PreviewMouseMove+=(s,e)=>{
            if(!pressed.HasValue||e.LeftButton!=MouseButtonState.Pressed||draggingInstance)return;
            var delta=e.GetPosition(card)-pressed.Value;
            if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance&&
                Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            pressed=null;
            var data=new DataObject();data.SetData(InstanceDragFormat,name,false);
            setSource(name);draggingInstance=true;card.BorderBrush=highlight;
            try{DragDrop.DoDragDrop(card,data,DragDropEffects.Move);}
            finally{setSource(null);draggingInstance=false;card.BorderBrush=idle;}
        };
        Func<DragEventArgs,bool> valid=e=>card.IsLoaded&&source()!=null&&source()!=name&&
            e.Data.GetDataPresent(InstanceDragFormat,false)&&(e.Data.GetData(InstanceDragFormat,false) as string)==source();
        card.PreviewDragOver+=(s,e)=>{
            bool allowed=valid(e);e.Effects=allowed?DragDropEffects.Move:DragDropEffects.None;
            if(source()!=name)card.BorderBrush=allowed?highlight:idle;
            e.Handled=true;
        };
        card.PreviewDragLeave+=(s,e)=>{if(source()!=name)card.BorderBrush=idle;};
        card.PreviewDrop+=(s,e)=>{
            card.BorderBrush=idle;
            bool moved=valid(e)&&MoveInstance(source(),name);
            e.Effects=moved?DragDropEffects.Move:DragDropEffects.None;e.Handled=true;
            if(moved)Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{if(page==0)Go(0);}));
        };
    }
}
