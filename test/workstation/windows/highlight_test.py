"""Inspect pixels drawn by the native test terminal on its own desktop."""
from isolation_test import *
from tempfile import TemporaryDirectory
import shutil

def paint(enabled):
    with TemporaryDirectory(dir=ROOT/'qa') as td:
        exe=Path(td)/CORE.name
        shutil.copyfile(ROOT/'qa/build/ui-fixture'/CORE.name,exe)
        if enabled:
            os.environ['PW_HIGHLIGHT']='1'
            os.environ['PW_MARKS']='TODO,BUILD'
        else:
            os.environ.pop('PW_HIGHLIGHT',None)
            os.environ.pop('PW_MARKS',None)
        f=Fixture()
        try:
            with App(exe,'-ws','127.0.0.1',str(f.port),'fixture','0','0') as app:
                hwnd=connect(app,f)
                # The shell request can be acknowledged before the fixture
                # writes its greeting. Clear only after it is in the stream.
                assert f.greeting.wait(5)
                channel=next(ch for ch in f.t._channels.values() if ch.active)
                def capture(prefix=b''):
                    channel.sendall(prefix+b'\x1b[2J\x1b[H\x1b[?25lERROR\r\nWARNING\r\n127.0.0.1\r\n/src/build.c\r\nTODO\r\n\x1b[32mERROR\x1b[0m\r\nNORMAL')
                    time.sleep(.45)
                    msg(hwnd,0x8000+45)
                    with Image.open(Path(td)/('client-'+str(app.p.pid)+'.bmp')) as bitmap:
                        im=bitmap.convert('RGB')
                    bg=im.getpixel((im.width-1,im.height-1))
                    rows=[]
                    prev=False
                    rgb=im.load()
                    for y in range(im.height):
                        pixels=[rgb[x,y] for x in range(im.width) if rgb[x,y]!=bg]
                        if pixels:
                            if not prev:rows.append([])
                            rows[-1].extend(pixels)
                        prev=bool(pixels)
                    return [max(group,key=lambda rgb:sum((a-b)**2 for a,b in zip(rgb,bg))) for group in rows]
                plain=capture()
                alt=capture(b'\x1b[?1049h')
                print('colors',enabled,plain,alt)
                return plain,alt
        finally:
            f.close()

if __name__=='__main__':
    before,alt_before=paint(False)
    after,alt_after=paint(True)
    assert len(after)==len(before)==7
    assert len(set(after[:5]))==5 and all(x!=y for x,y in zip(after[:5],before[:5]))
    assert before[5:]==after[5:] and alt_before==alt_after
    print('PASS native keyword, IPv4, path and custom ink, remote ANSI and alternate screen preserved')
