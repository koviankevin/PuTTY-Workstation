from transfer_test import *
from pathlib import Path
import shutil
pictures='--images' in sys.argv
out=ROOT/('qa/build/ui-fixture' if pictures else 'qa/build/ui')
run=ROOT/'qa'/('run-'+nonce)
run.mkdir()
if pictures:
    image=clipboard('png')
    image.save(run/'synthetic.png')
shutil.copy2(out/'PuTTY-Workstation.exe',run/'PuTTY-Workstation.exe')
assert list(run.glob('*.exe'))==[run/'PuTTY-Workstation.exe']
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
if pictures:
    image_pane=b'PW-PANE-1 230 501 %7 '+base64.b64encode('/work/測試 pane'.encode())
    one.preview_answers=[image_pane,image_pane]
pdf=io.BytesIO()
Image.new('RGB',(440,240),(45,105,160)).save(pdf,'PDF',save_all=True,append_images=[Image.new('RGB',(440,240),(52,164,123))])
one.reports={
    'timing.pdf':pdf.getvalue(),
    'notes.md':b'# Build report\n\n## Timing checks\n\n**All tests passed** for `core_top`.\n\n- Setup slack  0.182 ns\n- Hold slack  0.057 ns\n\n> Run on a clean workspace.\n\n~~~sh\nmake verify\n~~~\n\n[Local reference](file:///not-opened)\n',
    'stats.csv':'Module,Status,Slack,Comment\r\ncore_top,OK,0.182,"setup, fast"\r\nio,OK,0.057,"hold ""slow"""\r\n測試,OK,0.1,"two\nlines"\r\n'.encode(),
    'follow.log':b'INFO started\n',
    'report.html':'<h1>測試</h1>\n<script>void 0</script>\n'.encode(),
    'history.log':b''.join(f'記錄 {n:05d}\r\n'.encode() for n in range(20000)),
    'late.log':b''.join(f'line {n:05d}\n'.encode() for n in range(1000)),
    'paging.log':b''.join(f'INFO line {n:05d}\n'.encode() for n in range(20000)),
    'search.log':b''.join((f'INFO item {n:05d}'+
        (' 完成OK' if n in (7,47999) else ' 完成ok 完成OK' if n==24000 else '')+
        ('\r\n' if n!=47999 else '')).encode() for n in range(48000)),
    'wide.log':b'x'*(262144-2)+'中文boundary'.encode()+b'z'*262144+b'END',
    'cancel.log':b'line content\n'*54000+b'last one\n',
    'broken.log':b'\xff\xfe'+b'line\n'*60000,
    'large-search.log':b'a'*12+b' match here\n'+(b'.'*127+b'\n')*73728+b'last MATCH HERE\n',
    'horizontal.txt':b'word '*300+b'\n',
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
                assert engine!=a.p.pid
                proc=ok(api(K,'OpenProcess',H,D,I,D)(0x1000,0,engine))
                try:
                    buf=c.create_unicode_buffer(32768)
                    size=D(len(buf))
                    ok(api(K,'QueryFullProcessImageNameW',I,H,D,H,H)(proc,0,buf,c.byref(size)))
                    assert Path(buf.value).samefile(run/'PuTTY-Workstation.exe')
                finally:
                    api(K,'CloseHandle',I,H)(proc)
                print('PASS independent tab uses the same process image',j)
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
                    wait(lambda:(run/'mouse-start').exists() or a.done(),45,'mouse tests')
                    assert not a.done()
                    stream.sendall(b'\x07\x1b[?1000h\x1b[?1006h')
                    (run/'mouse-on').touch()
                    wait(lambda:(run/'local-done').exists() or a.done(),8,'local override')
                    time.sleep(.1)
                    assert re.fullmatch(br'\x1b\[1;2D\x16\x1b\[<16;(\d+;\d+)M\x1b\[<16;\1m',one.received),bytes(one.received)
                    priority_input=bytes(one.received)
                    print('PASS remote priority delivers Ctrl+left press and release exactly once')
                    (run/'local-ok').touch()
                    wait(lambda:b'\x1b[<64;' in one.received or a.done(),5,'remote wheel')
                    time.sleep(.1)
                    assert one.received.startswith(priority_input) and re.fullmatch(br'\x1b\[<64;\d+;\d+M',one.received[len(priority_input):]),bytes(one.received)
                    mouse_input=bytes(one.received)
                    stream.sendall(b'\x1b[?1000l\x1b[?1006l')
                    (run/'mouse-off').touch()
                    print('PASS raw ^V and exact local/remote SGR mouse routing')
                if j==2:
                    exercise_tunnels()
                    wait(lambda:(run/'wrap.request').exists() or a.done(),15,'wrapped link test')
                    assert not a.done()
                    cols=one.sizes[-1][0]
                    link='https://example.org/'.ljust(2*cols,'x')+'?a=1&b=2#frag'
                    stream.sendall(b'\x1b[?7h\x1b[6;1H'+link.encode()+b'\x1b[K\r\nnot-part-of-url\r\n')
                    (run/'wrap.ready').write_text(link)
                    wait(lambda:(run/'pane.request').exists() or a.done(),10,'split URL test')
                    assert not a.done()
                    width=(cols-1)//2
                    link='https://example.org/'.ljust(2*width,'x')+'?a=1&b=2#frag'
                    for i in range(3):
                        row=link[i*width:(i+1)*width].ljust(width)+'│'+'https://other.org/'
                        stream.sendall(f'\x1b[{6+i};1H{row}\x1b[K'.encode())
                    (run/'pane.ready').write_text(link)
                    wait(lambda:(run/'file.request').exists() or a.done(),10,'split file test')
                    assert not a.done()
                    ref='src/'.ljust(2*width,'x')+'/main.cpp:123:4'
                    for i in range(3):
                        row=ref[i*width:(i+1)*width].ljust(width)+'│'+'other.cpp:42'
                        stream.sendall(f'\x1b[{6+i};1H{row}\x1b[K'.encode())
                    (run/'file.ready').write_text(ref)
                if j==2 and pictures:
                    wait(lambda:len(one.requests) and one.requests[0].done and one.received.endswith(b".png'") or a.done(),90,'docked image')
                    assert len(one.requests)==1 and not two.requests
                    assert not one.preview_answers and one.requests[0].path.startswith('/work/測試 pane/putty-')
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
            wait(lambda:(run/'reopen').exists() or a.done(),24,'reopen check')
            assert not a.done()
            popup=wait(lambda:next((h for h in a.windows() if cls(h)=='#32770' and txt(h)=='PuTTY Workstation'),None),7,'reopen confirmation')
            assert '127.0.0.1' in ' '.join(txt(x) for x in enum(popup))
            ok(api(U,'PostMessageW',I,H,D,L,L)(popup,0x111,6,0))
            extra_sessions=[]
            try:
                for j in (5,6):
                    temp=Fixture(listener=four.sock)
                    if j==6:
                        import base64
                        right=b'230 501 %7 '+base64.b64encode('/work/測試'.encode())
                        temp.folders.add('/work/測試')
                        temp.preview_answers=[b'PW-CWD-1 '+base64.b64encode(b'/work/with space'),
                            b'PW-PANE-1 '+right,b'PW-PANE-1 ambiguous',
                            b'PW-CWD-1 '+base64.b64encode('/work/測試'.encode()),
                            b'PW-PANE-1 '+right.replace(b'%7',b'%8')]
                        temp.drop_answers=[b'PW-CWD-1 '+base64.b64encode(b'/work/with space'),
                            b'PW-PANE-1 unbound',b'PW-DROP-1 0 '+right,b'PW-DROP-1 1 '+right,
                            b'PW-PANE-1 ambiguous',b'PW-CWD-1 '+base64.b64encode(b'/work/other')]
                        temp.folders.add('/large')
                    extra_sessions.append(temp)
                    path=run/('pid'+str(j))
                    wait(lambda:path.is_file() and path.stat().st_size,10,'fresh session PID')
                    engine=int(path.read_text())
                    h=wait(hostdialog,10,'new SSH host key')
                    time.sleep(.15)
                    assert fp in ' '.join(txt(x) for x in enum(h))
                    ok(api(U,'PostMessageW',I,H,D,L,L)(h,0x111,1000,0))
                    assert temp.ready.wait(6)
                    (run/('ready'+str(j))).write_text('ready')
                wait(lambda:(run/'config-pid').exists() or a.done(),32,'workstation full settings')
                if not a.done():
                    engine=int((run/'config-pid').read_text())
                    def full_dialog():
                        return next((x for x in enum() if pid(x)==engine and cls(x)=='PuTTYConfigBox'),None)
                    config=wait(full_dialog,8,'native configuration')
                    wait(lambda:len(enum(config))>=28,what='configuration fields')
                    time.sleep(.3)
                    edits=[x for x in enum(config) if cls(x)=='Edit' and api(U,'GetDlgCtrlID',I,H)(x)!=31001]
                    assert len(edits)==4
                    configured=Fixture()
                    extra_sessions.append(configured)
                    put(edits[0],'fixture@127.0.0.1')
                    put(edits[1],str(configured.port))
                    click(button(config,'Open'))
                    h=wait(hostdialog,10,'configured tab host key')
                    time.sleep(.15)
                    assert fp in ' '.join(txt(x) for x in enum(h))
                    ok(api(U,'PostMessageW',I,H,D,L,L)(h,0x111,1000,0))
                    assert configured.ready.wait(7)
                    (run/'configured').write_text('ready')
                wait(a.done,55,'workspace checks')
                if (run/'error.txt').exists():raise AssertionError((run/'error.txt').read_text(encoding='utf-8')[:500])
                assert extra_sessions[0].pane_queries==0
                assert temp.pane_queries==0 and not temp.preview_answers
                assert not temp.drop_answers and temp.drop_points==[b'100 30 80 15\n']*6
                assert temp.files['/work/測試/pane-second.txt'].data==b'drop fixture'
                dest='/work/測試/mixed 資料夾'
                assert {dest,dest+'/nested',dest+'/nested/empty','/work/測試/mixed-empty'}<=temp.folders
                assert temp.files[dest+'/nested/中文.txt'].data==b'mixed payload'
                assert temp.files[dest+'/.hidden'].done and not temp.files[dest+'/.hidden'].data
                assert temp.files['/work/測試/mixed.txt'].data==b'loose file'
                assert not any(p.startswith('/work/with space/mixed') for p in temp.files)
                print('PASS mixed inactive-pane drop, empty and hidden items, collisions preserve content')
                assert configured.listed==['.'],configured.listed
                print('PASS full PuTTY Open returns to a tab, one SSH login, SFTP home')
                assert '/large' in temp.listed
                assert temp.files['/work/with space/pane-upload.txt'].data==b'pane test'
                assert temp.files['/work/with space/pane-second.txt'].data==b'drop fixture'
                print("PASS no directory tracking, large SFTP listing and upload to selected folder")
                assert all(s.auth==1 and not s.received and not s.commands for s in extra_sessions)
                print('PASS reopen and duplicate, independent SSH without replay')
            finally:
                for temp in extra_sessions:temp.close()
            assert list(run.glob('*.exe'))==[run/'PuTTY-Workstation.exe'] and not list(run.glob('*.dll'))
            assert len({(run/('pid'+str(i))).read_text() for i in range(1,5)})==4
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
            assert not any(f.commands for f in (one,two,three,four))
            for host in (one,two,three,four):
                assert host.pane_queries==0
                assert not any(any(s in q.lower() for s in (b'tmux',b'herdr',b'codex',b'claude',b'ws-agents-v1')) for q in host.queries)
            assert any(b"ws-studio-v1" in q and q.endswith(b" studio") for q in one.queries)
            assert one.refused_search and one.grep_queries[:2]==['match here','nothing here']
            assert one.grep_reads==one.zero_reads and one.grep_reads<1024*1024
            print('PASS remote grep in 9 MiB, SFTP bytes including preview and both hits',one.grep_reads,
                  'zero extra bytes on miss, fallback after exec refusal')
            assert any(q.startswith(b'# pw-health-v1') for q in one.queries)
            assert '/tmp/sample.txt' in one.files and one.files['/tmp/sample.txt'].data.startswith(b'first')
            print("PASS only shell on login, restore and reconnect, no retired queries")
            assert not two.listed and one.listed
            assert list(two.files)==['./relay17.bin']
            assert bytes(two.files['./relay17.bin'].data)==bytes(one.files['./queue17.bin'].data)
            assert len(two.files['./relay17.bin'].data)==1048909
            print('PASS resumed SFTP upload, independent remote-to-remote payload, SHA and download')
            assert '/work/with space' in one.listed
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
            extra=b"'"+one.requests[0].path.encode()+br"' ; printf '\a'" if pictures else b''
            assert './demo-測試' in one.folders
            assert one.received==mouse_input+b'a\x07/tmp/sample.txte' + b'pwd'+extra and two.received==b'\x1b[20~\x1b[Dbcd'+(b'\x16' if pictures else b''),(bytes(one.received),bytes(two.received))
            print('PASS Ctrl+Shift+J stays local, exact input routing across switch, move and resize')
            print('PTY window sizes',one.sizes,two.sizes)
            assert len(set(two.sizes))>=2,'terminal did not resize'
            assert 'DONE' in (run/'results.txt').read_text(encoding='utf-8')
            print('PASS original tabs only 2 SSH authentications, both normal shells')
        finally:
            for f in ('results.txt','error.txt'):
                if (run/f).exists():print((run/f).read_text(encoding='utf-8')[:4800])
            if not a.done():print('test classes',[(cls(h),pid(h)) for h in enum() if cls(h) in ('PuTTY','PuTTYHostKeyDialog','#32770')])
finally:
    listener.close();one.close();two.close();three.close();four.close()
if not pictures and (run/'results.txt').read_text(encoding='utf-8').strip().endswith('DONE'):
    folder=ROOT/'qa/build/release'
    with App(folder/'PuTTY-Workstation.exe') as app:
        hwnd=wait(lambda:next((x for x in app.windows() if cls(x).startswith('HwndWrapper') and txt(x).startswith('PuTTY Workstation')),None),10,'actual packaged executable')
        ok(api(U,'PostMessageW',I,H,D,L,L)(hwnd,16,0,0))
        wait(app.done,5,'release exit')
        print('PASS standalone release startup and close')
