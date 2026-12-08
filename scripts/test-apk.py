"""Generate a disposable Android Activity for offline installer tests.
No SDK, network, permissions or existing keystore required. JDK 17+.
"""
from pathlib import Path
from probe_dex import build
import subprocess, sys, struct, tempfile, zipfile, secrets
def p(fmt,*v): return struct.pack('<'+fmt,*v)
def chunk(tag,header,data=b''): return p('HHI',tag,8+len(header),8+len(header)+len(data))+header+data
strings=['versionCode','versionName','minSdkVersion','targetSdkVersion','hasCode','label',
    'name','manifest','android','http://schemas.android.com/apk/res/android','package','org.violet.probe','1.0',
    'uses-sdk','application','Violet Probe','activity','org.violet.probe.MainActivity','intent-filter','action','android.intent.action.MAIN',
    'category','android.intent.category.LAUNCHER','split','config.violet']
# Run both translation probes without overwriting the pointer-test application.
if len(sys.argv)==4 and sys.argv[3]=='--isolated-abi':
    strings[11]+={ 'arm64-v8a':'.arm64', 'armeabi-v7a':'.arm32' }[sys.argv[2]]
ids=[0x0101021b,0x0101021c,0x0101020c,0x01010270,0x0101000c,0x01010001,0x01010003]
refs=b''; text=b''
for s in strings:
    refs+=p('I',len(text))
    text+=p('H',len(s))+s.encode('utf-16le')+b'\0\0'
text+=bytes(-len(text)%4)
pool=chunk(1,p('5I',len(strings),0,0,28+len(refs),0),refs+text)
resource=chunk(0x180,b'',p('7I',*ids))
N=0xffffffff
def xml(t,d): return chunk(t,p('II',1,N),d)
def attr(i,t,v): return p('IIIHBBI',N if i in (10,23) else 9,i,v if t==3 else N,8,0,t,v)
def begin(id,*args):return xml(0x102,p('II6H',N,id,20,20,len(args),0,0,0)+b''.join(args))
def end(id):return xml(0x103,p('II',N,id))
doc=chunk(3,b'',pool+resource+xml(0x100,p('II',8,9))+
    begin(7,attr(0,16,1),attr(1,3,12),attr(10,3,11))+
    begin(13,attr(2,16,21),attr(3,16,28))+end(13)+
    begin(14,attr(5,3,15))+begin(16,attr(6,3,17))+begin(18)+
    begin(19,attr(6,3,20))+end(19)+begin(21,attr(6,3,22))+end(21)+
    end(18)+end(16)+end(14)+end(7)+xml(0x101,p('II',8,9)))
split=len(sys.argv)>2 and sys.argv[2]=='--split'
pointer=len(sys.argv)>2 and sys.argv[2]=='--pointer'
abi=sys.argv[2] if len(sys.argv)>2 and not (split or pointer) else None
if abi and abi not in ('arm64-v8a','armeabi-v7a'):
    raise SystemExit('Expected arm64-v8a or armeabi-v7a')
out=Path(sys.argv[1]).absolute()
part=out.with_name(out.stem+'-config.apk')
if out.exists() or (split and part.exists()):raise SystemExit('Choose a new output filename')
with tempfile.TemporaryDirectory() as tmp:
    key=str(Path(tmp)/'temp.p12')
    password=secrets.token_hex(16)
    subprocess.run(['keytool','-genkeypair','-keystore',key,'-storepass',password,
        '-alias','probe','-keyalg','RSA','-dname','CN=Violet Local Test','-validity','60'],check=True)
    apk=Path(tmp)/'unsigned.apk'
    with zipfile.ZipFile(apk,'w') as z:
        z.writestr('AndroidManifest.xml',doc)
        z.writestr('classes.dex',build(abi,pointer=pointer))
        if abi:
            from arm_probe import library
            z.writestr('lib/'+abi+'/libvioletprobe.so',library(Path(tmp),abi),compress_type=zipfile.ZIP_DEFLATED)
    subprocess.run(['jarsigner','-keystore',key,'-storepass',password,'-signedjar',str(out),str(apk),'probe'],check=True)

    if split:
        # A resource-only configuration split with the same package, version and signer.
        manifest=chunk(3,b'',pool+resource+xml(0x100,p('II',8,9))+
            begin(7,attr(0,16,1),attr(1,3,12),attr(10,3,11),attr(23,3,24))+
            begin(13,attr(2,16,21),attr(3,16,28))+end(13)+
            begin(14,attr(4,18,0))+end(14)+end(7)+xml(0x101,p('II',8,9)))
        with zipfile.ZipFile(apk,'w') as z:
            z.writestr('AndroidManifest.xml',manifest)
            z.writestr('assets/violet-test.txt',b'Violet Split')
        subprocess.run(['jarsigner','-keystore',key,'-storepass',password,'-signedjar',str(part),str(apk),'probe'],check=True)
