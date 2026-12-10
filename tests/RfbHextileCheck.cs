using System;
using System.IO;
using System.Diagnostics;

static class RfbHextileCheck {
    sealed class CountReads:MemoryStream {
        public int Reads;
        public CountReads(byte[] input):base(input){}
        public override int Read(byte[] buffer,int offset,int length){Reads++;return base.Read(buffer,offset,length);}
    }
    static void Check(bool ok){if(!ok)throw new Exception("Hextile check failed");}
    static void Pixel(byte[] frame,int n,byte first,byte second){
        Check(frame[n]==first&&frame[n+1]==second);
    }
    static void Reject(RfbHextile reader,byte[] wire,int width,int height){
        try{
            reader.Read(new MemoryStream(wire),new byte[width*height*2],0,width,height,2);
        }catch(InvalidDataException){return;}
        throw new Exception("Accepted invalid Hextile");
    }
    static void Main(){
        var reader=new RfbHextile();
        var wire=new MemoryStream();
        var a=new byte[]{14,10,11,20,21,1,0x12,0x11};
        wire.Write(a,0,a.Length);
        // Right-hand edge is raw with one pixel per row.
        wire.WriteByte(1);
        for(int y=0;y<16;y++){wire.WriteByte(30);wire.WriteByte(31);}
        var c=new byte[]{26,40,41,1,50,51,0xf0,0x00,0};
        wire.Write(c,0,c.Length);
        wire.WriteByte(42);wire.Position=0;
        var frame=new byte[17*17*2+4];
        Check(reader.Read(wire,frame,2,17,17,2)==wire.Length-1);
        Check(wire.ReadByte()==42);
        Pixel(frame,2,10,11);
        Pixel(frame,2+(2*17+1)*2,20,21);
        Pixel(frame,2+16*2,30,31);
        Pixel(frame,2+(16*17+15)*2,50,51);
        Pixel(frame,2+(16*17+16)*2,40,41);
        Check(frame[0]==0&&frame[frame.Length-1]==0);
        Reject(reader,new byte[]{0},1,1);
        Reject(reader,new byte[]{26,0,0,1,1,1,0x10,0},1,1);
        Reject(reader,new byte[]{14,0,0,1,1,1,0,0x10},1,1);
        try{
            reader.Read(new MemoryStream(new byte[]{1,7}),new byte[2],0,1,1,2);
            throw new Exception("Accepted truncated raw tile");
        }catch(EndOfStreamException){}

        var raw=new byte[2*(1+16*16*4)];
        raw[0]=raw[raw.Length/2]=1;
        for(int i=1;i<raw.Length/2;i++){raw[i]=47;raw[i+raw.Length/2]=109;}
        using(var input=new CountReads(raw)){
            var frame32=new byte[32*16*4];
            Check(reader.Read(input,frame32,0,32,16,4)==raw.Length);
            Check(input.Reads==2&&frame32[63]==47&&frame32[64]==109&&frame32[frame32.Length-1]==109);
        }

        const int width=1280,height=800;
        var solid=new byte[(width/16)*(height/16)+4];
        solid[0]=2;solid[1]=37;solid[2]=68;solid[3]=91;
        var surface=new byte[width*height*4];
        var flat=new MemoryStream(solid);
        var timer=Stopwatch.StartNew();
        for(int i=0;i<100;i++){
            flat.Position=0;
            Check(reader.Read(flat,surface,0,width,height,4)==solid.Length);
        }
        Check(surface[surface.Length-4]==37&&surface[surface.Length-3]==68&&surface[surface.Length-2]==91);
        Console.WriteLine("Hextile pixel and protocol checks passed. Flat 1280x800 frame: {0:N0} wire bytes versus {1:N0} raw. 100 decodes: {2:N1} ms.",solid.Length,surface.Length,timer.Elapsed.TotalMilliseconds);
    }
}
