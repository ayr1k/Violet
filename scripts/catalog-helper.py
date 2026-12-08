"""Generate a read-only icon/label helper for app_process with no SDK dependency.
Registers v0..v4 hold the output stream, PackageManager, index, count, package.
v5..v14 are scratch. v15 holds argv. Each record is three bounded lines.
"""
from pathlib import Path
import base64
from assemble_dex import assemble

cls='Lorg/violet/Catalog;'
obj='Ljava/lang/Object;'
string='Ljava/lang/String;'
main=(cls,'main','V',('['+string,))
methods={main}
literals=set()
ops=[]
def call(owner,name,result,args,regs,out=None,op=0x6e):
    ref=(owner,name,result,tuple(args))
    methods.add(ref)
    ops.extend([op | len(regs)<<12 | (regs[4]<<8 if len(regs)==5 else 0),ref,sum(r<<(4*j) for j,r in enumerate(regs[:4]))])
    if out is not None:
        ops.append((0x0c if result[0] in 'L[' else 0x0a)|out<<8)
def literal(reg,s):
    literals.add(s)
    ops.extend([0x1a|reg<<8,s])
def constant(reg,i):
    ops.extend([0x13|reg<<8,i])
def encode():
    constant(8,2)  # NO_WRAP
    call('Landroid/util/Base64;','encodeToString',string,['[B','I'],[6,8],6,0x71)
    call(stream,'println','V',[string],[0,6])

thread='Landroid/app/ActivityThread;'
context='Landroid/content/Context;'
pm='Landroid/content/pm/PackageManager;'
info='Landroid/content/pm/ApplicationInfo;'
draw='Landroid/graphics/drawable/Drawable;'
bitmap='Landroid/graphics/Bitmap;'
config='Landroid/graphics/Bitmap$Config;'
fmt='Landroid/graphics/Bitmap$CompressFormat;'
canvas='Landroid/graphics/Canvas;'
buf='Ljava/io/ByteArrayOutputStream;'
stream='Ljava/io/PrintStream;'
looper='Landroid/os/Looper;'
field='Ljava/lang/reflect/Field;'
clazz='Ljava/lang/Class;'
call(looper,'prepareMainLooper','V',[],[],None,0x71)
call(thread,'systemMain',thread,[],[],1,0x71)
call(thread,'getSystemContext','Landroid/app/ContextImpl;',[],[1],1)
call(context,'getPackageManager',pm,[],[1],1)
literal(5,'java.lang.System')
call(clazz,'forName',clazz,[string],[5],5,0x71)
literal(6,'out')
call(clazz,'getField',field,[string],[5,6],5)
constant(6,0)
call(field,'get',obj,[obj],[5,6],0)
ops.extend([0x1f,stream])  # check-cast
constant(2,0)
ops.append(0xf321)  # array-length v3,v15
loop=len(ops)
ops.extend([0x3235,0])  # if-ge v2,v3
ops.extend([0x446,0x020f])  # aget-object v4,v15,v2
constant(6,0)
call(pm,'getApplicationInfo',info,[string,'I'],[1,4,6],5)
call(pm,'getApplicationLabel','Ljava/lang/CharSequence;',[info],[1,5],6)
call(obj,'toString',string,[],[6],6)
call(string,'getBytes','[B',[],[6],6)
call(stream,'println','V',[string],[0,4])
encode()
call(pm,'getApplicationIcon',draw,[info],[1,5],5)
literal(6,'ARGB_8888')
call(config,'valueOf',config,[string],[6],6,0x71)
constant(7,72)
call(bitmap,'createBitmap',bitmap,['I','I',config],[7,7,6],6,0x71)
ops.extend([0x822,canvas])
call(canvas,'<init>','V',[bitmap],[8,6],None,0x70)
constant(9,0)
call(draw,'setBounds','V',['I']*4,[5,9,9,7,7])
call(draw,'draw','V',[canvas],[5,8])
ops.extend([0x922,buf])
call(buf,'<init>','V',[],[9],None,0x70)
literal(7,'PNG')
call(fmt,'valueOf',fmt,[string],[7],7,0x71)
constant(8,100)
call(bitmap,'compress','Z',[fmt,'I','Ljava/io/OutputStream;'],[6,7,8,9])
call(bitmap,'recycle','V',[],[6])
call(buf,'toByteArray','[B',[],[9],6)
encode()
ops.extend([0x2d8,0x102])  # add-int/lit8 v2,v2,1
ops.extend([0x29,(loop-len(ops))&65535])
ops[loop+1]=len(ops)-loop
constant(7,0)
call('Ljava/lang/System;','exit','V',['I'],[7],None,0x71)
ops.append(0x0e)
dex=assemble(cls,main,methods,literals,ops,16,5)
(Path(__file__).resolve().parents[1]/'src/catalog-helper.b64').write_bytes(base64.b64encode(dex)+b'\n')
