"""Interactive GUI on an isolated desktop. Only the loopback SSH fixture is used."""
from arrow_test import *

def soak(seconds=360):
    os.environ["PW_RETRY"]="1"
    os.environ.pop("PW_TMUX",None)
    os.environ.pop("PW_RECOVER",None)
    os.environ.pop("PW_LEGACY_ARROWS",None)
    f=Fixture()
    started=time.monotonic()
    try:
        with App(ROOT/'qa/build/putty.exe','-ws','127.0.0.1',str(f.port),'fixture','0','3') as app:
            def login():
                dlg=app.window('PuTTYHostKeyDialog',22)
                time.sleep(.2)
                info=' '.join(txt(x) for x in enum(dlg))
                assert fp in info and '127.0.0.1' in info
                ok(api(U,'PostMessageW',I,H,D,L,L)(dlg,0x111,1000,0))
                assert f.ready.wait(6)
                time.sleep(.25)
                return next(ch for ch in f.t._channels.values() if ch.active)
            stream=login()
            hwnd=app.window("PuTTY")
            assert len(f.commands)==1 and f.commands[0].startswith(b"codex;")
            count=0
            for cycle in range(5):
                if cycle:
                    f.t.close()
                    f.th.join(3)
                    f.ready.clear()
                    if cycle==1:
                        f.sock.close()
                        time.sleep(7)
                        f.sock=socket.socket()
                        f.sock.bind(('127.0.0.1',f.port))
                        f.sock.listen(1)
                        f.sock.settimeout(30)
                    f.th=threading.Thread(target=f.run,daemon=True)
                    f.th.start()
                    stream=login()
                while time.monotonic()-started < (cycle+1)*seconds/5 or count<=cycle:
                    assert not app.done() and f.t.is_active()
                    stream.sendall((b"\x1b[32mSSH stability 0123456789\x1b[0m\r\n"*250)+
                                   (b'\x1b[?1h' if count%2 else b'\x1b[?1l'))
                    prev=len(f.received)
                    arrow(hwnd,37,0x4b,True)
                    wait(lambda:len(f.received)>prev,3,"arrow")
                    assert f.received[prev:]==b"\x1b[1;2D"
                    count+=1
                    time.sleep(.87)
                print("PASS cycle",cycle+1,"auth",f.auth,"frames",count,"elapsed",round(time.monotonic()-started),flush=True)
            assert f.auth==5 and len(f.commands)==1 and not f.requests
            print("PASS 4 verified reconnects without replay, lines",count*250)
    finally:
        f.close()

if __name__=="__main__":
    soak()
