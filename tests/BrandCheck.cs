using System;
using System.IO;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

static class BrandCheck {
    [STAThread]static void Main(string[] args){
        Application.EnableVisualStyles();
        var type=Assembly.Load(File.ReadAllBytes(args[0])).GetType("Setup",true);
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Static;
        var folder=Path.Combine(Path.GetDirectoryName(args[1]),"links-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string link=Path.Combine(folder,"Violet.lnk"),target=Path.Combine(args[1],"VioletDesktop.exe");
        Action<bool> shortcut=remove=>type.GetMethod("Shortcut",flags).Invoke(null,new object[]{args[1],remove,folder});
        shortcut(false);
        dynamic ws=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic l=ws.CreateShortcut(link);
        if(l.TargetPath!=target||l.IconLocation.Replace(", ",",")!=target+",0")throw new Exception("Shortcut properties");
        shortcut(true);
        if(File.Exists(link))throw new Exception("Removal");
        l.TargetPath=args[0];l.Save();
        shortcut(false);shortcut(true);
        if(!File.Exists(link)||ws.CreateShortcut(link).TargetPath!=args[0])throw new Exception("Unrelated link");
        Console.WriteLine("PASS shortcut target, icon, removal and unrelated shortcut protection");
        using(var icon=Icon.ExtractAssociatedIcon(args[0]))
        using(var a=icon.ToBitmap())
        using(var b=Icon.ExtractAssociatedIcon(target).ToBitmap())
        using(var cli=Icon.ExtractAssociatedIcon(Path.Combine(args[1],"violet.exe")).ToBitmap())
        using(var classic=Icon.ExtractAssociatedIcon(Path.Combine(args[1],"VioletClassic.exe")).ToBitmap()){
            int purple=0;
            for(int x=0;x<a.Width;x++)for(int y=0;y<a.Height;y++){
                var c=a.GetPixel(x,y);
                if(c!=b.GetPixel(x,y)||c!=cli.GetPixel(x,y)||c!=classic.GetPixel(x,y))throw new Exception("Brand mismatch");
                if(c.A>128&&c.B>c.G+35&&c.R>c.G)purple++;
            }
            if(purple<50)throw new Exception("Expected Violet icon");
            Console.WriteLine("PASS matching embedded icons in setup, desktop, CLI and classic");
            foreach(bool ok in new[]{true,false})
                using(var form=(Form)type.GetMethod("Completion",flags).Invoke(null,new object[]{icon})){
                    form.Opacity=0;
                    form.Shown+=(s,e)=>(ok?form.AcceptButton:form.CancelButton).PerformClick();
                    if((form.ShowDialog()==DialogResult.OK)!=ok)throw new Exception("Completion button");
                }
            Console.WriteLine("PASS completion page open and finish buttons");
        }
    }
}