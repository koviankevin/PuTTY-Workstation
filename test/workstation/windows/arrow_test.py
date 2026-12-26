"""Private desktop, temporary loopback SSH fixture. No clipboard or saved sessions."""
from transfer_test import *
def arrow(hwnd, key, scan, shift=False, ctrl=False):
    private()
    assert cls(hwnd)=='PuTTY'
    cur=K.GetCurrentThreadId()
    target=api(U,'GetWindowThreadProcessId',D,H,H)(hwnd,None)
    attach=api(U,'AttachThreadInput',I,D,D,I)
    ok(attach(cur,target,1))
    try:
        keys=(c.c_ubyte*256)()
        keys[key]=128
        if shift:keys[16]=keys[160]=128
        if ctrl:keys[17]=keys[162]=128
        ok(api(U,'SetKeyboardState',I,H)(keys))
        for msgid,extra in [(0x100,0),(0x101,0xc0000000)]:
            ok(api(U,'PostMessageW',I,H,D,L,L)(hwnd,msgid,key,extra|0x1000001|(scan<<16)))
        time.sleep(.12)
    finally:
        U.SetKeyboardState((c.c_ubyte*256)())
        ok(attach(cur,target,0))
def run(exe,legacy):
    f=Fixture()
    try:
        os.environ['PW_LEGACY_ARROWS']='1' if legacy else '0'
        with App(exe,'-ws','127.0.0.1',str(f.port),'fixture','0','0') as app:
            d=app.window('PuTTYHostKeyDialog',10)
            time.sleep(.15)
            info=' '.join(txt(x) for x in enum(d))
            assert fp in info and '127.0.0.1' in info
            ok(api(U,'PostMessageW',I,H,D,L,L)(d,0x111,1000,0))
            assert f.ready.wait(6)
            h=app.window('PuTTY')
            time.sleep(.25)
            channel=next(x for x in f.t._channels.values() if x.active)
            for mode in [False,True,False]:
                channel.sendall(b'\x1b[?1h' if mode else b'\x1b[?1l')
                time.sleep(.15)
                for key,scan,letter,modifier in [(37,75,'D',0),(37,75,'D',1),(39,77,'C',1),(38,72,'A',1),(40,80,'B',1),(37,75,'D',2),(37,75,'D',3)]:
                    start=len(f.received)
                    arrow(h,key,scan,modifier&1,modifier&2)
                    wait(lambda:len(f.received)>start,2,'arrow')
                    seq=bytes(f.received[start:])
                    if legacy:
                        prefix=b'\x1bO' if mode!=bool(modifier&2) else b'\x1b['
                    else:
                        prefix=(b'\x1bO' if mode else b'\x1b[') if modifier==0 else [None,b'\x1b[1;2',b'\x1b[1;5',b'\x1b[1;6'][modifier]
                    expect=prefix+letter.encode()
                    if letter=='D' and modifier<=1:print('app' if mode else 'normal','Shift+Left' if modifier else 'Left',repr(seq))
                    assert seq==expect,(mode,modifier,seq,expect)
            assert f.auth==1 and not f.requests
            print('PASS 21 arrow sequences', 'classic' if legacy else 'xterm')
    finally:
        f.close()
if __name__=='__main__':
    if '--baseline' in sys.argv:run(ROOT/'compact/PuTTY-Workstation/PuTTY-Core.exe',True)
    else:
        run(ROOT/'qa/build/putty.exe',False)
        run(ROOT/'qa/build/putty.exe',True)
