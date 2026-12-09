using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

sealed partial class Viewer {
    [DllImport("user32.dll")]
    static extern uint GetClipboardSequenceNumber();
    readonly Func<string,string> exchangeClipboard;
    readonly bool androidClipboard;
    readonly Action<string> clipboardStatus;
    readonly HashSet<Key> clipboardKeys=new HashSet<Key>();
    readonly HashSet<byte> capturedClipboardKeys=new HashSet<byte>();
    volatile int clipboardEpoch;
    bool clipboardBusy;
    uint? guestHasSequence;
    Action pendingClipboard;

    bool ClipboardKey(Key key,bool down,bool repeat){
        if(exchangeClipboard==null||!ready)return false;
        if(!down)return clipboardKeys.Remove(key);
        if(clipboardKeys.Contains(key))return true;
        var modifiers=Keyboard.Modifiers;
        bool shift=modifiers==(ModifierKeys.Control|ModifierKeys.Shift);
        if(repeat||(key!=Key.C&&key!=Key.X&&key!=Key.V))return false;
        if(modifiers!=ModifierKeys.Control&&(!shift||androidClipboard||key==Key.X))return false;
        clipboardKeys.Add(key);
        QueueClipboard(key,shift,false,clipboardEpoch);
        return true;
    }

    // Runs on the foreground keyboard hook thread under pointerLock.
    bool CapturedClipboardKey(byte scan,bool down){
        if(exchangeClipboard==null)return false;
        if(!down)return capturedClipboardKeys.Remove(scan);
        if(capturedClipboardKeys.Contains(scan))return true;
        Key key=scan==46?Key.C:scan==45?Key.X:scan==47?Key.V:Key.None;
        if(key==Key.None||!CapturedControl()||CapturedOtherModifiers())return false;
        bool shift=CapturedShift();
        if(shift&&(androidClipboard||key==Key.X))return false;
        capturedClipboardKeys.Add(scan);
        int epoch=clipboardEpoch;
        surface.Dispatcher.BeginInvoke(new Action(()=>QueueClipboard(key,shift,true,epoch)));
        return true;
    }
    bool CapturedControl(){return capturedKeys.Has(29)||capturedKeys.Has(157);}
    bool CapturedShift(){return capturedKeys.Has(42)||capturedKeys.Has(54);}
    bool CapturedOtherModifiers(){
        return capturedKeys.Has(56)||capturedKeys.Has(184)||capturedKeys.Has(219)||capturedKeys.Has(220);
    }
    bool ClipboardFocused(int epoch){
        var window=Window.GetWindow(surface);
        return !disposed&&ready&&clipboardEpoch==epoch&&surface.IsKeyboardFocused&&window!=null&&window.IsActive;
    }

    bool SendClipboardChord(Key key,bool shift,bool captured,int epoch){
        if(!ClipboardFocused(epoch))return false;
        if(captured){
            lock(pointerLock){
                if(closing||CapturedOtherModifiers()||(CapturedShift()&&!shift))return false;
                bool addCtrl=!CapturedControl(),addShift=shift&&!CapturedShift();
                if(addCtrl)QueueClipboardScan(29,true);
                if(addShift)QueueClipboardScan(42,true);
                byte scan=(byte)Scan(key);
                QueueClipboardScan(scan,true);QueueClipboardScan(scan,false);
                if(addShift)QueueClipboardScan(42,false);
                if(addCtrl)QueueClipboardScan(29,false);
                Monitor.Pulse(pointerLock);
            }
        }else{
            if((Keyboard.Modifiers&(ModifierKeys.Alt|ModifierKeys.Windows))!=0)return false;
            uint ctrl=gpu?29u:Symbol(Key.LeftCtrl),shiftKey=gpu?42u:Symbol(Key.LeftShift);
            bool hasShift=keys.Contains(shiftKey)||(gpu&&keys.Contains(54));
            if(hasShift&&!shift)return false;
            bool addCtrl=!keys.Contains(ctrl)&&(!gpu||!keys.Contains(157));
            bool addShift=shift&&!hasShift;
            if(addCtrl)SendKey(ctrl,true);
            if(addShift)SendKey(shiftKey,true);
            uint k=gpu?Scan(key):Symbol(key);
            SendKey(k,true);SendKey(k,false);
            if(addShift)SendKey(shiftKey,false);
            if(addCtrl)SendKey(ctrl,false);
        }
        return true;
    }
    void QueueClipboardScan(byte scan,bool down){
        moves.AddLast(new byte[]{(byte)(down?129:128),scan,0,0,0});
    }
    void QueueClipboard(Key key,bool shift,bool captured,int epoch){
        if(!ClipboardFocused(epoch))return;
        if(clipboardBusy)pendingClipboard=()=>RunClipboard(key,shift,captured,epoch);
        else RunClipboard(key,shift,captured,epoch);
    }

    async Task<string> ReadGuestClipboard(){
        try{return await Task.Run(()=>exchangeClipboard(null));}
        catch(InvalidOperationException){return null;}
        catch(System.ComponentModel.Win32Exception){return null;}
        catch(System.IO.IOException){return null;}
    }
    async void RunClipboard(Key key,bool shift,bool captured,int epoch){
        if(!ClipboardFocused(epoch))return;
        clipboardBusy=true;
        try{
            if(key==Key.V){
                uint pasteSequence=GetClipboardSequenceNumber();
                string text=pasteSequence==guestHasSequence?"":Clipboard.GetText(TextDataFormat.UnicodeText);
                if(text.Length!=0){
                    int limit=androidClipboard?3072:65536;
                    if(text.IndexOf('\0')>=0||Encoding.UTF8.GetByteCount(text)>limit){
                        clipboardStatus(androidClipboard?"共享剪贴板单次最多支持 3 KiB 纯文本。":"共享剪贴板单次最多支持 64 KiB 纯文本。");
                        return;
                    }
                    await Task.Run(()=>exchangeClipboard(text));
                    guestHasSequence=pasteSequence;
                }
                SendClipboardChord(key,shift,captured,epoch);
                return;
            }

            uint sequence=GetClipboardSequenceNumber();
            var previous=ReadGuestClipboard();
            // A guest without a clipboard agent must still get local copy and interrupt shortcuts.
            bool available=await Task.WhenAny(previous,Task.Delay(450))==previous;
            if(!SendClipboardChord(key,shift,captured,epoch)||!available)return;
            string before=await previous;
            if(before==null)return;
            foreach(int delay in new[]{80,180,350}){
                await Task.Delay(delay);
                if(!ClipboardFocused(epoch)||GetClipboardSequenceNumber()!=sequence)return;
                string after=await ReadGuestClipboard();
                if(after==null)return;
                if(after.Length==0||after==before)continue;
                if(ClipboardFocused(epoch)&&GetClipboardSequenceNumber()==sequence){
                    Clipboard.SetText(after,TextDataFormat.UnicodeText);
                    guestHasSequence=GetClipboardSequenceNumber();
                }
                return;
            }
        }catch(Exception){
            if(ClipboardFocused(epoch))
                clipboardStatus(androidClipboard?"共享剪贴板暂时不可用。可用 Ctrl+Shift+V 直接输入文本。":
                    "共享剪贴板暂不可用。请确认 Linux 桌面已登录且 Violet Clipboard 正在运行。");
        }finally{
            clipboardBusy=false;
            var next=pendingClipboard;
            pendingClipboard=null;
            if(next!=null)next();
        }
    }
}
