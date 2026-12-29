"""Measure the whole title area of a connected release window, including its child HWND."""
from isolation_test import *
from tempfile import TemporaryDirectory

style=api(U,'GetWindowLongW',c.c_long,H,I)
parent=api(U,'GetParent',H,H)
post=api(U,'PostMessageW',I,H,D,L,L)
show=api(U,'ShowWindowAsync',I,H,I)
def rect(hwnd):
    r=wt.RECT()
    ok(api(U,'GetWindowRect',I,H,c.POINTER(wt.RECT))(hwnd,c.byref(r)))
    return r
def origin(hwnd):
    point=wt.POINT()
    ok(api(U,'ClientToScreen',I,H,c.POINTER(wt.POINT))(hwnd,c.byref(point)))
    return point

def inspect(outer,child,label,rail):
    time.sleep(.33)
    assert cls(child)=='PuTTY' and pid(child)!=pid(outer)
    frame=rect(child)
    top=origin(child).y
    inset=top-frame.top
    flags=style(child,-16)&0xffffffff
    outer_caption=origin(outer).y-rect(outer).top
    total=top-rect(outer).top
    dpi=api(U,'GetDpiForWindow',D,H)(outer)
    print(label,'window title',outer_caption,'embedded title',inset,
          'total to terminal',total,'style',hex(flags),'dpi',dpi)
    assert flags&0x40000000 and not flags&0x00cf0000 and inset==0
    assert frame.left==origin(parent(child)).x and frame.top==origin(parent(child)).y
    if rail:
        assert 36<=total*96/dpi<=57
    else:
        assert total==outer_caption and total>0

def dialog_with(windows,kind,expected):
    # The private desktop can report dialogs as invisible. Controls may be
    # recreated during layout, so match the finished prompt on every poll.
    def find():
        for hwnd in windows():
            if cls(hwnd)!=kind:continue
            try:
                if expected in ' '.join(txt(i) for i in enum(hwnd)):
                    return hwnd
            except OSError as e:
                if e.winerror!=1400:raise
    return wait(find,10,kind)

def connected(exe,exercise=None):
    f=Fixture()
    try:
        with TemporaryDirectory(dir=ROOT/'qa') as temp:
            folder=Path(temp)
            shutil.copyfile(exe,folder/CORE.name)
            (folder/'portable.flag').touch()
            data=folder/'Data'
            data.mkdir()
            (data/'desktop.xml').write_text('<DesktopOptions><Resume>true</Resume></DesktopOptions>')
            (data/'workspace.xml').write_text(f"""<ArrayOfWindowLayout><WindowLayout><Tabs><Site>
<Name>Caption QA</Name><Host>127.0.0.1</Host><User>fixture</User><Port>{f.port}</Port>
</Site></Tabs><Second>-1</Second><Width>1050</Width><Height>650</Height>
<Ratio>0.5</Ratio><Rail>false</Rail></WindowLayout></ArrayOfWindowLayout>""")
            with App(folder/CORE.name) as app:
                dlg=dialog_with(app.windows,'#32770','fixture@127.0.0.1:'+str(f.port))
                ok(post(dlg,0x111,6,0))
                keydlg=dialog_with(enum,'PuTTYHostKeyDialog',fp)
                ok(post(keydlg,0x111,1000,0))
                assert f.ready.wait(5)
                main=wait(lambda:next((h for h in app.windows() if cls(h).startswith('HwndWrapper') and 'Caption QA' in txt(h)),None))
                child=wait(lambda:next((h for h in enum(main) if cls(h)=='PuTTY'),None))
                try:
                    inspect(main,child,'connected',False)
                    if exercise:exercise(main,child,f)
                    show(main,3)
                    wait(lambda:api(U,'IsZoomed',I,H)(main))
                    inspect(main,child,'maximized',False)
                    show(main,9)
                    wait(lambda:not api(U,'IsZoomed',I,H)(main))
                    inspect(main,child,'restored',False)
                    for i in range(2):
                        arrow(child,ord('B'),48,True,True)
                        inspect(main,child,'rail',i==0)
                    exchange(f,child)
                    print('PASS single title row with live SSH and resize')
                finally:
                    post(child,16,0,0)
                    wait(lambda:not api(U,'IsWindow',I,H)(child))
                    wait(lambda:"Caption QA" not in txt(main),6,"last tab removed")
                    post(main,16,0,0)
                    wait(app.done,6,'exit')
    finally:f.close()

if __name__=='__main__':
    connected(CORE)
