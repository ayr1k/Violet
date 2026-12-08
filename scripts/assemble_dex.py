"""Serialize one static main method (no external Android build dependencies)."""
import hashlib, zlib
from probe_dex import leb, pack

def assemble(cls,main,methods,literals,ops,registers=10,outs=3,fields=()):
    obj='Ljava/lang/Object;'
    types = sorted({obj} | {x for t,_,r,a in methods for x in (t,r,*a)})
    fields = sorted(fields, key=lambda f:(f[0],f[1],f[2]))
    types = sorted(set(types) | {x for owner,_,kind in fields for x in (owner,kind)})
    sig = sorted({(r,a) for _,_,r,a in methods})
    methods = sorted(methods)
    def short(r,a):
        return ''.join('L' if t.startswith(('L','[')) else t for t in (r,*a))
    strings = sorted(literals | set(types) | {name for _,name,_ in fields} | {n for _,n,_,_ in methods} | {short(*s) for s in sig})
    si,ti,mi = strings.index, types.index, methods.index
    s0 = 112
    t0 = s0+4*len(strings)
    p0 = t0+4*len(types)
    f0 = p0+12*len(sig)
    m0 = f0+8*len(fields)
    c0 = m0+8*len(methods)
    data0 = c0+32
    data = bytearray()
    def add(b, align=1):
        data.extend(bytes(-len(data)%align))
        pos = data0 + len(data)
        data.extend(b)
        return pos
    offsets = [add(leb(len(s))+s.encode('ascii')+b'\0') for s in strings]
    params = {a:add(pack('I',len(a))+b''.join(pack('H',ti(t)) for t in a),4)
              for a in sorted({a for _,a in sig if a})}
    units = [x if isinstance(x,int) else fields.index(x) if isinstance(x,tuple) and len(x)==3 else mi(x) if isinstance(x,tuple)
             else ti(x) if x in types else si(x) for x in ops]
    code = add(pack('4HII',registers,1,outs,0,0,len(units))+pack(str(len(units))+'H',*units),4)
    decl = add(bytes([0,0,1,0])+leb(mi(main))+leb(9)+leb(code))
    map0 = add(b'',4)
    sections = [(0,1,0),(1,len(strings),s0),(2,len(types),t0),(3,len(sig),p0),
                (5,len(methods),m0),(6,1,c0),(0x2002,len(strings),data0),
                (0x1001,len(params),min(params.values())),(0x2001,1,code),
                (0x2000,1,decl),(0x1000,1,map0)]
    if fields: sections.insert(4,(4,len(fields),f0))
    add(pack('I',len(sections))+b''.join(pack('III',*x) for x in sections))
    body = pack('20I',data0+len(data),112,0x12345678,0,0,map0,len(strings),s0,len(types),t0,
                len(sig),p0,len(fields),f0 if fields else 0,len(methods),m0,1,c0,len(data),data0)
    body += b''.join(pack('I',i) for i in offsets+[si(t) for t in types])
    body += b''.join(pack('III',si(short(r,a)),ti(r),params.get(a,0)) for r,a in sig)
    body += b''.join(pack('HHI',ti(t),ti(kind),si(n)) for t,n,kind in fields)
    body += b''.join(pack('HHI',ti(t),sig.index((r,a)),si(n)) for t,n,r,a in methods)
    body += pack('8I',ti(cls),1,ti(obj),0,0xffffffff,0,decl,0)+data
    body = hashlib.sha1(body).digest()+body
    dex = b'dex\n035\0'+pack('I',zlib.adler32(body))+body
    return dex
