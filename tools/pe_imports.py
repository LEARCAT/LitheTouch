import sys, struct

def parse(path):
    data = open(path, 'rb').read()
    if data[:2] != b'MZ':
        return []
    pe_off = struct.unpack_from('<I', data, 0x3c)[0]
    if data[pe_off:pe_off+4] != b'PE\0\0':
        return []
    coff = pe_off + 4
    machine, nsec, _, _, _, opt_size, _ = struct.unpack_from('<HHIIIHH', data, coff)
    opt = coff + 20
    magic = struct.unpack_from('<H', data, opt)[0]
    pe32p = magic == 0x20b
    dd = opt + (112 if pe32p else 96)
    imp_rva, imp_size = struct.unpack_from('<II', data, dd + 8)  # import dir is index 1
    if imp_rva == 0:
        return []
    secs = []
    so = opt + opt_size
    for i in range(nsec):
        s = so + i*40
        name = data[s:s+8].rstrip(b'\0').decode('latin1')
        vsize, vaddr, rawsize, rawptr = struct.unpack_from('<IIII', data, s+8)
        secs.append((vaddr, vaddr+vsize, rawptr))
    def rva2off(r):
        for a,b,p in secs:
            if a <= r < b:
                return p + (r-a)
        return None
    out = []
    off = rva2off(imp_rva)
    if off is None:
        return []
    while off + 20 <= len(data):
        oft, ts, fc, name_rva, ft = struct.unpack_from('<IIIII', data, off)
        if name_rva == 0:
            break
        noff = rva2off(name_rva)
        dll = data[noff:data.index(b'\0', noff)].decode('latin1') if noff is not None else '?'
        funcs = []
        po = rva2off(oft or ft)
        if po is not None:
            j = 0
            while po + (8 if pe32p else 4)*(j+1) <= len(data):
                if pe32p:
                    v = struct.unpack_from('<Q', data, po + 8*j)[0]
                else:
                    v = struct.unpack_from('<I', data, po + 4*j)[0]
                if v == 0:
                    break
                if v & (1 << (63 if pe32p else 31)):
                    funcs.append('#%d' % (v & 0xffff))
                else:
                    fo = rva2off(v)
                    if fo is not None and data[fo:fo+2] != b'\0\0':
                        funcs.append(data[fo:data.index(b'\0', fo)].decode('latin1'))
                j += 1
                if j > 2000: break
        out.append((dll, funcs))
        off += 20
    return out

keys = ['SetWindowsHook','UnhookWindowsHook','CallNextHook','GetGUIThreadInfo','GetForegroundWindow',
        'GetWindowThreadProcessId','WindowFromPoint','GetClassName','SendMessage','PostMessage',
        'ImmGetContext','ImmAssociateContext','ImmSetCompositionWindow','ImmNotifyIME',
        'GetCaretPos','CreateCaret','ShowCaret','SetCaretPos','GetFocus','GetGUIThreadInfo',
        'AttachThreadInput','SetFocus','GetCursorPos','GetMessage','PeekMessage','TranslateMessage',
        'GetWindowRect','ScreenToClient','ClientToScreen','IsWindowVisible','GetWindowLong','SetWindowLong',
        'CreateWindow','RegisterClass','LoadLibrary','GetAsyncKeyState','GetKeyState','ToUnicodeEx',
        'MapVirtualKey','SendInput','keybd_event','mouse_event','GetKeyboardLayout','ActivateKeyboardLayout',
        'UIAutomation','AccessibleObjectFromWindow','ObjectFromLresult']

for path in sys.argv[1:]:
    print('=' * 70)
    print(path)
    try:
        imps = parse(path)
    except Exception as e:
        print('  parse error', e); continue
    for dll, funcs in imps:
        hits = [f for f in funcs if any(k.lower() in f.lower() for k in keys)]
        print('  [%s] %d imports' % (dll, len(funcs)))
        if hits:
            print('     KEY:', ', '.join(hits))
