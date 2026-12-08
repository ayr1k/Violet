using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Input;

// Profile coordinates live in the logical Android display, never the WPF window.
sealed class TouchBinding {
    public string Key {get;set;}
    public double X {get;set;}
    public double Y {get;set;}
    public double Radius {get;set;}
    public const string Stick="WASD";
    public static readonly string[] MouseKeys={"MouseLeft","MouseRight","MouseMiddle","MouseXButton1","MouseXButton2"};
    public static readonly string[] Directions={"W","A","S","D"};
    public static bool Allowed(string name){
        if(MouseKeys.Contains(name))return true;
        Key k;
        if(!Enum.TryParse<Key>(name,out k)||k.ToString()!=name)return false;
        return (k>=System.Windows.Input.Key.A&&k<=System.Windows.Input.Key.Z)||
            (k>=System.Windows.Input.Key.D0&&k<=System.Windows.Input.Key.D9)||
            (k>=System.Windows.Input.Key.NumPad0&&k<=System.Windows.Input.Key.NumPad9)||
            new[]{"Space","Tab","Enter","Return","LeftShift","RightShift","LeftCtrl","RightCtrl","Up","Down","Left","Right","Back","F1","F2","F3","F4","F12","OemMinus","OemPlus","OemComma","OemPeriod"}.Contains(name);
    }
    public static string Label(string key){
        switch(key){
            case "MouseLeft":return "左键";case "MouseRight":return "右键";case "MouseMiddle":return "中键";
            case "MouseXButton1":return "侧键 1";case "MouseXButton2":return "侧键 2";
            case "Space":return "空格";case "Return":return "Enter";
            default:return key.Length==2&&key[0]=='D'&&char.IsDigit(key[1])?key.Substring(1):key;
        }
    }
}
sealed class KeyProfile {
    public bool Enabled {get;set;}
    public List<TouchBinding> Items {get;set;}
    public KeyProfile(){Enabled=true;Items=new List<TouchBinding>();}
    public void Validate(){
        if(Items==null||Items.Count>48)throw new InvalidDataException("最多可设置 48 个键位。");
        var names=new HashSet<string>();
        foreach(var b in Items){
            if(b==null||!(b.X>=0&&b.X<=1&&b.Y>=0&&b.Y<=1&&b.Radius>=0&&b.Radius<=.35))
                throw new InvalidDataException("键位坐标无效。");
            bool stick=b.Key==TouchBinding.Stick;
            if(stick?b.Radius<.03:!TouchBinding.Allowed(b.Key))throw new InvalidDataException("请选择有效的键位或摇杆半径。");
            foreach(var k in stick?TouchBinding.Directions:new[]{b.Key})
                if(!names.Add(k))throw new InvalidDataException("按键重复或与摇杆冲突 · "+k);
        }
    }
    public static KeyProfile Load(string file){
        if(!File.Exists(file))return new KeyProfile();
        if(new FileInfo(file).Length>65536)throw new InvalidDataException("映射配置过大。");
        var p=new JavaScriptSerializer().Deserialize<KeyProfile>(File.ReadAllText(file));
        if(p==null)throw new InvalidDataException("无法读取映射配置。");
        p.Validate();return p;
    }
    public void Save(string file){
        Validate();Directory.CreateDirectory(Path.GetDirectoryName(file));
        var tmp=file+"."+Guid.NewGuid().ToString("N");
        try{
            File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(this));
            if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    public static Rect Fit(double width,double height,int w,int h){
        double scale=Math.Min(width/w,height/h);
        return new Rect((width-w*scale)/2,(height-h*scale)/2,w*scale,h*scale);
    }
}

// Use stable contact IDs. A direction change moves the same finger, even for
// diagonals or opposite keys. All buttons share one multi-touch gesture.
sealed class KeyDriver {
    readonly Dictionary<string,int> contacts=new Dictionary<string,int>();
    readonly HashSet<string> held=new HashSet<string>();
    readonly KeyProfile profile;
    readonly Action<byte,int,int> send;
    readonly int w,h;
    public KeyDriver(KeyProfile p,int width,int height,Action<byte,int,int> emit){
        p.Validate();profile=p;w=width;h=height;send=emit;
    }
    static int Norm(double p){return (int)Math.Round(32767*Math.Max(0,Math.Min(1,p)));}
    bool Start(string key,double x,double y){
        if(contacts.Count>=10)return false;
        int id=0;while(contacts.ContainsValue(id))id++;
        contacts[key]=id;send((byte)(144+id),Norm(x),Norm(y));return true;
    }
    void End(string key){
        int id;if(!contacts.TryGetValue(key,out id))return;
        contacts.Remove(key);send((byte)(176+id),0,0);
    }
    public void Cancel(){
        if(contacts.Count>0)send(190,0,0);
        contacts.Clear();held.Clear();
    }
    public bool Input(string key,bool down){
        if(!profile.Enabled)return false;
        bool direction=TouchBinding.Directions.Contains(key);
        var b=profile.Items.FirstOrDefault(i=>i.Key==key||(direction&&i.Key==TouchBinding.Stick));
        if(b==null)return false;
        if(down?!held.Add(key):!held.Remove(key))return true;
        if(b.Key!=TouchBinding.Stick){
            if(down)Start(key,b.X,b.Y);else End(key);
            return true;
        }
        if(!TouchBinding.Directions.Any(held.Contains)){End(b.Key);return true;}
        if(!contacts.ContainsKey(b.Key)&&!Start(b.Key,b.X,b.Y))return true;
        int dx=(held.Contains("D")?1:0)-(held.Contains("A")?1:0);
        int dy=(held.Contains("S")?1:0)-(held.Contains("W")?1:0);
        double radius=b.Radius*Math.Min(w,h)/Math.Max(1,Math.Sqrt(dx*dx+dy*dy));
        send((byte)(160+contacts[b.Key]),Norm(b.X+dx*radius/w),Norm(b.Y+dy*radius/h));
        return true;
    }
    // An unbound left click can still interact with the app during a gesture.
    public bool Direct(byte buttons,int x,int y,int fw,int fh){
        if(!profile.Enabled||fw<=0||fh<=0)return false;
        int id;
        bool moving=contacts.TryGetValue("direct",out id);
        if(!moving&&(contacts.Count==0||buttons!=1))return false;
        if(moving&&(buttons&1)==0){End("direct");return true;}
        var bounds=KeyProfile.Fit(fw,fh,w,h);
        double u=(x*fw/32767.0-bounds.X)/bounds.Width,v=(y*fh/32767.0-bounds.Y)/bounds.Height;
        if(moving)send((byte)(160+id),Norm(u),Norm(v));
        else if(u>=0&&u<=1&&v>=0&&v<=1)Start("direct",u,v);
        return true;
    }
}
