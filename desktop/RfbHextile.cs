using System;
using System.IO;

// RFB Hextile uses a fresh set of colors per rectangle and at most 16x16 pixels per tile.
sealed class RfbHextile {
    const int Raw=1, Background=2, Foreground=4, Subrects=8, Colored=16;
    readonly byte[] background=new byte[4],foreground=new byte[4],color=new byte[4];
    readonly byte[] row=new byte[64];

    internal int Read(Stream input,byte[] pixels,int offset,int width,int height,int bpp){
        int stride=width*bpp,wire=0;
        bool haveBackground=false,haveForeground=false;
        for(int y=0;y<height;y+=16){
            int h=Math.Min(16,height-y);
            for(int x=0;x<width;x+=16){
                int w=Math.Min(16,width-x),start=offset+y*stride+x*bpp;
                int flags=Byte(input);wire++;
                if((flags&Raw)!=0){
                    // The other flags have no meaning for a raw tile.
                    for(int r=0;r<h;r++)Bytes(input,pixels,start+r*stride,w*bpp);
                    wire+=w*h*bpp;
                    haveBackground=haveForeground=false;
                    continue;
                }
                if((flags&~31)!=0||((flags&Colored)!=0&&((flags&Subrects)==0||(flags&Foreground)!=0)))
                    throw new InvalidDataException("Invalid Hextile flags");
                if((flags&Background)!=0){
                    Bytes(input,background,0,bpp);wire+=bpp;haveBackground=true;
                }
                if(!haveBackground)throw new InvalidDataException("Missing Hextile background");
                Fill(pixels,start,stride,w,h,background,bpp);
                if((flags&Foreground)!=0){
                    Bytes(input,foreground,0,bpp);wire+=bpp;haveForeground=true;
                }
                if((flags&Subrects)==0)continue;
                bool colored=(flags&Colored)!=0;
                int count=Byte(input);wire++;
                if(colored)haveForeground=false;
                else if(count>0&&!haveForeground)throw new InvalidDataException("Missing Hextile foreground");
                for(int i=0;i<count;i++){
                    if(colored){Bytes(input,color,0,bpp);wire+=bpp;}
                    int xy=Byte(input),shape=Byte(input);wire+=2;
                    int sx=xy>>4,sy=xy&15,sw=(shape>>4)+1,sh=(shape&15)+1;
                    if(sx+sw>w||sy+sh>h)throw new InvalidDataException("Invalid Hextile subrectangle");
                    Fill(pixels,start+sy*stride+sx*bpp,stride,sw,sh,colored?color:foreground,bpp);
                }
            }
        }
        return wire;
    }
    void Fill(byte[] pixels,int at,int stride,int w,int h,byte[] pixel,int bpp){
        int bytes=w*bpp;
        Buffer.BlockCopy(pixel,0,row,0,bpp);
        for(int i=bpp;i<bytes;i*=2)Buffer.BlockCopy(row,0,row,i,Math.Min(i,bytes-i));
        for(int r=0;r<h;r++)Buffer.BlockCopy(row,0,pixels,at+r*stride,bytes);
    }
    static int Byte(Stream input){
        int value=input.ReadByte();
        if(value<0)throw new EndOfStreamException("Incomplete Hextile payload");
        return value;
    }
    static void Bytes(Stream input,byte[] pixels,int offset,int length){
        while(length>0){
            int n=input.Read(pixels,offset,length);
            if(n==0)throw new EndOfStreamException("Incomplete Hextile payload");
            offset+=n;length-=n;
        }
    }
}
