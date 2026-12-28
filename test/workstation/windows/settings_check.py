from native import *
def cid(h):return api(U,'GetDlgCtrlID',I,H)(h)
def test():
    exe=CORE
    for name in sys.argv[1:]:
        # Only the built-in demo mode captures images. It uses synthetic sessions.
        assert name in ('search','home') or (name.isdecimal() and 0<int(name)<33)
        path=ROOT/'qa'/('prefs-'+name+'.bmp')
        with App(exe,'-demo-config-box',str(path)) as demo:
            h=demo.window('PuTTYConfigBox',9)
            nav=wait(lambda:next((x for x in enum(h) if cid(x)==31002),None))
            time.sleep(.10)
            if name=='search':
                put(next(x for x in enum(h) if cid(x)==31001),'方向鍵')
            elif name!='home':
                assert msg(nav,0x186,int(name))==int(name)
                msg(h,0x111,31002|(1<<16),nav)
            ok(api(U,'PostMessageW',I,H,D,L,L)(h,0x113,1230,0))
            wait(demo.done,6,'demo')
            assert path.stat().st_size>300000
    with App(exe,*(['--classic'] if exe.name=='PuTTY-Workstation.exe' else [])) as a:
        h=a.window('PuTTYConfigBox',9)
        time.sleep(.4)
        find=next(x for x in enum(h) if cid(x)==31001)
        nav=next(x for x in enum(h) if cid(x)==31002)
        def label(i):
            b=c.create_unicode_buffer(80)
            assert msg(nav,0x18a,i)<80
            msg(nav,0x189,i,c.addressof(b))
            return b.value
        count=msg(nav,0x18b)
        print("settings page count",count)
        assert count==33
        edits=[x for x in enum(h) if cls(x)=='Edit' and x!=find]
        put(edits[0],'lab.example.org');put(edits[1],'2222')
        def choose(i):
            assert msg(nav,0x186,i)==i
            msg(h,0x111,31002|(1<<16),nav)
            assert not a.done()
            assert msg(nav,0x188)==i
        def usage():
            return [api(U,'GetGuiResources',D,H,D)(a.p.proc,x) for x in (0,1)]
        for i in range(count):
            choose(i)
            for child in enum(h):
                if not api(U,'GetWindowLongW',L,H,I)(child,-16)&0x10000000 or cid(child)>31000:continue
                r=wt.RECT();bounds=wt.RECT()
                api(U,'GetWindowRect',I,H,H)(child,c.byref(r));api(U,'GetWindowRect',I,H,H)(h,c.byref(bounds))
                assert r.bottom<=bounds.bottom+3 and r.right<=bounds.right+3,(i,cls(child),cid(child))
        choose(0)
        initial=usage()
        for n in range(5):
            for i in range(count-1,-1,-1):choose(i)
        final=usage()
        print("GDI / USER after warmup and five further sweeps",initial,final)
        assert all(last<=first+4 for first,last in zip(initial,final))
        put(find,'Shift+Left')
        assert msg(nav,0x18b)==1 and label(0)=='鍵盤'
        put(find,'方向鍵')
        assert msg(nav,0x18b)>=1 and label(0)=='鍵盤'
        assert msg(nav,0x188)==0
        def key(target,vk):
            ok(api(U,'PostMessageW',I,H,D,L,L)(target,0x100,vk,0))
        key(find,0x0d)
        time.sleep(.06)
        key(nav,0x0d)
        time.sleep(.06)
        assert not a.done()
        radio=button(h,'xterm-style bitmap')
        msg(radio,0xf5);assert msg(radio,0xf0)==1
        put(find,'滑鼠與選字')
        target=button(h,"Shift overrides application's use of mouse")
        before=msg(target,0xf0)
        msg(target,0xf5);assert msg(target,0xf0)!=before
        put(find,'keyboard')
        assert msg(button(h,'xterm-style bitmap'),0xf0)==1
        put(find,'滑鼠與選字')
        assert msg(button(h,"Shift overrides application's use of mouse"),0xf0)!=before
        print("PASS keyboard radio and mouse checkbox survive page changes")
        put(find,'響鈴');assert label(0)=='響鈴與通知'
        key(find,0x1b);wait(lambda:txt(find)=='',2,'clear search')
        assert msg(nav,0x18b)==count
        put(find,'tunnels');assert msg(nav,0x18b)>=1
        put(find,'not-a-match');assert msg(nav,0x18b)==0
        put(find,'');assert msg(nav,0x18b)==count
        msg(nav,0x186,0);msg(h,0x111,31002|(1<<16),nav)
        edits=[x for x in enum(h) if cls(x)=='Edit' and x!=find]
        assert txt(edits[0])=='lab.example.org' and txt(edits[1])=='2222'
        ok(api(U,'PostMessageW',I,H,D,L,L)(h,0x111,cid(button(h,'Cancel')),0));wait(a.done)
        print("PASS native page switching, search, clearing and session edits")
if __name__=='__main__':test()
