using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

// One short-lived hook per explicitly captured, foreground embedded display.
// The callback only queues scan codes. Never translate text or retain a history.
sealed class KeyboardCapture : IDisposable {
    delegate IntPtr Hook(int code,IntPtr message,IntPtr data);
    [DllImport("user32.dll",SetLastError=true,EntryPoint="SetWindowsHookExW")]
    static extern IntPtr Install(int type,Hook callback,IntPtr module,uint thread);
    [DllImport("user32.dll")]static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr message,IntPtr data);
    [DllImport("user32.dll")]internal static extern IntPtr GetForegroundWindow();
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll",EntryPoint="MapVirtualKeyW")]static extern uint MapVirtualKey(uint key,uint kind);
    readonly IntPtr target;
    readonly Hook callback;
    readonly Action<byte,bool> send;
    readonly Action release;
    readonly object gate=new object();
    Dispatcher pump;
    IntPtr hook;
    bool ended;
    internal KeyboardCapture(IntPtr window,Action<byte,bool> input,Action escape){
        target=window;send=input;release=escape;callback=OnKey;
    }
    internal bool Start(){
        using(var ready=new ManualResetEventSlim()){
            var worker=new Thread(()=>{
                try{
                    try{
                        pump=Dispatcher.CurrentDispatcher;
                        hook=Install(13,callback,GetModuleHandle(null),0);
                    }catch(Exception){hook=IntPtr.Zero;}
                    finally{ready.Set();}
                    if(hook!=IntPtr.Zero)Dispatcher.Run();
                }finally{
                    if(hook!=IntPtr.Zero)UnhookWindowsHookEx(hook);
                    GC.KeepAlive(callback);
                }
            }){Name="Violet foreground keyboard",IsBackground=true};
            worker.Start();ready.Wait();
        }
        return hook!=IntPtr.Zero;
    }
    internal static byte Scan(uint vk,uint scan,uint flags){
        if(vk==0x13)return 0xc5; // Pause
        if(vk==0x2c)return 0xb7; // Print Screen
        if(scan==0)scan=MapVirtualKey(vk,4);
        if((scan&0x7f)==0)return 0;
        return (byte)((scan&0x7f)|(((flags&1)!=0||(scan&0xff00)==0xe000)?128u:0u));
    }
    internal bool Route(IntPtr foreground,uint vk,uint scan,uint flags){
        lock(gate){
            if(ended)return false;
            bool ours=foreground==target&&target!=IntPtr.Zero;
            if(!ours||vk==0x1b){
                if(ours&&(flags&128)!=0)return true;
                ended=true;release();return ours;
            }
            byte code=Scan(vk,scan,flags);
            if(code!=0)send(code,(flags&128)==0);
            return true;
        }
    }
    IntPtr OnKey(int code,IntPtr message,IntPtr data){
        if(code==0){
            try{
                var foreground=GetForegroundWindow();
                if(foreground!=target)Route(foreground,0,0,0);
                else if(Route(foreground,(uint)Marshal.ReadInt32(data),(uint)Marshal.ReadInt32(data,4),(uint)Marshal.ReadInt32(data,8)))
                    return new IntPtr(1);
            }catch{Dispose();release();}
        }
        return CallNextHookEx(IntPtr.Zero,code,message,data);
    }
    public void Dispose(){
        lock(gate)ended=true;
        if(pump!=null&&!pump.HasShutdownStarted)pump.BeginInvokeShutdown(DispatcherPriority.Send);
    }
}
// Called under the viewer input lock. Release in reverse press order so
// a shortcut's ordinary keys are up before its modifiers.
sealed class CapturedKeys {
    readonly List<byte> pressed=new List<byte>();
    internal bool Has(byte scan){return pressed.Contains(scan);}
    internal bool Queue(LinkedList<byte[]> moves,byte scan,bool down){
        if(down){if(!pressed.Contains(scan))pressed.Add(scan);}
        else if(!pressed.Remove(scan))return false;
        moves.AddLast(new byte[]{(byte)(down?129:128),scan,0,0,0});
        return true;
    }
    internal bool Release(LinkedList<byte[]> moves){
        if(pressed.Count==0)return false;
        for(int i=pressed.Count-1;i>=0;i--)moves.AddLast(new byte[]{128,pressed[i],0,0,0});
        pressed.Clear();return true;
    }
}
