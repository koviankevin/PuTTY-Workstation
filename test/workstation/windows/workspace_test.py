from transfer_test import *
from pathlib import Path
import shutil
pictures='--images' in sys.argv
out=ROOT/('qa/ui-fixture' if pictures else 'qa/ui')
run=ROOT/'qa'/('run-'+nonce)
run.mkdir()
if pictures:
    image=clipboard('png')
    image.save(run/'synthetic.png')
for name in ['PuTTY-Workstation.exe','PuTTY-Core.exe']:shutil.copy2(out/name,run/name)
print('Run',run.name)
one,two,three,four=Fixture(),Fixture(),Fixture(),Fixture()
try:
    with App(run/'PuTTY-Workstation.exe',str(one.port),str(two.port),str(three.port),str(four.port)) as a:
        try:
            for j,srv in enumerate([one,two,three,four],1):
                p=run/('pid'+str(j))
                wait(lambda:p.exists() and p.stat().st_size or a.done(),145,'test first tab')
                assert not a.done()
                engine=int(p.read_text(encoding='utf-8'))
                def hostdialog():
                    return next((x for x in enum() if pid(x)==engine and cls(x)=='PuTTYHostKeyDialog'),None)
                h=wait(hostdialog,9,'test host key dialog')
                time.sleep(.15)
                desc=' '.join(txt(x) for x in enum(h))
                assert fp in desc and '127.0.0.1' in desc,'test host identity not confirmed'
                ok(api(U,'PostMessageW',I,H,D,L,L)(h,0x111,1000,0))
                assert srv.ready.wait(5),'shell never opened'
                print('PASS verified loopback host fingerprint, connect once',j)
                (run/('ready'+str(j))).write_text('ready')
                if j==2 and pictures:
                    wait(lambda:len(one.requests) and one.requests[0].done and one.received.endswith(b'.png') or a.done(),32,'docked image')
                    assert len(one.requests)==1 and not two.requests
                    result=Image.open(io.BytesIO(one.requests[0].data))
                    assert result.convert('RGB').tobytes()==image.tobytes()
                    print('PASS active tab pixel-perfect upload, other tab disabled')
                    (run/'pictures-ok').write_text('ok')
            wait(a.done,22,'workspace checks')
            assert one.auth==two.auth==three.auth==four.auth==1
            assert three.received==b'f' and four.received==b'g'
            assert not two.files and not two.listed and one.listed
            assert bytes(one.files['./往返.bin'].data)==bytes((i%251 for i in range(180123)))
            assert one.files['./empty'].done and not one.files['./empty'].data
            if not pictures:
                big='測試 20MiB.bin'
                assert len(one.files['./'+big].data)==20*1024*1024+719
                assert hashlib.sha256(one.files['./'+big].data).digest()==hashlib.sha256((run/big).read_bytes()).digest()
                print('PASS remote >16 MiB payload verified independently')
            print('PASS file roundtrip, empty file, isolated SFTP, restored tabs on fresh connections')
            extra=one.requests[0].path.encode() if pictures else b''
            assert one.received==b'ae'+extra and two.received==b'bcd'+(b'\x16' if pictures else b''),(bytes(one.received),bytes(two.received))
            print('PASS exact input routing across switch, move and resize')
            print('PTY window sizes',one.sizes,two.sizes)
            assert len(set(two.sizes))>=2,'terminal did not resize'
            assert len(one.commands)==1 and one.commands[0].startswith(b'tmux new-session -A -s codex codex;') and not two.commands
            assert 'DONE' in (run/'results.txt').read_text(encoding='utf-8')
            print('PASS original tabs only 2 SSH authentications, tmux+Codex request captured, second tab shell')
        finally:
            for f in ('results.txt','error.txt'):
                if (run/f).exists():print((run/f).read_text(encoding='utf-8')[:4800])
            if not a.done():print('test classes',[(cls(h),pid(h)) for h in enum() if cls(h) in ('PuTTY','PuTTYHostKeyDialog','#32770')])
finally:
    one.close();two.close();three.close();four.close()
if not pictures and (run/'results.txt').read_text(encoding='utf-8').strip().endswith('DONE'):
    folder=ROOT/'stream/PuTTY-Workstation'
    with App(folder/'PuTTY-Workstation.exe') as app:
        hwnd=wait(lambda:next((x for x in app.windows() if cls(x).startswith('HwndWrapper') and txt(x).startswith('PuTTY Workstation')),None),10,'actual packaged executable')
        ok(api(U,'PostMessageW',I,H,D,L,L)(hwnd,16,0,0))
        wait(app.done,5,'preview exit')
        print('PASS standalone preview startup and close')
