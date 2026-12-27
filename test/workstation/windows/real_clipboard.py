"""Explicit local test. Never persist prior clipboard contents or send them to a server."""
from transfer_test import *
from contextlib import contextmanager
isolated = sys.argv[1:] == ['--private-clipboard']
assert shared or (isolated and not shared and station.lower()!='winsta0')
report=ROOT/'qa'/('private17-result.txt' if isolated else 'clipboard-result.txt')
report.write_text('START\n')
def record(line):
    print(line,flush=True)
    with report.open('a',encoding='ascii') as log:log.write(line+'\n')
register=api(U,'RegisterClipboardFormatW',D,S)
sequence=api(U,'GetClipboardSequenceNumber',D)
owner=api(U,'GetClipboardOwner',H)
read=api(U,'GetClipboardData',H,D)
write=api(U,'SetClipboardData',H,D,H)
alloc=api(K,'GlobalAlloc',H,D,c.c_size_t)
size=api(K,'GlobalSize',c.c_size_t,H)
lock=api(K,'GlobalLock',H,H)
unlock=api(K,'GlobalUnlock',I,H)
free=api(K,'GlobalFree',H,H)
enumfmt=api(U,'EnumClipboardFormats',D,D)
window=ok(api(U,'CreateWindowExW',H,D,S,S,D,I,I,I,I,H,H,H,H)(0,'STATIC','Temporary image',0,0,0,1,1,None,None,None,None))
png=ok(register('PNG'))
privacy=[ok(register(s)) for s in ['ExcludeClipboardContentFromMonitorProcessing','CanIncludeInClipboardHistory','CanUploadToCloudClipboard']]
safe={1,7,13,16,8,17,png,*privacy,register('HTML Format'),register('Rich Text Format'),register('UnicodeText'),register('text/html'),register('text/plain'),register('UTF8_STRING'),register('Chromium Web Custom MIME Data Format')}
@contextmanager
def opened():
    attempt=api(U,'OpenClipboard',I,H)
    for _ in range(100):
        if attempt(window):break
        time.sleep(.025)
    else:raise c.WinError(c.get_last_error())
    try:yield
    finally:ok(U.CloseClipboard())
def snapshot():
    formats=[]
    fmt=0
    while True:
        c.set_last_error(0)
        fmt=enumfmt(fmt)
        if not fmt:
            if c.get_last_error():raise c.WinError(c.get_last_error())
            break
        formats.append(fmt)
    if 2 in formats and 8 in formats:formats.remove(2) # Win32 regenerates CF_BITMAP from DIB
    if not set(formats)<=safe:raise ValueError('unsupported format')
    saved={}
    total=0
    for f in formats:
        h=ok(read(f));n=ok(size(h));total+=n
        if total>32*1024*1024:raise ValueError('oversize')
        pos=ok(lock(h))
        try:saved[f]=c.string_at(pos,n)
        finally:unlock(h)
    return saved
def reserve(data):
    h=ok(alloc(0x42,len(data)))
    p=ok(lock(h))
    try:c.memmove(p,data,len(data))
    finally:unlock(h)
    return h
def publish(items):
    for f,h in list(items.items()):
        ok(write(f,h));del items[f]
@contextmanager
def temporary(picture,fmt):
    stream=io.BytesIO()
    picture.save(stream,format='PNG' if fmt==png else 'BMP')
    raw=stream.getvalue()[(0 if fmt==png else 14):]
    restore={};sample={};changed=False;seq=None
    try:
        with opened():
            original=snapshot()
            for f,v in original.items():restore[f]=reserve(v)
            for f in privacy:sample[f]=reserve(bytes(4))
            sample[fmt]=reserve(raw)
            ok(U.EmptyClipboard());changed=True
            try:publish(sample)
            finally:seq=sequence()
        if isolated and fmt==8:
            # Windows synthesizes CF_BITMAP after the publishing handle is
            # closed. Verify ownership and the test DIB before measuring.
            with opened():
                assert owner()==window and snapshot()[8].startswith(raw)
                ok(read(2))
            seq=sequence()
        yield
    finally:
        try:
            if changed:
                with opened():
                    if owner()!=window or sequence()!=seq:
                        record('External clipboard update detected. Preserved the new clipboard.')
                        raise RuntimeError('concurrent clipboard update')
                    ok(U.EmptyClipboard());publish(restore)
                    after=snapshot()
                    assert all(k in after and after[k].startswith(v) for k,v in original.items())
                    assert bool(after)==bool(original)
                    record('PASS clipboard restored and verified')
        finally:
            for h in list(restore.values())+list(sample.values()):free(h)
def main():
    exe=ROOT/'qa/build/putty.exe'
    raw=exe.read_bytes()
    assert 'WS_TEST_FORMAT'.encode('utf-16le') not in raw
    record('Production Windows core SHA256 '+hashlib.sha256(raw).hexdigest())
    with opened():snapshot()
    server=Fixture()
    try:
        with App(exe,'-ws','127.0.0.1',str(server.port),'fixture','1','0') as app:
            h=app.window('PuTTY',12)
            host=app.window('PuTTYHostKeyDialog',10)
            time.sleep(.15)
            desc=' '.join(txt(x) for x in enum(host))
            assert fp in desc and '127.0.0.1' in desc
            ok(api(U,'PostMessageW',I,H,D,L,L)(host,0x111,1000,0))
            assert server.ready.wait(8)
            time.sleep(.3)
            for i,fmt in enumerate([png,8]):
                image=Image.frombytes('RGB',(483,257),random.Random(901+i).randbytes(483*257*3))
                with temporary(image,fmt):
                    paste(app,h)
                    if not i:
                        dlg=wait(lambda:prompt(app),4,'consent')
                        assert '127.0.0.1' in ' '.join(txt(x) for x in enum(dlg)) and not server.requests
                        answer(app,6)
                    wait(lambda:len(server.requests)>i and server.requests[i].done and server.received.endswith(server.requests[i].path.encode()),8,'transfer')
                got=Image.open(io.BytesIO(server.requests[i].data))
                assert got.size==image.size and got.convert('RGB').tobytes()==image.tobytes()
                assert server.received==b''.join(f.path.encode() for f in server.requests)
                assert server.auth==1 and not server.commands and len(server.requests)==i+1
                record('PASS real Ctrl+V '+('PNG' if i==0 else 'DIB to bitmap')+' 483x257 pixels exact, same SSH, path only')
    finally:server.close()
try:
    main()
    record('DONE')
except ValueError:
    record('STOP unsupported clipboard. Nothing replaced. Retry with plain text or empty clipboard.')
    raise
except Exception as exc:
    record('STOP '+type(exc).__name__+' '+str(getattr(exc,'winerror','')))
    raise
