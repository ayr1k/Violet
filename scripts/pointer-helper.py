"""Build the Android logical mouse receiver. No installed APK or network listener.
The private virtio port carries size queries (127), touch snapshots (126,
action:u16, count:u8, then count entries of id:u8 x:u16 y:u16) or mouse packets:
action, x:u16, y:u16, buttons, actionButton, signed wheel. Big-endian coordinates.
"""
from pathlib import Path
import base64
from assemble_dex import assemble

cls = 'Lorg/violet/Pointer;'
string = 'Ljava/lang/String;'
io = 'Ljava/io/RandomAccessFile;'
im = 'Landroid/hardware/input/InputManager;'
dm = 'Landroid/hardware/display/DisplayManagerGlobal;'
info = 'Landroid/view/DisplayInfo;'
event = 'Landroid/view/MotionEvent;'
props,coords = event[:-1]+'$PointerProperties;',event[:-1]+'$PointerCoords;'
clock = 'Landroid/os/SystemClock;'
main = (cls,'main','V',('['+string,))
methods,fields,literals = {main},set(),{'rw'}
ops,labels,jumps = [],{},[]

def call(t,n,r,params,regs,result=None,op=0x6e):
    method=(t,n,r,tuple(params))
    methods.add(method)
    ops.extend([op | len(regs)<<12,method,sum(v<<(4*i) for i,v in enumerate(regs))])
    if result is not None:
        ops.append((0x0c if r[0] in 'L[' else 0x0b if r=='J' else 0x0a) | result<<8)

def const(reg,value):
    ops.extend([0x13|reg<<8,value&65535])

def field(op,t,name,kind,a,b):
    ref=(t,name,kind)
    fields.add(ref)
    ops.extend([op|a<<8|b<<12,ref])

def branch(op,label):
    jumps.append((len(ops),label))
    ops.extend([op,0])

def label(name):
    labels[name]=len(ops)

# v0..15 are the contiguous MotionEvent.obtain arguments. Keep the port, manager,
# and reusable one-pointer arrays live across packets in high registers.
ops.extend([0x0808,32]) # move-object/from16 v8, argv
const(9,0)
ops.extend([0x0146,0x0908]) # aget-object v1, v8, v9
ops.extend([0x22,io,0x021a,'rw'])
call(io,'<init>','V',[string,string],[0,1,2],op=0x70)
ops.extend([0x1008,0])
call(im,'getInstance',im,[],[],17,0x71)
call(dm,'getInstance',dm,[],[],18,0x71)
const(5,1)
const(4,0)
for t,reg in [(props,19),(coords,20)]:
    ops.extend([0x5123,'['+t,0x0222,t]) # new-array v1,v5; new-instance v2
    call(t,'<init>','V',[],[2],op=0x70)
    if t==props:
        field(0x59,props,'id','I',4,2)
        const(3,3) # TOOL_TYPE_MOUSE
        field(0x59,props,'toolType','I',3,2)
    else:
        ops.extend([0x1508,2])
    ops.extend([0x024d,0x0401,0x08|reg<<8,1]) # aput-object, move-object/from16
ops.extend([0x1616,0]) # downTime v22:23
# Touch uses independent arrays and downTime. Retain them across events.
const(5,10)
ops.extend([0x5623,'['+props,0x5723,'['+coords,0x1908,6,0x1a08,7])
const(8,0)
label('initTouch')
for t,array in [(props,6),(coords,7)]:
    ops.extend([0x0222,t])
    call(t,'<init>','V',[],[2],op=0x70)
    if t==props:
        const(3,1)
        field(0x59,props,'toolType','I',3,2) # TOOL_TYPE_FINGER
    ops.extend([0x024d,0x0800|array])
ops.extend([0x08d8,0x0108]) # add-int/lit8 v8,v8,1
branch(0x5834,'initTouch')
ops.extend([0x1b16,0])
const(29,0)
label('loop')
ops.extend([0x0008,16])
call(io,'read','I',[],[0],4)
branch(0x043a,'idle') # if-ltz v4
const(1,127)
branch(0x1433,'packet') # if-ne v4,v1
ops.extend([0x0208,18])
const(3,0)
call(dm,'getDisplayInfo',info,['I'],[2,3],2)
for name in ['logicalWidth','logicalHeight']:
    field(0x52,info,name,'I',3,2)
    call(io,'writeInt','V',['I'],[0,3])
branch(0x29,'loop')
label('packet')
const(1,126)
branch(0x1433,'motion')
call(io,'readUnsignedShort','I',[],[0],4)
call(io,'readUnsignedByte','I',[],[0],5)
branch(0x053d,'quit') # if-lez count
const(1,10)
branch(0x1536,'quit') # if-gt count,10
ops.extend([0x0608,25,0x0708,26])
const(8,0)
label('finger')
ops.extend([0x0246,0x0806]) # properties[index]
call(io,'readUnsignedByte','I',[],[0],3)
field(0x59,props,'id','I',3,2)
ops.extend([0x0146,0x0807]) # coordinates[index]
for axis in [0,1]:
    call(io,'readUnsignedShort','I',[],[0],2)
    ops.append(0x2282)
    const(3,axis)
    call(coords,'setAxisValue','V',['I','F'],[1,3,2])
ops.extend([0x0215,0x3f80])
const(3,2)
call(coords,'setAxisValue','V',['I','F'],[1,3,2])
ops.extend([0x08d8,0x0108])
branch(0x5834,'finger')
ops.extend([0x1d02,5]) # active count for emergency cancel on EOF
const(1,1)
branch(0x1432,'finished')
const(1,3)
branch(0x1433,'touch')
label('finished')
const(29,0)
label('touch')
call(clock,'uptimeMillis','J',[],[],2,0x71)
branch(0x0439,'touchTime')
ops.extend([0x1b05,2])
label('touchTime')
ops.extend([0x0005,27])
const(9,0)
const(14,0x1002) # SOURCE_TOUCHSCREEN
const(24,0)
branch(0x29,'obtain')
label('quit')
ops.append(0x0e)
label('idle')
ops.extend([0x0502,29])
branch(0x0538,'sleep')
ops.extend([0x0608,25,0x0708,26])
const(4,3) # ACTION_CANCEL
branch(0x29,'finished')
label('sleep')
ops.extend([0x0216,50])
call(clock,'sleep','V',['J'],[2,3],op=0x71)
branch(0x29,'loop')
label('motion')
ops.extend([0x0108,21])
for axis in [0,1]:
    call(io,'readUnsignedShort','I',[],[0],2)
    ops.append(0x2282) # int-to-float v2, v2
    const(3,axis)
    call(coords,'setAxisValue','V',['I','F'],[1,3,2])
call(io,'readUnsignedByte','I',[],[0],9)
call(io,'readUnsignedByte','I',[],[0],24)
call(io,'readByte','B',[],[0],2)
ops.append(0x2282)
const(3,9) # AXIS_VSCROLL
call(coords,'setAxisValue','V',['I','F'],[1,3,2])
const(2,0)
branch(0x0938,'pressure')
ops.extend([0x0215,0x3f80]) # 1.0f
label('pressure')
const(3,2)
call(coords,'setAxisValue','V',['I','F'],[1,3,2])
call(clock,'uptimeMillis','J',[],[],2,0x71)
branch(0x0439,'time')
ops.extend([0x1605,2])
label('time')
ops.extend([0x0005,22]) # move-wide/from16 v0, v22
const(5,1)
ops.extend([0x0608,19,0x0708,20])
const(14,0x2002) # SOURCE_MOUSE
label('obtain')
const(8,0)
ops.extend([0x0a15,0x3f80,0x0b15,0x3f80])
const(12,0)
const(13,0)
const(15,0)
obtain=(event,'obtain',event,('J','J','I','I','['+props,'['+coords,'I','I','F','F','I','I','I','I'))
methods.add(obtain)
ops.extend([0x1077,obtain,0,0x000c,0x0102,24]) # static/range, move-result-object, move/from16
call(event,'setActionButton','V',['I'],[0,1])
ops.extend([0x0108,17])
const(2,0) # asynchronous
call(im,'injectInputEvent','Z',['Landroid/view/InputEvent;','I'],[1,0,2],3)
call(event,'recycle','V',[],[0])
branch(0x29,'loop')
for i,name in jumps:
    ops[i+1]=(labels[name]-i)&65535
dex=assemble(cls,main,methods,literals,ops,registers=33,outs=16,fields=fields)
(Path(__file__).resolve().parents[1]/'src/pointer-helper.b64').write_bytes(base64.b64encode(dex)+b'\n')
