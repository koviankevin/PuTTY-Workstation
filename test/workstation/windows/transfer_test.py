"""Native workstation path through a real local SSH-2 connection; no system shell."""
from native import *
import io, socket, threading, base64, random, re, logging
from PIL import Image
import paramiko as p
logging.getLogger('paramiko').setLevel(logging.CRITICAL)
key=p.RSAKey.generate(2048)
fp='SHA256:'+base64.b64encode(hashlib.sha256(key.asbytes()).digest()).decode().rstrip('=')
class Fixture(p.ServerInterface):
    def __init__(self,mode='ok',listener=None):
        self.mode=mode
        self.pane_queries=0;self.preview_answers=[];self.drop_answers=[];self.drop_points=[]
        self.grep_queries=[];self.grep_reads=0;self.refused_search=False
        self.folders=set();self.queries=[];self.files={};self.listed=[];self.requests=[];self.received=bytearray();self.commands=[];self.auth=0
        self.ready=threading.Event();self.greeting=threading.Event()
        self.sock=socket.socket() if listener is None else listener.dup()
        if listener is None:
            self.sock.bind(('127.0.0.1',0))
            self.sock.listen(1)
        self.port=self.sock.getsockname()[1]
        self.sock.settimeout(175)
        self.t=None;self.fail=None
        self.th=threading.Thread(target=self.run,daemon=True)
        self.th.start()
    def run(self):
        try:
            cli,addr=self.sock.accept()
            assert addr[0]=='127.0.0.1'
            self.t=t=p.Transport(cli);t.add_server_key(key)
            t.set_subsystem_handler('sftp',p.SFTPServer,Store)
            t.start_server(server=self)
            shell=t.accept(12)
            assert shell
            self.ready.wait(10)
            shell.send(b'\x1b[1;36mPuTTY Workstation\x1b[0m  /  SSH local test\r\n'
                       b'Connected to 127.0.0.1:'+str(self.port).encode()+b'\r\n'
                       b'\x1b[32mfixture\x1b[0m  ~  $ ')
            self.greeting.set()
            if getattr(self,'pick',False):
                shell.sendall(b'\x1b[5;1Hpreview.png   notes.txt\r\nhttp://localhost:8080/log\r\n')
            while t.is_active():
                b=shell.recv(4096)
                if not b:break
                self.received.extend(b)
        except Exception as e:self.fail=type(e).__name__
    def check_auth_none(self,user):
        self.auth+=1
        return p.AUTH_SUCCESSFUL if user=='fixture' else p.AUTH_FAILED
    def check_channel_request(self,kind,n):
        return p.OPEN_SUCCEEDED if kind=='session' else p.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED
    def check_channel_pty_request(self,c,term,w,h,*args):
        self.sizes=[(w,h)]
        return True
    def check_channel_window_change_request(self,c,w,h,*args):
        self.sizes.append((w,h))
        return True
    def check_channel_shell_request(self,c):self.ready.set();return True
    def check_channel_exec_request(self,c,command):
        if command.startswith(b'# pw-health-v1'):
            src=ROOT/'ssh/ws-health.sh'
            if not src.exists():src=ROOT/'source/ssh/ws-health.sh'
            assert command.decode().rstrip()==src.read_text(encoding='utf-8').rstrip()
            self.queries.append(command)
            def health():
                time.sleep(.06)
                c.sendall(b"PW1\npython3|ok|Python 3.12.3\n")
                c.send_exit_status(0);c.shutdown_write();c.close()
            threading.Thread(target=health,daemon=True).start()
            return True
        if command.startswith(b"python3 -I -c '# ws-"):
            import shlex, json
            parts=shlex.split(command.decode())
            script=parts[3]
            if script.startswith('# ws-pane-v1'):
                src=ROOT/'ssh/ws-pane.py'
                if not src.exists():src=ROOT/'source/ssh/ws-pane.py'
                assert script.rstrip()==src.read_text(encoding='utf-8').rstrip()
                if parts[4:]==['preview']:
                    assert self.preview_answers
                    answer=self.preview_answers.pop(0)
                elif parts[4:]==['drop']:
                    assert self.drop_answers
                    answer=self.drop_answers.pop(0)
                else:
                    self.pane_queries+=1
                    raise AssertionError('unexpected background pane command')
                def pane():
                    if parts[4:]==['drop']:
                        c.settimeout(5)
                        coords=b''
                        while not coords.endswith(b'\n'):
                            chunk=c.recv(32)
                            assert chunk and len(coords)+len(chunk)<=32
                            coords+=chunk
                        self.drop_points.append(coords)
                    time.sleep(.06)
                    c.sendall(answer+b'\n')
                    c.send_exit_status(0);c.shutdown_write();c.close()
                threading.Thread(target=pane,daemon=True).start()
                return True
            name='ws-studio.py'
            src=ROOT/'ssh'/name
            if not src.exists():src=ROOT/'source'/'ssh'/name
            if script.startswith('# ws-studio-v1') and parts[4:]==['studio']:
                expected=src.read_text(encoding='utf-8')
                assert script.rstrip()==expected.rstrip()
                if hasattr(self,'preview_dir') and (self.preview_dir/'refuse.search').exists():
                    (self.preview_dir/'refuse.search').unlink()
                    self.refused_search=True
                    return False
                self.queries.append(command)
                def studio():
                    c.settimeout(8)
                    line=b""
                    while not line.endswith(b"\n"):
                        part=c.recv(32768)
                        assert part and len(line)<=262144
                        line+=part
                    op,*args=json.loads(line)
                    data={}
                    if op=='grep':
                        path,term,size=args
                        self.grep_queries.append(term)
                        raw=self.reports[path.split('/')[-1]]
                        assert len(raw)==int(size)
                        if path=='./reports/large-search.log':
                            def block(start,first,buf):
                                digest=base64.b64encode(hashlib.sha256(buf).digest()).decode()
                                return f'{start},{len(buf)},{first},1,{digest}'
                            if term=='match here':
                                end=raw.rfind(b'last MATCH HERE')
                                data=dict(key='grep-v1',stamp=2,text=block(0,1,raw[:24])+'\n'+block(end,73730,raw[end:]))
                            else:
                                assert term=='nothing here'
                                self.zero_reads=self.grep_reads
                                data=dict(key='grep-v1',stamp=0,text='')
                        elif path=='./reports/search.log':
                            data=dict(key='grep-v1',stamp=1,text='invalid range')
                        else:
                            data=dict(error='unsupported')
                    elif op in ('prefix','unchanged'):
                        dest,empty,token,count=args
                        raw=self.files[dest].data
                        assert not empty and token=="f"*64 and 0<=int(count)<=len(raw)
                        data=dict(stamp=int(count),detail=token,key=hashlib.sha256(raw[:int(count)]).hexdigest())
                    elif op in ('stage','publish'):
                        dest=args[0]
                        name=(dest.rsplit('/',1)[0]+'/'+args[1]) if len(args)>1 else dest
                        if op=='publish':
                            assert name in self.files and dest not in self.files
                            assert int(args[-1])==len(self.files[name].data)
                            self.files[dest]=self.files.pop(name)
                            data=dict(text="saved")
                        elif name in self.files:
                            raw=self.files[name].data
                            data=dict(path=dest,stamp=len(raw),key=hashlib.sha256(raw).hexdigest(),detail="f"*64)
                        else:
                            data=dict(path=dest,stamp=0)
                    elif op=='open':
                        data=dict(path="/work/core.sv",text=base64.b64encode(b'module core(input clk);\n  reg valid;\n  always @(posedge clk) begin\n    valid <= 1;\n  end\nendmodule\n').decode(),key="a"*64)
                    elif op=='preview':
                        assert args[1]=='a'*64 and len(base64.b64decode(args[2]))==106000
                        data=dict(text="@@ -1 +1 @@\n-old\n+new")
                    elif op=='write':
                        data=dict(error="conflict")
                    else:
                        raise AssertionError(op)
                    c.sendall(json.dumps(dict(data,version=1)).encode());c.send_exit_status(0);c.shutdown_write();c.close()
                threading.Thread(target=studio,daemon=True).start()
                return True
            raise AssertionError("unexpected remote command")
        if command.startswith(b'export LC_ALL=C;'):
            self.queries.append(command)
            def answer():
                time.sleep(.08)
                answer=b'cpu 120 50\nram 30 60\ndisk 20 100\ngpu 41\ncpu 220 90\n'
                c.sendall(answer)
                c.send_exit_status(0);c.shutdown_write();c.close()
            threading.Thread(target=answer,daemon=True).start()
            return True
        self.commands.append(command);self.ready.set();return True
    def check_channel_subsystem_request(self,c,name):
        if self.mode=='nosftp':return False
        return super().check_channel_subsystem_request(c,name)
    def close(self):
        if self.t:self.t.close()
        self.sock.close()
class File(p.SFTPHandle):
    def __init__(self,path,owner):
        super().__init__()
        self.data=bytearray();self.path=path;self.owner=owner;self.done=False
    def write(self,off,block):
        if self.owner.mode=='writefail':return p.SFTP_FAILURE
        assert len(self.data)==off
        self.data.extend(block);return p.SFTP_OK
    def read(self,off,size):
        if self.path=='./relay17.bin':
            assert off>=61532, "a verified prefix must not be downloaded again"
        if self.path=='./retry16.bin' and off>=262144 and not getattr(self.owner,'broken16',False):
            self.owner.broken16=True
            return p.SFTP_FAILURE
        if self.path=='./reports/large-search.log':
            self.owner.grep_reads+=len(self.data[off:off+size])
        if self.path=='./reports/cancel.log' and off==0:
            folder=self.owner.preview_dir
            for n in (1,2):
                if not (folder/f'search{n}.started').exists():
                    (folder/f'search{n}.started').touch()
                    wait(lambda:(folder/f'search{n}.finish').exists(),5,'release paused search')
                    break
        if self.path=='./reports/build.log':
            self.owner.sparse_reads.append(off)
            assert off>=5*1024**3-262144
            data=b'INFO ready 0123\n'*16384
            return data[off-(5*1024**3-len(data)):off-(5*1024**3-len(data))+size]
        if self.path=='./offset64':
            assert off in (2**32+123,2**32+127)
            return b'test' if off==2**32+123 else b''
        if self.path=='./interrupted' and off>=262144:return p.SFTP_FAILURE
        return bytes(self.data[off:off+size])
    def close(self):self.done=True
class Store(p.SFTPServerInterface):
    def __init__(self,server,*a):super().__init__(server);self.owner=server
    def mkdir(self,path,attrs):
        if not path.startswith(('./demo','/work/測試/mixed')) or path in self.owner.folders:return p.SFTP_FAILURE
        assert attrs.st_mode==0o700
        self.owner.folders.add(path);return p.SFTP_OK
    def remove(self,path):
        assert re.fullmatch('/(?:tmp|images)/putty-[a-f0-9]{32}\\.png',path)
        if path not in self.owner.files:return p.SFTP_NO_SUCH_FILE
        del self.owner.files[path];return p.SFTP_OK
    def list_folder(self,path):
        self.owner.listed.append(path)
        if path=="/work/with space":path="."
        if path not in ('.','./reports') and path not in self.owner.folders:return p.SFTP_PERMISSION_DENIED
        values=[]
        def entry(name,mode,size):
            a=p.SFTPAttributes();a.filename=name;a.st_mode=mode;a.st_size=size
            a.st_uid=500;a.st_gid=500;a.st_atime=a.st_mtime=1660000000
            a.attr={'info':'qa'};values.append(a)
        if path=='/large':
            for i in range(4500):entry('file%04d.txt'%i,0o100644,i)
        if path=='/work/測試':entry('model_test.tflite',0o100600,8)
        if path=='.':
            entry('reports',0o40755,0)
            entry('readme.txt',0o100600,1024)
            entry('資料分析.csv',0o100600,3911)
            entry('..',0o40755,0)
            entry('bad/name',0o100600,0)
            entry('invisible\u202efile',0o100600,0)
        if path=='./reports' and hasattr(self.owner,'reports'):
            if (self.owner.preview_dir/'replace.search').exists():
                old=self.owner.reports['search.log']
                self.owner.reports['search.log']=old.replace(b'INFO item',b'NEXT item')
            if (self.owner.preview_dir/'slow.now').exists() and not (self.owner.preview_dir/'poll.started').exists():
                (self.owner.preview_dir/'poll.started').touch()
                wait(lambda:(self.owner.preview_dir/'poll.finish').exists(),5,'resume delayed poll')
                self.owner.reports['late.log']+=b'newest\n'
            if (self.owner.preview_dir/'burst.now').exists() and not getattr(self.owner,'burst',False):
                assert (self.owner.preview_dir/'resume.now').exists(), 'unexpected poll while paused'
                self.owner.burst=True
                self.owner.reports['history.log']+=b''.join(f'記錄 {n:05d}\r\n'.encode() for n in range(20000,20800))
            if (self.owner.preview_dir/'replace.now').exists():
                self.owner.reports['history.log']=b'new contents\n'*24000
            if (self.owner.preview_dir/'append.now').exists():self.owner.reports['follow.log']=b'INFO started\nPASS appended\n'
            if (self.owner.preview_dir/'rotate.now').exists():self.owner.reports['follow.log']=b'INFO rotated\n'
            for name,data in self.owner.reports.items():entry(name,0o100600,len(data))
            entry('build.log',0o100600,5*1024**3)
            entry('link.py',0o120777,0)
        for n in self.owner.folders:
            if n.rsplit('/',1)[0]==path:entry(n.rsplit('/',1)[-1],0o40700,0)
        for n,f in self.owner.files.items():
            if n.rsplit('/',1)[0]==path:entry(n.rsplit('/',1)[-1],0o100600,len(f.data))
        return values
    def open(self,path,flags,attr):
        if path=='/work/測試/model_test.tflite':
            assert not flags&os.O_WRONLY
            f=File(path,self.owner);f.data=b'\x08\0\0\0TFL3';return f
        if path=="/work/with space/preview.png":path="./preview.png"
        if path.startswith('./reports/') and hasattr(self.owner,'reports'):
            assert not flags&os.O_WRONLY
            assert path!='./reports/link.py'
            f=File(path,self.owner)
            if path!='./reports/build.log':f.data=self.owner.reports[path.split('/')[-1]]
            return f
        if path.startswith(('./','/work/測試/mixed')) or path in ('/tmp/sample.txt','/work/with space/pane-upload.txt','/work/with space/pane-second.txt','/work/測試/pane-second.txt'):
            if flags&os.O_WRONLY:
                if re.fullmatch(r'\./\.pw-[0-9a-f]{32}\.part',path) and not flags&os.O_CREAT:
                    assert path in self.owner.files
                    f=self.owner.files[path];f.done=False;return f
                assert attr.st_mode==0o600 and flags&os.O_EXCL and flags&os.O_CREAT
                if path in self.owner.files:return p.SFTP_PERMISSION_DENIED
                f=File(path,self.owner);self.owner.files[path]=f;return f
            if path=='./offset64':return File(path,self.owner)
            if path=='./interrupted':
                f=File(path,self.owner);f.data=bytes(524288);return f
            if path in self.owner.files:
                f=File(path,self.owner);f.data=self.owner.files[path].data;return f
            return p.SFTP_NO_SUCH_FILE
        assert re.fullmatch('/(?:tmp|images|work/測試 pane)/putty-[0-9a-f]{32}\\.png',path)
        assert attr.st_mode==0o600 and flags&os.O_EXCL and flags&os.O_CREAT and flags&os.O_WRONLY
        f=File(path,self.owner);self.owner.requests.append(f);self.owner.files[path]=f
        return p.SFTP_PERMISSION_DENIED if self.owner.mode=='refuse' else f
fixture=ROOT/'qa/build/ui-fixture/PuTTY-Workstation.exe'
def clipboard(fmt):
    global kind
    kind={'png':1,'dib':2,'text':0}[fmt]
    image=Image.frombytes('RGB',(483,257),random.Random(803).randbytes(483*257*3))
    if kind:image.save(fixture.with_name('synthetic.'+('png' if kind==1 else 'bmp')))
    return image
def paste(app,h,repeat=False):
    private()
    assert pid(h)==app.p.pid and cls(h)=='PuTTY'
    if shared or sys.argv[1:]==['--private-clipboard']:assert not repeat
    elif kind:ok(api(U,'SetPropW',I,H,S,H)(h,'WS_TEST_FORMAT',kind))
    else:api(U,'RemovePropW',H,H,S)(h,'WS_TEST_FORMAT')
    cur=K.GetCurrentThreadId()
    target=api(U,'GetWindowThreadProcessId',D,H,H)(h,None)
    attach=api(U,'AttachThreadInput',I,D,D,I)
    ok(attach(cur,target,1))
    try:
        st=(c.c_ubyte*256)();st[0x11]=st[0xa2]=st[0x56]=128
        ok(api(U,'SetKeyboardState',I,H)(st))
        ok(api(U,'PostMessageW',I,H,D,L,L)(h,0x100,86,0x2f0001|(0x40000000 if repeat else 0)))
        time.sleep(.23)
    finally:
        U.SetKeyboardState((c.c_ubyte*256)())
        ok(attach(cur,target,0))
def prompt(a):
    return next((x for x in a.windows() if cls(x)=='#32770' and 'Image upload' in txt(x)),None)
def answer(a,code):
    h=wait(lambda:prompt(a),5,'image prompt')
    time.sleep(.15)
    if code==1:
        buttons=[x for x in enum(h) if cls(x)=='Button']
        assert len(buttons)==1
        code=api(U,'GetDlgCtrlID',I,H)(buttons[0])
        print('warning', [txt(t)[:105] for t in enum(h) if cls(t)=='Static' and txt(t)])
    wait(lambda:api(U,'GetDlgItem',H,H,I)(h,code),2,'prompt button')
    time.sleep(.08)
    msg(h,0x111,code,0)
    wait(lambda:h not in a.windows())
def exercise(exe,mode):
    f=Fixture(mode)
    try:
        options=[]
        log=exe.with_name('qa-'+nonce+'-'+mode+'.log')
        if mode in ['sshlog','sshrawlog']:options=['-'+mode,str(log)]
        with App(exe,*options,'-ssh','-P',str(f.port),'-hostkey',fp,'fixture@127.0.0.1') as a:
            try:
                h=a.window('PuTTY',15)
                assert f.ready.wait(10),'no shell'
                time.sleep(.35)
                pic=clipboard('png');paste(a,h)
                dlg=wait(lambda:prompt(a),4,'first upload prompt')
                summary=' '.join(txt(x) for x in enum(dlg) if cls(x)=='Static')
                if options:
                    assert 'logging' in summary and log.exists()
                    answer(a,1)
                    assert not f.received and not f.requests
                    print('PASS',mode,'blocked before transfer')
                    return
                assert '127.0.0.1' in summary and str(f.port) in summary and not f.requests
                answer(a,7);time.sleep(.3)
                assert not f.requests and not f.received
                print('PASS decline / destination confirmation',mode)
                paste(a,h);answer(a,6)
                if mode=='ok':
                    def check_image(i,expected):
                        wait(lambda:len(f.requests)>i and f.requests[i].done and f.received.endswith(f.requests[i].path.encode()),8,'transfer completion')
                        got=Image.open(io.BytesIO(f.requests[i].data));got.load()
                        assert got.size==expected.size and got.convert('RGB').tobytes()==expected.tobytes()
                        assert f.received==b''.join(x.path.encode() for x in f.requests)
                        assert len({x.path for x in f.requests})==i+1 and f.auth==1
                        print('PASS',i+1,'image',got.size,len(f.requests[i].data),'bytes; exact pixels / path only / same SSH')
                    check_image(0,pic)
                    pic=clipboard('dib');paste(a,h)
                    check_image(1,pic)
                    paste(a,h,True);time.sleep(.2)
                    assert len(f.requests)==2
                    print('PASS bitmap, single prompt, repeat ignored')
                else:
                    answer(a,1)
                    assert not f.received and len(f.requests)==int(mode!='nosftp')
                    print('PASS no paste on',mode)
                clipboard('text');paste(a,h)
                wait(lambda:f.received.endswith(b'\x16'),3,'plain Ctrl+V')
                assert f.received.count(b'\x16')==1
                print('PASS terminal Ctrl+V unchanged')
            except Exception:
                print('diagnostics',[(cls(x),txt(x)[:50]) for x in a.windows() if cls(x) in ['PuTTY','#32770','PuTTYConfigBox']],f.auth,len(f.requests),len(f.received),f.fail)
                raise
    finally:
        f.close()
        if log.is_file():log.unlink()
if __name__=='__main__':
    for m in ['sshlog','sshrawlog','ok','nosftp','refuse','writefail']:exercise(fixture,m)
