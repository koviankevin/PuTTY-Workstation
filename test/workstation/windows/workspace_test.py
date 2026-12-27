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
class TunnelFixture(Fixture):
    def check_channel_direct_tcpip_request(self,chanid,origin,destination):
        if destination!=('127.0.0.1',18443):return p.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED
        self.forward_id=chanid
        return p.OPEN_SUCCEEDED
    def check_port_forward_request(self,address,port):
        if (address,port)==('127.0.0.1',19093):
            wait(lambda:(run/'cancel-sent').exists(),7,'cancel before acknowledgement')
            return port
        if (address,port)!=('127.0.0.1',19091):return False
        self.reverse=True
        return port
    def cancel_port_forward_request(self,address,port):
        if (address,port)==('127.0.0.1',19093):
            self.cancelled=True
            return
        assert (address,port)==('127.0.0.1',19091)
        self.reverse=False
one,two,three,four=TunnelFixture(),Fixture(),Fixture(),Fixture()
one.pick=True
two.label=b'analysis'
two.agent=True
pdf=io.BytesIO()
Image.new('RGB',(440,240),(45,105,160)).save(pdf,'PDF',save_all=True,append_images=[Image.new('RGB',(440,240),(52,164,123))])
one.reports={
    'timing.pdf':pdf.getvalue(),
    'notes.md':b'# Build report\n\n## Timing checks\n\n**All tests passed** for `core_top`.\n\n- Setup slack  0.182 ns\n- Hold slack  0.057 ns\n\n> Run on a clean workspace.\n\n~~~sh\nmake verify\n~~~\n\n[Local reference](file:///not-opened)\n',
    'stats.csv':'Module,Status,Slack,Comment\r\ncore_top,OK,0.182,"setup, fast"\r\nio,OK,0.057,"hold ""slow"""\r\n測試,OK,0.1,"two\nlines"\r\n'.encode(),
    'follow.log':b'INFO started\n',
    'paging.log':b''.join(f'INFO line {n:05d}\n'.encode() for n in range(20000)),
    'core.sv':b'// Four-stage pipeline\nmodule core_top (\n    input  logic clk,\n    input  logic reset_n,\n    input  logic [7:0] data_in,\n    output logic [7:0] data_out\n);\n    always_ff @(posedge clk) begin\n        if (!reset_n)\n            data_out <= 0;\n        else\n            data_out <= data_in;\n    end\nendmodule\n',
    'unicode.txt':('漢'*90000).encode(),
    'bad.txt':b'\xff\xfe',
    'broken.pdf':b'not a pdf',
}
for img,color in [('alpha.png','blue'),('beta.png','green')]:
    data=io.BytesIO()
    Image.new('RGB',(90,60),color).save(data,'PNG')
    one.reports[img]=data.getvalue()
one.sparse_reads=[]
one.preview_dir=run
listener=socket.socket()
listener.bind(('127.0.0.1',0));listener.listen(1);listener.settimeout(4)
with socket.socket() as candidate:
    candidate.bind(('127.0.0.1',0));port=candidate.getsockname()[1]
(run/'ports').write_text(str(port)+'\n'+str(listener.getsockname()[1]))
for ext in ['png','bmp','gif','jpg','JPEG']:
    Image.new('RGB',(267,194),(35,96,128)).save(run/('preview.'+ext))
(run/'broken.png').write_bytes(b'Not an image')
def exercise_tunnels():
    wait(lambda:(run/'listening').exists() or a.done(),110,'live listeners')
    assert not a.done() and one.reverse and one.cancelled
    with socket.create_connection(('127.0.0.1',port),timeout=4) as sock:
        wait(lambda:hasattr(one,'forward_id'),4,'direct-tcpip')
        ch=wait(lambda:one.t._channels.get(one.forward_id))
        ch.settimeout(4)
        sock.sendall(b'phone1')
        assert ch.recv(6)==b'phone1'
        ch.sendall(b'reply1')
        assert sock.recv(6)==b'reply1'
        ch.close()
    remote=one.t.open_forwarded_tcpip_channel(('127.0.0.1',50200),('127.0.0.1',19091))
    remote.settimeout(4)
    with listener.accept()[0] as conn:
        conn.settimeout(4)
        remote.sendall(b'phone2')
        assert conn.recv(6)==b'phone2'
        conn.sendall(b'reply2')
        assert remote.recv(6)==b'reply2'
    remote.close()
    (run/'sent').write_text('ok')
    wait(lambda:not one.reverse,6,'cancel remote listener')
    with socket.socket() as test:
        test.settimeout(.5)
        assert test.connect_ex(('127.0.0.1',port))!=0
    print('PASS direct and forwarded TCP channels, payloads in both directions and close')
try:
    with App(run/'PuTTY-Workstation.exe',str(one.port),str(two.port),str(three.port),str(four.port)) as a:
        try:
            for j,srv in enumerate([one,two,three,four],1):
                pidfile=run/('pid'+str(j))
                wait(lambda:pidfile.exists() and pidfile.stat().st_size or a.done(),145,'test first tab')
                assert not a.done()
                engine=int(pidfile.read_text(encoding='utf-8'))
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
                if j==1:
                    wait(lambda:(run/'recording').exists() or a.done(),35,'start recording')
                    assert not a.done()
                    stream=next(x for x in one.t._channels.values() if x.active)
                    stream.sendall(b'\x1b]7;file:///work/with%20space\x07\x1b]777;PW+C\x07sample\r\n\x1b]777;PW+D;2;31;bWFrZSB0ZXN0\x07')
                    (run/'recorded').write_text('yes')
                if j==2:exercise_tunnels()
                if j==2 and pictures:
                    wait(lambda:len(one.requests) and one.requests[0].done and one.received.endswith(b'.png') or a.done(),60,'docked image')
                    assert len(one.requests)==1 and not two.requests
                    result=Image.open(io.BytesIO(one.requests[0].data))
                    assert result.convert('RGB').tobytes()==image.tobytes()
                    print('PASS active tab pixel-perfect upload, other tab disabled')
                    (run/'pictures-ok').write_text('ok')
                    def dialog(process, title):
                        return next((h for h in enum() if pid(h)==process and cls(h)=='#32770' and txt(h)==title),None)
                    first_pid=int((run/'pid1').read_text())
                    popup=wait(lambda:dialog(first_pid,'PuTTY | Confirm paste'),8,'line break prompt')
                    ok(api(U,'PostMessageW',I,H,D,L,L)(popup,0x111,7,0))
                    wait(lambda:not dialog(first_pid,'PuTTY | Confirm paste'))
                    (run/'multiline-ok').write_text('ok')
                    popup=wait(lambda:next((h for h in a.windows() if cls(h)=='#32770' and txt(h)=='PuTTY Workstation'),None),8,'bell preview')
                    ok(api(U,'PostMessageW',I,H,D,L,L)(popup,0x111,6,0))
            if not pictures:
                wait(lambda:(run/'disconnect').exists() or a.done(),10,'retry test')
                assert not a.done()
                four.t.close()
                four.th.join(2)
                four.ready.clear()
                four.th=threading.Thread(target=four.run,daemon=True);four.th.start()
                h=wait(hostdialog,12,'retry host key dialog')
                time.sleep(.12)
                assert fp in ' '.join(txt(x) for x in enum(h))
                ok(api(U,'PostMessageW',I,H,D,L,L)(h,0x111,1000,0))
                assert four.ready.wait(5)
                (run/'connected-again').write_text('ok')
            wait(a.done,22,'workspace checks')
            assert one.auth==two.auth==three.auth==1 and four.auth==(1 if pictures else 2)
            if pictures:
                assert len(three.requests)==1 and three.requests[0].done
                assert three.requests[0].path.startswith('/images/putty-') and three.requests[0].path not in three.files
                assert Image.open(io.BytesIO(three.requests[0].data)).convert('RGB').tobytes()==image.tobytes()
                assert three.received==b'f'+three.requests[0].path.encode()
                assert len(one.files)>0 and one.requests[0].path in one.files
                print('PASS preview PNG exact pixels, path only, expiry only removed preview image')
            else:assert three.received==b'f'
            assert four.received==(b'g' if pictures else b'gh')
            assert len(four.commands)==(1 if pictures else 2)
            assert all(b'tmux attach-session -t \'$7\'' in c and b'$7.1700000000' in c for c in four.commands)
            assert len(three.commands)==1 and three.commands[0].startswith(b'claude; ' if pictures else b'tmux new-session -A -s claude claude; ')
            if pictures:assert b"select-pane -t '$7:@2.%2'" in four.commands[0]
            assert any(b"ws-agents-v1" in q for q in one.queries) and any(b"ws-diff-v1" in q for q in one.queries)
            assert any(b"ws-agents-v1" in q for q in two.queries)
            assert any(b"ws-studio-v1" in q and q.endswith(b" studio") for q in one.queries)
            assert any(q.startswith(b'# pw-health-v1') for q in one.queries)
            assert '/tmp/sample.txt' in one.files and one.files['/tmp/sample.txt'].data.startswith(b'first')
            print("PASS embedded AI and Git queries match checked-in Python and path argument")
            assert any(b"select-pane -t '$7:@2.%2'" in q for q in one.queries)
            assert any(b"capture-pane -p -t '$8:@4.%3'" in q for q in one.queries)
            assert not any(b"capture-pane -p -t '$9:@5.%4'" in q for q in one.queries)
            assert not any(b"send-keys" in q for q in one.queries+two.queries)
            print("PASS exact inactive pane snapshot and focus, Claude launch, no injected keys")
            assert not two.listed and one.listed
            assert list(two.files)==['./relay17.bin']
            assert bytes(two.files['./relay17.bin'].data)==bytes(one.files['./queue17.bin'].data)
            assert len(two.files['./relay17.bin'].data)==1048909
            print('PASS resumed SFTP upload, independent remote-to-remote payload, SHA and download')
            assert any(q.startswith(b'tmux list-sessions ') for q in two.queries)
            assert any(q.startswith(b'tmux list-panes ') for q in one.queries)
            assert any(b"tmux capture-pane -p -t '$7:'" in q for q in one.queries)
            assert '/work/demo' in one.listed
            assert one.sparse_reads and min(one.sparse_reads)>=5*1024**3-262144
            assert len(one.sparse_reads)<=10,one.sparse_reads
            print('PASS 5 GiB virtual log only read the last SFTP frame')
            assert one.files['./demo/nested/檔案.txt'].data==b'workspace' and './demo/empty' in one.folders
            assert one.files['./demo/nested/third.bin'].data==bytes(123)
            print('PASS real SSH query channels and recursive folder contents')
            assert bytes(one.files['./往返.bin'].data)==bytes((i%251 for i in range(180123)))
            assert one.files['./empty'].done and not one.files['./empty'].data
            if not pictures:
                big='測試 20MiB.bin'
                assert len(one.files['./'+big].data)==20*1024*1024+719
                assert hashlib.sha256(one.files['./'+big].data).digest()==hashlib.sha256((run/big).read_bytes()).digest()
                print('PASS remote >16 MiB payload verified independently')
            print('PASS file roundtrip, empty file, isolated SFTP, restored tabs on fresh connections')
            extra=one.requests[0].path.encode()+br" ; printf '\a'" if pictures else b''
            assert './demo-測試' in one.folders
            assert one.received==b'\x1b[1;2Da/tmp/sample.txte' + b'pwd'+extra and two.received==b'\x1b[20~\x1b[Dbcd'+(b'\x16' if pictures else b''),(bytes(one.received),bytes(two.received))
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
    listener.close();one.close();two.close();three.close();four.close()
if not pictures and (run/'results.txt').read_text(encoding='utf-8').strip().endswith('DONE'):
    folder=ROOT/'stable/PuTTY-Workstation'
    with App(folder/'PuTTY-Workstation.exe') as app:
        hwnd=wait(lambda:next((x for x in app.windows() if cls(x).startswith('HwndWrapper') and txt(x).startswith('PuTTY Workstation')),None),10,'actual packaged executable')
        ok(api(U,'PostMessageW',I,H,D,L,L)(hwnd,16,0,0))
        wait(app.done,5,'release exit')
        print('PASS standalone release startup and close')
