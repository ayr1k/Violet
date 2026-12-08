using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Text.RegularExpressions;

partial class Shell {
    // 0..2 use the original atlas. The disk artwork at 3 is reserved for storage.
    static readonly string[] coverNames={"Android","Alpine","Debian","","Ubuntu","Arch Linux","Linux",
        "Linux Mint","Fedora","Xubuntu","SystemRescue","openSUSE","Kali Linux"};
    static readonly Dictionary<int,BitmapSource> coverSources=new Dictionary<int,BitmapSource>();
    static readonly Lazy<BitmapSource> systemArt=new Lazy<BitmapSource>(()=>Resource("Systems"));
    static string CoverName(int index){return coverNames[index];}
    static int CoverIndex(string name,bool android,bool managed){
        if(android)return 0;
        if(managed)return 1;
        // Only match distribution tokens. In particular, "aarch64" is not Arch.
        string key=(name??"").ToLowerInvariant();
        Func<string,bool> has=pattern=>Regex.IsMatch(key,"(?:^|[^a-z0-9])(?:"+pattern+")(?=$|[^a-z])");
        if(has("android|bliss(?:os)?|primeos|remixos|lineageos|phoenixos"))return 0;
        if(has("systemrescue(?:cd)?"))return 10;
        if(has("xubuntu"))return 9;
        if(has("linux[-_ ]?mint|mint|lmde"))return 7;
        if(has("kali(?:linux)?"))return 12;
        if(has("opensuse|suse|tumbleweed"))return 11;
        if(has("arch(?:linux)?|endeavouros|manjaro"))return 5;
        if(has("fedora"))return 8;
        if(has("ubuntu(?:studio)?|kubuntu|lubuntu|ubuntukylin"))return 4;
        if(has("alpine"))return 1;
        if(has("debian"))return 2;
        return 6;
    }
    static BitmapSource CoverSource(int index){
        BitmapSource source;
        if(coverSources.TryGetValue(index,out source))return source;
        var sheet=index<4?art:systemArt.Value;
        int grid=index<4?2:3,cell=index<4?index:index-4;
        int q=sheet.PixelWidth/grid,pad=index<4?(int)(q*0.13):3;
        var crop=new CroppedBitmap(sheet,new Int32Rect(cell%grid*q+pad,cell/grid*q+pad,q-2*pad,q-2*pad));
        crop.Freeze();coverSources.Add(index,crop);return crop;
    }
}
