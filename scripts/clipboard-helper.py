"""Rebuild the one-shot clipboard client for Android 9 and 13."""
from pathlib import Path
import base64
from assemble_dex import assemble

cls = 'Lorg/violet/Clipboard;'
string, seq = 'Ljava/lang/String;', 'Ljava/lang/CharSequence;'
api, binder = 'Landroid/content/IClipboard;', 'Landroid/os/IBinder;'
clip, item = 'Landroid/content/ClipData;', 'Landroid/content/ClipData$Item;'
b64, out = 'Landroid/util/Base64;', 'Ljava/io/PrintStream;'
stdout = ('Ljava/lang/System;', 'out', out)
sdk = ('Landroid/os/Build$VERSION;', 'SDK_INT', 'I')
main = (cls, 'main', 'V', ('[' + string,))
methods, literals, ops = {main}, set(), []

def call(kind, owner, name, result, types, *regs):
    method = (owner, name, result, types)
    methods.add(method)
    fifth = regs[4] if len(regs)==5 else 0
    ops.extend([kind | len(regs)<<12 | fifth<<8, method, sum(r << (4*j) for j,r in enumerate(regs[:4]))])

def literal(r, s):
    literals.add(s)
    ops.extend([0x1a | r << 8, s])

def branch(op):
    loc = len(ops)
    ops.extend([op, 0])
    return loc

def target(loc):
    ops[loc+1] = len(ops)-loc

# v0 service, v1 caller, v2 attribution (null), v3 user 0, v9 argv
literal(1, 'clipboard')
call(0x71, 'Landroid/os/ServiceManager;', 'getService', binder, (string,), 1)
ops += [0x00c]
call(0x71, 'Landroid/content/IClipboard$Stub;', 'asInterface', api, (binder,), 0)
ops += [0x00c, 0x0212, 0x0312]
literal(1, 'com.android.shell')
ops += [0x0760,sdk,0x0813,29,0x9421]  # SDK, legacy cutoff, array-length v4,v9
read = branch(0x0438)
ops += [0x0446, 0x0309]  # aget-object v4,v9,v3
call(0x71,b64,'decode','[B',(string,'I'),4,3)
ops += [0x040c,0x0522,string]
literal(6,'UTF-8')
call(0x70,string,'<init>','V',('[B',string),5,4,6)
literal(4,'Violet')
call(0x71,clip,'newPlainText',clip,(seq,seq),4,5)
ops += [0x040c]
oldset=branch(0x8734)
call(0x72,api,'setPrimaryClip','V',(clip,string,string,'I'),0,4,1,2,3)
ops += [0x0e]
target(oldset)
call(0x72,api,'setPrimaryClip','V',(clip,string),0,4,1)
ops += [0x0e]
target(read)
oldget=branch(0x8734)
call(0x72,api,'getPrimaryClip',clip,(string,string,'I'),0,1,2,3)
ops += [0x040c]
done=branch(0x29)
target(oldget)
call(0x72,api,'getPrimaryClip',clip,(string,),0,1)
ops += [0x040c]
target(done)
empty=branch(0x0438)
call(0x6e,clip,'getItemAt',item,('I',),4,3)
ops += [0x040c]
call(0x6e,item,'getText',seq,(),4)
ops += [0x040c]
nontext=branch(0x0438)
call(0x6e,'Ljava/lang/Object;','toString',string,(),4)
ops += [0x040c]
literal(5,'UTF-8')
call(0x6e,string,'getBytes','[B',(string,),4,5)
ops += [0x040c,0x2512]
call(0x71,b64,'encodeToString',string,('[B','I'),4,5)
ops += [0x040c,0x0562,stdout]
call(0x6e,out,'print','V',(string,),5,4)
target(empty)
target(nontext)
ops += [0x0e]
dex = assemble(cls,main,methods,literals,ops,outs=5,fields=(stdout,sdk))
(Path(__file__).resolve().parents[1]/'src'/'clipboard-helper.b64').write_text(base64.b64encode(dex).decode()+'\n',encoding='ascii')
