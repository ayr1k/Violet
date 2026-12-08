"""Build a tiny ARM-only JNI library for compatibility testing without an NDK.
The complete function returns its third argument (a Java String reference).
ELF relocatable object, linked into a standard shared library by Rust's lld.
"""
import struct, subprocess
from pathlib import Path

def library(directory, abi):
    x64 = abi == 'arm64-v8a'
    assert x64 or abi == 'armeabi-v7a'
    # AArch64 mov x0,x2; ret. A32 mov r0,r2; bx lr.
    code = struct.pack('<II',*( (0xaa0203e0,0xd65f03c0) if x64 else (0xe1a00002,0xe12fff1e) ))
    symbol = b'Java_org_violet_probe_MainActivity_echo'
    strings = b'\0.text\0.symtab\0.strtab\0'+symbol+b'\0'
    word, hdr, sh, sy = ('Q',64,64,24) if x64 else ('I',52,40,16)
    addr = strings.index(symbol)
    sym = struct.pack('<IBBHQQ',addr,0x12,0,1,0,len(code)) if x64 else struct.pack('<IIIBBH',addr,0,len(code),0x12,0,1)
    data = code + bytes(sy) + sym + strings
    data += bytes(-len(data)%8)
    def section(name,kind,flags,offset,size,link,info,align,entry):
        return struct.pack('<II'+4*word+'II'+2*word,strings.index(name),kind,flags,0,
                           offset,size,link,info,align,entry)
    sections = bytes(sh)+section(b'.text',1,6,hdr,8,0,0,4,0)
    sections += section(b'.symtab',2,0,hdr+8,sy*2,3,1,8 if x64 else 4,sy)
    sections += section(b'.strtab',3,0,hdr+8+sy*2,len(strings),0,0,1,0)
    ident = b'\x7fELF'+bytes([2 if x64 else 1,1,1])+bytes(9)
    header = ident + struct.pack('<HHI'+3*word+'I6H',1,183 if x64 else 40,1,0,0,hdr+len(data),
                                 0 if x64 else 0x05000000,hdr,0,0,sh,4,3)
    obj = directory/'echo.o'
    obj.write_bytes(header+data+sections)
    root=Path(subprocess.check_output(['rustc','--print','sysroot'],text=True).strip())
    linker=next(root.glob('lib/rustlib/*/bin/rust-lld.exe'))
    out=directory/'libvioletprobe.so'
    subprocess.run([linker,'-flavor','gnu','-shared','--hash-style=both','-z','noexecstack',
                    '-soname',out.name,'-o',out,obj],check=True)
    return out.read_bytes()
