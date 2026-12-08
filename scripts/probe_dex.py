"""Tiny self-contained test Activity. Emits DEX 035 for an offline SDK-free smoke test."""
import hashlib
import struct
import zlib


def pack(fmt, *values):
    return struct.pack('<' + fmt, *values)


def leb(x):
    return bytes([x]) if x < 128 else bytes([128 | (x & 127)]) + leb(x >> 7)


def build(abi=None, pointer=False):
    base = 'Landroid/app/Activity;'
    main = 'Lorg/violet/probe/MainActivity;'
    text = 'Landroid/widget/TextView;'
    context = 'Landroid/content/Context;'
    bundle = 'Landroid/os/Bundle;'
    view = 'Landroid/view/View;'
    chars = 'Ljava/lang/CharSequence;'
    greeting = 'Violet    /    Android guest is ready'
    types = sorted([base, main, text, context, bundle, view, chars, 'I', 'V'])
    methods = sorted([
        (base, '<init>', ''), (base, 'onCreate', bundle), (base, 'setContentView', view),
        (text, '<init>', context), (text, 'setText', chars), (text, 'setGravity', 'I'),
        (main, '<init>', ''), (main, 'onCreate', bundle)
    ])
    strings = sorted(set(types + [greeting, 'VL', 'VI'] + [n for _, n, _ in methods]))
    string = 'Ljava/lang/String;'
    system = 'Ljava/lang/System;'
    load = (system, 'loadLibrary', string)
    echo = (main, 'echo', string)
    if abi:
        greeting = 'Violet    /    '+abi+' JNI ready'
        types = sorted(types + [string,system])
        methods = sorted(methods+[load,echo])
        strings = sorted(set(strings+[string,system,'echo','loadLibrary','LL','violetprobe',greeting]))
    motion = 'Landroid/view/MotionEvent;'
    log = 'Landroid/util/Log;'
    dispatch = [(main, name, motion) for name in ['dispatchGenericMotionEvent','dispatchTouchEvent']]
    show = (motion, 'toString', '')
    record = (log, 'i', (string,string))
    if pointer:
        assert not abi
        methods = sorted(methods + dispatch + [show,record])
        types = sorted(types+[string,motion,log,'Z'])
        strings = sorted(set(strings+types+[m[1] for m in methods]+['ZL','ILL','L','VioletPointer']))
    def signature(method):
        if method in dispatch: return ('Z',motion)
        if method == show: return (string,'')
        if method == record: return ('I',(string,string))
        return (string if method == echo else 'V', method[2])
    def args(a):
        return a if isinstance(a,tuple) else (a,) if a else ()
    signatures = sorted(set(map(signature,methods)), key=lambda x:(x[0],args(x[1])))
    si, ti, mi = strings.index, types.index, methods.index
    s0 = 112
    t0 = s0 + 4 * len(strings)
    p0 = t0 + 4 * len(types)
    m0 = p0 + 12 * len(signatures)
    c0 = m0 + 8 * len(methods)
    data0 = c0 + 32
    data = bytearray()

    def add(b, align=1):
        data.extend(bytes(-len(data) % align))
        off = data0 + len(data)
        data.extend(b)
        return off

    offsets = [add(leb(len(s)) + s.encode('ascii') + b'\0') for s in strings]
    params = {a: add(pack('I',len(args(a)))+b''.join(pack('H',ti(t)) for t in args(a)),4) for a in sorted({a for _,a in signatures if a},key=args)}

    def invoke(op, method, *regs):
        return [op + (len(regs) << 12), mi(method), sum(r << (4 * j) for j, r in enumerate(regs))]

    def code(regs, args, ops):
        return add(pack('4HII', regs, args, 2, 0, 0, len(ops)) + pack(str(len(ops))+'H', *ops), 4)

    init = code(1, 1, invoke(0x70, (base, '<init>', ''), 0) + [0x0e])
    # v0 = new TextView(this), text centered, setContentView(v0).
    set_text = [0x11a, si(greeting)]
    if abi:
        set_text = ([0x11a, si('violetprobe')] + invoke(0x71,load,1) + set_text
                    + invoke(0x71,echo,1) + [0x10c])
    create = code(4, 2, invoke(0x6f, (base, 'onCreate', bundle), 2, 3)
                  + [0x22, ti(text)] + invoke(0x70, (text, '<init>', context), 0, 2)
                  + set_text + invoke(0x6e, (text, 'setText', chars), 0, 1)
                  + [0x113, 17] + invoke(0x6e, (text, 'setGravity', 'I'), 0, 1)
                  + invoke(0x6e, (base, 'setContentView', view), 2, 0) + [0x0e])
    if pointer:
        event_code = [code(4,2,[0x1a,si('VioletPointer')]+invoke(0x6e,show,3)+[0x10c]
                           +invoke(0x71,record,0,1)+[0x1012,0x0f]) for _ in dispatch]
    constructor = mi((main, '<init>', ''))
    extra = leb(mi(echo)-constructor) + leb(0x109) + leb(0) if abi else b''
    virtual = [(mi((main,'onCreate',bundle)),4,create)]
    if pointer:
        virtual.extend((mi(m),1,c) for m,c in zip(dispatch,event_code))
    decl=bytes([0,0,2 if abi else 1,len(virtual)]) + leb(constructor) + leb(0x10001) + leb(init) + extra
    previous=0
    for idx,flags,offset in sorted(virtual):
        decl+=leb(idx-previous)+leb(flags)+leb(offset)
        previous=idx
    cls=add(decl)
    map0 = add(b'', 4)
    sections = [(0, 1, 0), (1, len(strings), s0), (2, len(types), t0), (3, len(signatures), p0),
                (5, len(methods), m0), (6, 1, c0), (0x2002, len(strings), data0),
                (0x1001, len(params), min(params.values())), (0x2001, 4 if pointer else 2, init),
                (0x2000, 1, cls), (0x1000, 1, map0)]
    add(pack('I', len(sections)) + b''.join(pack('III', *x) for x in sections))
    body = pack('20I', data0+len(data), 112, 0x12345678, 0, 0, map0,
                len(strings), s0, len(types), t0, len(signatures), p0, 0, 0,
                len(methods), m0, 1, c0, len(data), data0)
    body += b''.join(pack('I', i) for i in offsets + [si(t) for t in types])
    body += b''.join(pack('III', si(r[0]+''.join(t[0] for t in args(a))), ti(r), params.get(a, 0)) for r,a in signatures)
    body += b''.join(pack('HHI', ti(t), signatures.index(signature((t,n,a))), si(n)) for t, n, a in methods)
    body += pack('8I', ti(main), 1, ti(base), 0, 0xffffffff, 0, cls, 0) + data
    body = hashlib.sha1(body).digest() + body
    return b'dex\n035\0' + pack('I', zlib.adler32(body)) + body
