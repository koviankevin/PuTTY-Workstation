"""Use only a random native PuTTY session and SSH fixtures on loopback."""
import shutil
from arrow_test import *
import http.client
from urllib.parse import urlsplit

# Generated FlatBuffer with a single ReLU between two float32 [1,4] tensors.
model=base64.b64decode('GAAAAFRGTDMAAA4AFAAQAAgADAAAAAQADgAAABAAAAAcAAAAOAAAAAMAAAABAAAACAAAAAQABAAEAAAAAQAAABAAAAAMAAwABwAAAAAACAAMAAAAAAAAExMAAAABAAAAFAAAAAAADgAYABQACAAEABAADAAOAAAASAAAAEwAAAAMAAAAHAAAAEgAAAANAAAAUUFfZmxvYXRfcmVsdQAAAAEAAAAQAAAAAAAKAAwAAAAIAAQACgAAAAgAAAAMAAAAAQAAAAEAAAABAAAAAAAAAAIAAAA8AAAABAAAANj///8IAAAAEAAAAAIAAAABAAAABAAAAAoAAABzYW1wbGVfb3V0AAAMAAwABAAAAAAACAAMAAAACAAAABAAAAACAAAAAQAAAAQAAAAJAAAAc2FtcGxlX2luAAAA')
def netron(url):
    u=urlsplit(url)
    assert u.hostname=='127.0.0.1' and u.scheme=='http' and re.fullmatch('/[0-9A-F]{48}/',u.path)
    def denied(path,headers):
        conn=http.client.HTTPConnection('127.0.0.1',u.port,timeout=5)
        try:
            conn.request('GET',path,headers=headers)
            assert conn.getresponse().status==404
        finally:conn.close()
    denied('/model.tflite',{})
    denied(u.path+'model.tflite',{})
    denied(u.path+'model.tflite',{'Sec-Fetch-Site':'cross-site'})
    denied(u.path+'index.html',{'Host':'example.invalid'})
    denied(u.path+'../index.html',{})
    edge=Path(os.environ['ProgramFiles(x86)'])/'Microsoft/Edge/Application/msedge.exe'
    result=subprocess.run([str(edge),'--headless','--disable-gpu','--disable-extensions','--disable-background-networking',
        '--no-first-run','--no-default-browser-check','--no-proxy-server','--user-data-dir='+str(run/'edge'),
        '--virtual-time-budget=12000','--dump-dom',url],capture_output=True,timeout=24)
    dom=result.stdout.decode('utf-8','replace')
    (run/'edge-test.html').write_text(dom,encoding='utf-8')
    assert result.returncode==0 and 'node-item' in dom and 'sample_in' in dom and 'sample_out' in dom and 'relu' in dom.lower(),(result.returncode,len(dom),result.stderr[-240:])
    denied(u.path+'model.tflite',{'Sec-Fetch-Site':'same-origin'})
    print('PASS Netron graph in Edge, one-shot model, token, origin and host checks')

name='QA '+nonce+' %'
raw=name.replace('%','%25').replace(' ','%20')
base=r'Software\SimonTatham\PuTTY\Sessions'
path=base+'\\'+raw
run=ROOT/'qa'/('profiles-'+nonce)
run.mkdir()
exe=run/'PuTTY-Workstation.exe'
shutil.copyfile(ROOT/'qa/build/ui'/exe.name,exe)
(run/'profile-id').write_text(raw)
print('Run',run.name)
for target in [path,path+'-new']:
    try:
        reg.OpenKey(reg.HKEY_CURRENT_USER,target).Close()
        raise AssertionError('synthetic name already exists')
    except FileNotFoundError:pass

class LocalProxy:
    def __init__(self,addr):
        self.sock=socket.socket()
        self.sock.bind(('127.0.0.1',0))
        self.sock.listen(5)
        self.port=self.sock.getsockname()[1]
        self.addr=addr
        self.count=0
        threading.Thread(target=self.run,daemon=True).start()
    @staticmethod
    def pump(source,dest):
        try:
            while True:
                block=source.recv(65536)
                if not block:break
                dest.sendall(block)
        except OSError:pass
        finally:
            try:dest.shutdown(socket.SHUT_WR)
            except OSError:pass
    def run(self):
        while True:
            try:client,_=self.sock.accept()
            except OSError:return
            data=b''
            while not data.endswith(b'\r\n\r\n') and len(data)<8192:
                b=client.recv(1)
                if not b:break
                data+=b
            assert data.startswith(('CONNECT 127.0.0.1:%d '%self.addr[1]).encode())
            other=socket.create_connection(self.addr)
            self.count+=1
            client.sendall(b'HTTP/1.1 200 OK\r\n\r\n')
            for src,dst in [(client,other),(other,client)]:
                threading.Thread(target=self.pump,args=(src,dst),daemon=True).start()

class Routed(Fixture):
    reverse=False
    def check_port_forward_request(self,address,port):
        if port==19099 and address in ('127.0.0.1','localhost'):
            self.reverse=True
            return port
        return False

first=Routed()
proxy=LocalProxy(('127.0.0.1',first.port))
fixtures=[first]
def signal(label):
    f=run/label
    wait(lambda:(f.exists() and f.stat().st_size) or app.done(),12,label)
    if app.done():raise AssertionError('unexpected exit waiting for '+label)
    return f.read_text()
def dialog(process):
    h=wait(lambda:next((x for x in enum() if pid(x)==process and cls(x)=='PuTTYConfigBox'),None),8,'profile editor')
    wait(lambda:len(enum(h))>=28)
    time.sleep(.3)
    edits=[x for x in enum(h) if cls(x)=='Edit' and api(U,'GetDlgCtrlID',I,H)(x)!=31001]
    assert len(edits)==4 and txt(edits[0])=='127.0.0.1' and txt(edits[1])==str(first.port)
    return h,edits
def login(index,process):
    f=fixtures[-1]
    try:h=wait(lambda:next((x for x in enum() if pid(x)==process and cls(x)=='PuTTYHostKeyDialog'),None),6,'host key')
    except AssertionError:
        print('Proxy requests, fixture error and authentication count',proxy.count,f.fail,f.auth)
        raise
    time.sleep(.15)
    assert fp in ' '.join(txt(x) for x in enum(h))
    ok(api(U,'PostMessageW',I,H,D,L,L)(h,0x111,1000,0))
    assert f.ready.wait(6)
    h=wait(lambda:next((x for parent in app.windows() for x in enum(parent) if pid(x)==process and cls(x)=='PuTTY'),None),6,'embedded SSH')
    time.sleep(.3)
    arrow(h,37,75,True)
    wait(lambda:f.received,2,'Shift+Left')
    assert bytes(f.received)==(b'\x1b[1;2D' if index==0 else b'\x1b[D'),bytes(f.received)
    assert f.auth==1 and not f.commands and f.reverse==bool(index)
    (run/('ready'+str(index))).write_text('yes')
    print('PASS',index,'single authentication, Shift+Left',repr(bytes(f.received)),'remote forwarding',f.reverse)
def confirm():
    popup=wait(lambda:next((h for h in app.windows() if cls(h)=='#32770' and txt(h)=='PuTTY Workstation'),None),8,'confirm')
    text=' '.join(txt(x) for x in enum(popup))
    assert name in text and 'fixture@127.0.0.1' in text,text[:130]
    ok(api(U,'PostMessageW',I,H,D,L,L)(popup,0x111,6,0))
def deletion(suffix,yes):
    popup=wait(lambda:next((h for h in app.windows() if cls(h)=='#32770' and txt(h)=='PuTTY Workstation'
        and '刪除' in ' '.join(txt(x) for x in enum(h))),None),14,'delete confirmation')
    body=' '.join(txt(x) for x in enum(popup))
    assert name+suffix in body and 'fixture@127.0.0.1' in body and 'PuTTY' in body
    ok(api(U,'PostMessageW',I,H,D,L,L)(popup,0x111,6 if yes else 7,0))
    wait(lambda:popup not in app.windows(),5,'delete confirmation closed')
try:
    with App(exe,'113',str(first.port)) as app:
        deletion('-new',False)
        deletion('-new',True)
        pid0=int(signal('config'))
        h,edits=dialog(pid0)
        put(edits[2],name)
        click(button(h,'Save'))
        time.sleep(.25)
        click(button(h,'Open'))
        login(0,pid0)
        signal('change')
        with reg.OpenKey(reg.HKEY_CURRENT_USER,path,0,reg.KEY_WRITE) as k:
            for v,n in [('ShiftedArrowKeys',0),('WorkstationPaste',2),('ProxyLocalhost',1),
                        ('ProxyMethod',3),('ProxyPort',proxy.port)]:
                reg.SetValueEx(k,v,0,reg.REG_DWORD,n)
            for v,s in [('ProxyHost','127.0.0.1'),('ProxyPassword','QA_PRIVATE_MARKER'),
                        ('PortForwardings','R127.0.0.1:19099=127.0.0.1:2200')]:
                reg.SetValueEx(k,v,0,reg.REG_SZ,s)
        fixtures.append(Routed(listener=first.sock))
        (run/'changed').write_text('yes')
        login(1,int(signal('pid1')))
        fixtures.append(Routed(listener=first.sock))
        confirm()
        wait(lambda:proxy.count==2,6,'pending reconnect at proxy')
        (run/'interrupt').write_text('yes')
        signal('again')
        fixtures.append(Routed(listener=first.sock))
        (run/'next').write_text('yes')
        confirm()
        login(2,int(signal('pid2')))
        fixtures.append(Routed(listener=first.sock))
        confirm()
        fixtures[-1].reports={'demo.tflite':model}
        fixtures[-1].preview_dir=run
        login(3,int(signal('pid3')))
        assert proxy.count==4
        print('PASS loopback HTTP CONNECT for duplicate, reconnect and restore')
        netron(signal('netron-url'))
        (run/'netron-ok').write_text('yes')
        h,edits=dialog(int(signal('edit')))
        assert txt(edits[2])==name
        click(button(h,'Cancel'))
        deletion('',True)
        wait(app.done,8,'profile test shutdown')
        assert all(b'QA_PRIVATE_MARKER' not in f.read_bytes() for f in run.rglob('*.xml'))
        assert (run/'results.txt').read_text().strip().endswith('DONE')
finally:
    for target in [path,path+'-new']:
        try:reg.DeleteKey(reg.HKEY_CURRENT_USER,target)
        except FileNotFoundError:pass
    for f in fixtures:f.close()
    proxy.sock.close()
    for f in ('results.txt','error.txt'):
        if (run/f).exists():print((run/f).read_text(encoding='utf-8')[-1600:])
