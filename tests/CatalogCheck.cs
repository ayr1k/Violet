using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Shell {
    async Task ExerciseCatalog(string dir){
        while(busy||state==null)await Task.Delay(30);
        timer.Stop();
        if(!String.Equals(Path.GetFullPath(RootPath),Path.Combine(dir,"home"),StringComparison.OrdinalIgnoreCase)||Vms.Count!=0)
            throw new Exception("Test needs an empty disposable home");
        await CoverGallery(dir);
        await CheckJobs(dir);
        CheckRanges();
        var catalog=Media.Catalog;
        Pass(catalog.Length==14&&catalog.Select(m=>m.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count()==14,"unique catalog filenames");
        state.Obj("host")["qemu"]="detected";
        state.Obj("host")["whp"]=true;
        Height=790;Width=1060;
        state["images"]=new object[]{"custom.iso",catalog[2].FileName.ToUpperInvariant()};
        await CheckCatalogSearch(dir);
        var dummy=Path.Combine(dir,"dummy");
        File.WriteAllText(dummy,"abc");
        var images=Path.Combine(RootPath,"images");
        foreach(var item in catalog.Where(x=>!x.Engine)){
            Func<Map> collect;
            var form=GuidedForm(item,out collect);
            var a=collect();form.Close();
            var disk=item.Linux?"installed_gib":"data_gib";
            Pass(a.S("iso")==item.FileName&&a.S("kind")==item.Family.ToLowerInvariant()&&
                a.S("cpu")==item.Cpu.ToString()&&a.S("memory_mib")==item.MemoryMiB.ToString()&&
                a.S(disk)==item.DiskGiB.ToString()&&a.ContainsKey("graphics")==(item.Id=="Android13")&&
                a.S("profile")==(item.Id=="Alpine"?"alpine":""),"guided defaults "+item.Id);
            bool rejected=false;
            try{item.Prepare(RootPath,dummy,null,CancellationToken.None,m=>{});}
            catch(InvalidDataException){rejected=true;}
            Pass(rejected&&!Directory.EnumerateFiles(images).Any(),"reject corrupt ISO and clean staging "+item.Id);
            if(item.Id=="Alpine"||item.Id=="Android13"||item.Id=="Android9")continue;
            // Exercise the CLI with small empty disks, without booting or fetching an ISO.
            a["name"]="qa-"+item.Id.ToLowerInvariant();a[disk]=2;
            Bridge.Call("instance_create",a);
            var plan=Bridge.Call("instance_plan",new{name=a.S("name")});
            var args=plan.Items("args").Cast<string>().ToArray();
            Pass(args.Any(x=>x.Contains(item.FileName)&&x.Contains("media=cdrom"))&&args.Contains(item.Mode=="live"?"order=dc":"order=c,once=d")&&
                (item.Linux?args.Any(x=>x.StartsWith("virtio-blk-pci"))&&args.Any(x=>x.StartsWith("user,model=virtio-net-pci")):
                args.Contains("virtio")&&args.Any(x=>x.Contains("if=ide,index=0"))&&args.Any(x=>x.Contains("HWACCEL=0"))),
                "offline boot plan "+item.Id);
        }
        await BootScreens(dir);
        var probe=new Media{Id="Test",FileName="probe.iso",MaxBytes=4,Hash="ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"};
        File.WriteAllText(dummy,"abcde");
        bool limited=false;
        try{probe.Prepare(RootPath,dummy,null,CancellationToken.None,m=>{});}
        catch(InvalidDataException){limited=true;}
        Pass(limited&&!Directory.EnumerateFiles(images).Any(),"hard transfer ceiling");
        File.WriteAllText(dummy,"abc");
        probe.Prepare(RootPath,dummy,null,CancellationToken.None,m=>{});
        Pass(File.ReadAllText(Path.Combine(images,probe.FileName))=="abc","bounded import with correct SHA-256");
    }
    async Task CheckCatalogSearch(string dir){
        Func<string[]> visible=()=>Parts<Border>(pane).Select(b=>b.Tag as string)
            .Where(id=>Media.Discoveries.Any(m=>m.Id==id)).ToArray();
        Func<TextBox> search=()=>Parts<TextBox>(pane).Single(t=>AutomationProperties.GetName(t)=="搜索发行版");
        Action<string> card=title=>{
            var button=Parts<Button>(pane).SingleOrDefault(b=>AutomationProperties.GetName(b)==title);
            if(button==null)throw new Exception("Missing discovery card "+title);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));root.UpdateLayout();
        };
        BrowseMedia();await Task.Delay(100);root.UpdateLayout();
        Pass(DiscoveryCategories.All(c=>Parts<Button>(pane).Any(b=>AutomationProperties.GetName(b)==c))&&visible().Length==0,
            "five discovery categories on home");
        Shot(root,Path.Combine(dir,"discovery-home"));
        card("Linux");card("Arch 系");card("Manjaro");
        Pass(visible().SequenceEqual(new[]{"ManjaroKDE","ManjaroXfce","ManjaroGNOME"})&&
            Parts<TextBlock>(pane).Count(t=>t.Text.Trim()=="打开官网")==3,"Linux > Arch > Manjaro editions with official links");
        Shot(root,Path.Combine(dir,"discovery-manjaro"));
        var find=search();
        find.Text="MINT 22.3";root.UpdateLayout();
        Pass(visible().SequenceEqual(new[]{"MintCinnamon","MintXfce"})&&find==search(),"global query from the Manjaro route keeps search focus");
        Shot(root,Path.Combine(dir,"discovery-search"));
        find.Text="Arch系 Plasma";root.UpdateLayout();
        Pass(visible().SequenceEqual(new[]{"ManjaroKDE"}),"global query combines lineage and edition");
        find.Text="ubuntu-24.04.5.1-desktop-amd64.iso";root.UpdateLayout();
        Pass(visible().SequenceEqual(new[]{"UbuntuDesktop"}),"search by filename");
        find.Text="Android兼容 8.1";root.UpdateLayout();
        Pass(visible().SequenceEqual(new[]{"Android81"}),"search category and old Android version");
        find.Clear();root.UpdateLayout();
        Pass(visible().Length==3,"clearing search restores the current distribution");
        BrowseMedia("Android","Bliss OS 系","Bliss OS");
        root.UpdateLayout();
        Parts<ComboBox>(pane).Single(c=>AutomationProperties.GetName(c)=="来源和状态筛选").SelectedIndex=1;
        root.UpdateLayout();
        Pass(visible().SequenceEqual(new[]{"Android12L"}),"ready filter recognizes imported filenames");
        Parts<ComboBox>(pane).Single(c=>AutomationProperties.GetName(c)=="来源和状态筛选").SelectedIndex=0;
        Parts<ComboBox>(pane).Single(c=>AutomationProperties.GetName(c)=="发行版排序").SelectedIndex=2;
        root.UpdateLayout();
        Pass(visible().SequenceEqual(new[]{"Android13","Android12L"}),"version sorting");
        var all=Parts<Button>(pane).Single(b=>Parts<TextBlock>(b).Any(t=>t.Text.Trim()=="全部发行版"));
        all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));root.UpdateLayout();
        Pass(Parts<Button>(pane).Any(b=>AutomationProperties.GetName(b)=="Arch Linux")&&
            Parts<Button>(pane).Any(b=>AutomationProperties.GetName(b)=="Fedora")&&
            !Parts<Button>(pane).Any(b=>AutomationProperties.GetName(b)=="QEMU"),"all distributions span families");
        search().Text="环境依赖 QEMU";root.UpdateLayout();
        Pass(visible().SequenceEqual(new[]{"QEMU","SevenZip"}),"global search finds QEMU and its related tool");
        mediaSort=0;
        ComboBox select;Media[] choices;
        var form=ChooseInstanceForm(out select,out choices);
        Pass(choices.Length==1&&choices[0].Id=="Android12L"&&select.Items.Count==2&&
            (string)select.Items[1]=="高级创建","wizard shows downloaded catalog files and advanced only");
        await FormShot(form,dir,"downloaded-only-wizard");
        state["images"]=new object[]{"custom.iso"};
        form=ChooseInstanceForm(out select,out choices);
        Pass(choices.Length==0&&select.Items.Count==1&&(string)select.SelectedItem=="高级创建","empty catalog leaves advanced available");
        form.Close();
    }
    async Task FormShot(Form form,string dir,string name){
        form.Opacity=0;form.ShowActivated=false;form.WindowStartupLocation=WindowStartupLocation.CenterScreen;
        form.Show();await Task.Delay(120);
        Shot((FrameworkElement)form.Content,Path.Combine(dir,name));form.Close();
    }
    async Task BootScreens(string dir){
        state=Bridge.Call("inventory");string n="qa-xubuntu";
        var vm=Vms.Obj(n);var boot=vm.Obj("boot");string file=vm.S("iso");
        Pass(boot.S("stage")=="waiting"&&BootStage("qa-systemrescue")=="live","guided installation vs Live");
        Pass(!GenericLinux("qa-android81")&&GenericLinux(n),"generic Linux optical eligibility");
        Func<Map> args;
        var f=MachineForm(n,out args);var values=args();
        Pass(values.S("next_boot")=="auto"&&values.S("after_install")=="ask"&&values.S("media_mode")=="install"&&values.S("boot_order")=="auto","boot settings defaults");
        Bridge.Call("instance_settings",values);
        await FormShot(f,dir,"boot-settings");
        boot["stage"]="pending";
        Func<string> choose;f=ReviewForm(n,out choose);
        Pass(!Parts<Button>((FrameworkElement)f.Content).Any(b=>b.IsDefault),"confirmation cannot consume guest Enter");
        await FormShot(f,dir,"review");
        f=DriveForm(n,file,out args);
        Pass(args().S("operation")=="finish"&&args().S("if_disk_id")==DiskId(n)&&args().S("expected_iso")==file,"optical dialog binds disk and media");
        await FormShot(f,dir,"optical");
        Bridge.Call("instance_optical",args());
        state=Bridge.Call("inventory");
        Pass(BootStage(n)=="installed"&&Vms.Obj(n).S("iso")==""&&Vms.Obj(n).S("previous_iso")==file,"confirmed ejection retains artwork source");
        state["images"]=new object[]{"other.iso",file};
        f=DriveForm(n,"",out args);
        Pass(args().S("iso")==file&&args().S("next_boot")=="cdrom","recovery preselects original installer");
        await FormShot(f,dir,"recovery-drive");
        state["images"]=new object[]{"other.iso"};
        f=DriveForm(n,"",out args);
        bool refused=false;
        try{args();}catch(InvalidOperationException){refused=true;}
        Pass(refused,"missing original ISO never defaults to an unrelated image");
        f.Close();
        Pass(ConsoleActions(n).Any(t=>t.Id=="optical"&&t.Group=="设备")&&!ConsoleActions("qa-android81").Any(t=>t.Id=="optical"),"optical tool limited to Linux");
    }
    async Task CoverGallery(string dir){
        string[] names={"Android 12L","Alpine","Debian","Ubuntu Server","Arch Linux","Linux","Linux Mint","Fedora","Xubuntu","SystemRescue","openSUSE","Kali"};
        string[] files={Media.Catalog.Single(m=>m.Id=="Android12L").FileName,"alpine-virt.iso","debian-13.iso","ubuntu-24.04.5-live-server-amd64.iso",
            "archlinux-2026.12.iso","custom-aarch64.iso","LinuxMint-22.iso","Fedora-Workstation-Live-44-1.7.x86_64.iso",
            "xubuntu-24.04.5-desktop-amd64.iso","systemrescue-13.03-amd64.iso","openSUSE-Tumbleweed.iso","kali-linux-2026.iso"};
        for(int k=0;k<files.Length;k++){
            var iso=files[k];string n=names[k];
            int index=CoverIndex(iso,false,false);
            Pass(index==(k<3?k:k+1)&&CoverSource(index).IsFrozen&&CoverSource(index)==CoverSource(index),"cover "+n);
            Vms.Add(n,new Map{{"kind",k==0?"android":"linux"},{"cpu",4},{"memory_mib",4096},{"iso",k==3?null:iso},
                {"previous_iso",k==3?iso:null},{"avd",null},{"nat",true},{"alpine",k==1},{"disks",new Map{{n+"-os","rw"}}},{"run",null}});
            Vols.Add(n+"-os",new Map{{"id","disk-"+k}});
        }
        Pass(CoverIndex("notarch.iso",false,false)==6&&CoverIndex("unknown.iso",true,false)==0&&
            CoverIndex("mint-ubuntu.iso",false,false)==7&&CoverIndex("android-x86_64.iso",false,false)==0,"cover priority and fallback");
        prefs.ListView=false;Width=1200;Height=1450;Go(0);await Task.Delay(180);
        Shot(root,Path.Combine(dir,"covers"),null,1600);
        await CheckInstanceLayout(dir);
        Vms.Clear();Vols.Clear();
    }
    async Task CheckInstanceLayout(string dir){
        var keep=new[]{"Android 12L","Xubuntu","Arch Linux"};
        foreach(var name in Vms.Keys.ToArray())if(!keep.Contains(name))Vms.Remove(name);
        Func<Border[]> cards=()=>Parts<Border>(pane).Where(b=>b.Tag is InstanceCard).ToArray();
        Func<string[]> names=()=>cards().Select(b=>((InstanceCard)b.Tag).Name).ToArray();
        Width=1920;Height=790;Go(0);await Task.Delay(120);
        var wide=cards();
        Shot(root,Path.Combine(dir,"instances-wide"));
        Pass(wide.Length==3&&wide.All(c=>Math.Abs(c.ActualWidth-InstanceCard.MaxWidth)<1)&&
            wide[2].TranslatePoint(new Point(),pane).X<1000,
            "three instance cards capped and left-aligned on wide windows");
        Width=790;await Task.Delay(120);
        var narrow=cards();
        Pass(narrow.All(c=>c.ActualWidth<InstanceCard.MaxWidth)&&
            narrow[2].TranslatePoint(new Point(),pane).Y>narrow[0].TranslatePoint(new Point(),pane).Y,
            "small window shrinks and wraps cards");
        var heading=Parts<TextBlock>(pane).Single(t=>t.Text=="我的实例");
        var toolbar=Parts<Button>(pane).Single(b=>Parts<TextBlock>(b).Any(t=>t.Text=="编辑顺序"));
        Pass(heading.ActualWidth>=120&&toolbar.TranslatePoint(new Point(),pane).Y>=heading.TranslatePoint(new Point(),pane).Y+heading.ActualHeight,
            "small window keeps the heading legible above the toolbar");
        Shot(root,Path.Combine(dir,"instances-narrow"));
        prefs.InstanceOrder=new List<string>{null,"missing",keep[1],keep[1]};
        Go(0);await Task.Delay(80);
        Pass(names().SequenceEqual(new[]{keep[1],keep[0],keep[2]}),"old, duplicate and missing order entries merge with current instances");
        var find=Parts<TextBox>(pane).Single(t=>AutomationProperties.GetName(t)=="搜索实例");
        find.Text="Xubuntu";
        Pass(cards().Count(b=>b.Visibility==Visibility.Visible)==1,"normal instance search");
        var edit=Parts<Button>(pane).Single(b=>Parts<TextBlock>(b).Any(t=>t.Text=="编辑顺序"));
        edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(100);
        Pass(editingInstanceOrder&&cards().All(b=>b.AllowDrop&&b.IsVisible&&b.Cursor==System.Windows.Input.Cursors.SizeAll),"card edit mode enables reordering and shows all instances");
        Pass(MoveInstance(keep[0],keep[2])&&!MoveInstance(keep[0],"missing"),"reorder cards and reject stale target");
        prefs.ListView=true;Go(0);await Task.Delay(80);
        Pass(cards().All(b=>b.AllowDrop)&&names().SequenceEqual(new[]{keep[1],keep[2],keep[0]}),"list shares card order and supports dragging");
        Pass(MoveInstance(keep[0],keep[1]),"move list row to earlier position");
        preferencesPath=null;prefs=new Preferences();LoadPreferences();
        editingInstanceOrder=false;instanceFilter="";Go(0);await Task.Delay(80);
        Pass(names().SequenceEqual(keep),"reordered instances persist in workspace preferences");
        prefs.InstanceOrder=null;prefs.ListView=false;
    }
    async Task CheckJobs(string dir){
        string source=Path.Combine(dir,"local-source");
        File.WriteAllText(source,"abc");
        var item=new Media{Id="TestJob",FileName="custom.iso",MaxBytes=4,Hash="ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"};
        var testHome=Path.Combine(dir,"transfer-test");
        await downloadSlots.WaitAsync();await downloadSlots.WaitAsync();
        ShowMediaJobs();
        QueueMedia(item,source,null,testHome);
        var job=mediaJobs[item.Id];
        QueueMedia(item,source,null,testHome);
        Pass(ActiveDownloads==1&&mediaJobs[item.Id]==job&&!busy,"queued duplicate suppressed without blocking manager");
        var other=Media.Catalog.First(m=>m.Id=="Xubuntu");
        QueueMedia(other,source,null,testHome);
        var duplicate=mediaJobs[other.Id];
        Pass(duplicate.Caption!=null&&duplicate.Caption.Text=="等待下载","queue shown in task view");
        Go(0);ShowMediaJobs();
        Pass(duplicate.Caption!=null&&duplicate.Caption.Text=="等待下载"&&ActiveDownloads==2,"progress rebinds after switching pages");
        CancelMedia(duplicate);await duplicate.Work;
        Pass(!mediaJobs.ContainsKey(other.Id)&&ActiveDownloads==1,"cancel queued job without disturbing neighbor");
        Go(0);inTray=true;Hide();
        downloadSlots.Release(2);await job.Work;
        Pass(inTray&&!IsVisible&&page==0&&ActiveDownloads==0&&File.Exists(Path.Combine(testHome,"images",item.FileName)),
            "hidden manager completes import without stealing focus or navigation");
        inTray=false;Show();ShowMediaJobs();
        QueueMedia(other,source,null,testHome);var failed=mediaJobs[other.Id];await failed.Work;
        Pass(!failed.Active&&failed.Status.Contains("失败")&&failed.Caption!=null&&ActiveDownloads==0,"non-modal hash error in tasks");
        QueueMedia(other,source,null,testHome);
        var retried=mediaJobs[other.Id];await retried.Work;
        Pass(retried!=failed&&!retried.Active&&mediaJobs.Count==1,"failed task retry replaces prior entry");
        mediaJobs.Clear();Go(0);
    }
    static void CheckRanges(){
        long total=Media.RangeSize("bytes 4294967296-4294967299/5000000000",4294967296L,4,6000000000L,0);
        Pass(total==5000000000L,"64-bit ranges above 4 GiB");
        foreach(var bad in new[]{"bytes 1-3/12","bytes 0-4/12","bytes 0-3/13","bytes 0-3/*","bytes 0-3/3",null}){
            try{Media.RangeSize(bad,0,4,12,12);throw new Exception("accepted invalid Content-Range");}
            catch(InvalidDataException){}
        }
        Pass(true,"invalid range boundaries, totals and missing header rejected");
        var block=new byte[4];int progress=0;
        using(var src=new MemoryStream(new byte[]{10,20,30,40}))
            Media.ReadPiece(src,4,block,CancellationToken.None,n=>progress=n);
        Pass(progress==4&&block[3]==40,"complete range payload and progress");
        bool shortRead=false,tooLong=false;
        try{using(var src=new MemoryStream(new byte[3]))Media.ReadPiece(src,4,block,CancellationToken.None,null);}
        catch(EndOfStreamException){shortRead=true;}
        try{using(var src=new MemoryStream(new byte[5]))Media.ReadPiece(src,4,block,CancellationToken.None,null);}
        catch(InvalidDataException){tooLong=true;}
        Pass(shortRead&&tooLong,"short and oversized range payloads refused");
        byte[] data=new byte[1024*1024+391];new Random(42).NextBytes(data);
        var watch=System.Diagnostics.Stopwatch.StartNew();long baseline=0;
        foreach(int lanes in new[]{1,4}){
            using(var output=new MemoryStream()){
                long last=0;watch.Restart();
                Media.CopySegments(output,data.Length,65536,lanes,(offset,count,buffer,token)=>{
                    Thread.Sleep(offset==0?35:12);Buffer.BlockCopy(data,(int)offset,buffer,0,count);
                },CancellationToken.None,n=>{if(n<=last)throw new Exception("regressive progress");last=n;});
                watch.Stop();
                Pass(last==data.Length&&output.ToArray().SequenceEqual(data),"exact out-of-order segment assembly, lanes="+lanes);
                if(lanes==1)baseline=watch.ElapsedMilliseconds;
                else Console.WriteLine("Synthetic transport with per-piece delay, 1 vs 4 connections: {0} ms / {1} ms",baseline,watch.ElapsedMilliseconds);
            }
        }
        int attempts=0;
        using(var output=new MemoryStream()){
            Media.CopySegments(output,9,4,4,(offset,count,buffer,token)=>{
                if(offset==4&&Interlocked.Increment(ref attempts)==1)throw new EndOfStreamException();
                Buffer.BlockCopy(data,(int)offset,buffer,0,count);
            },CancellationToken.None,n=>{});
            Pass(attempts==2&&output.ToArray().SequenceEqual(data.Take(9)),"retry interrupted piece and odd tail");
        }
        using(var cancel=new CancellationTokenSource()){
            bool stopped=false;
            try{Media.CopySegments(Stream.Null,100,4,4,(offset,count,buffer,ct)=>cancel.Cancel(),cancel.Token,n=>{});}
            catch(OperationCanceledException){stopped=true;}
            Pass(stopped,"cancel active transfer and join all workers");
        }
    }
    [STAThread]public static int CatalogMain(string[] args){
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        using(var stream=System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Styles"))
            app.Resources=(ResourceDictionary)System.Windows.Markup.XamlReader.Load(stream);
        var win=new Shell{Opacity=0,ShowInTaskbar=false,ShowActivated=false,check=true};
        win.Loaded+=async (s,e)=>{
            try{await win.ExerciseCatalog(args[0]);app.Shutdown(0);}
            catch(Exception ex){Console.WriteLine(ex);app.Shutdown(1);}
        };
        return app.Run(win);
    }
}
static class CatalogCheck {
    [STAThread]static int Main(string[] args){return Shell.CatalogMain(args);}
}
