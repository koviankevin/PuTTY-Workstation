"""Test only per-run random site names in this build's existing registry namespace."""
from native import *
base=r'Software\SimonTatham\PuTTY\Sessions'
def sites():
    try:
        with reg.OpenKey(reg.HKEY_CURRENT_USER,base) as k:
            return {reg.EnumKey(k,i) for i in range(reg.QueryInfoKey(k)[0])}
    except FileNotFoundError:return set()
def settings(n):
    with reg.OpenKey(reg.HKEY_CURRENT_USER,base+'\\'+n) as k:
        assert 'WorkstationLaunch' not in {reg.EnumValue(k,i)[0] for i in range(reg.QueryInfoKey(k)[1])}
        return [reg.QueryValueEx(k,v)[0] for v in ('HostName','PortNumber','WorkstationPaste')]
def check(exe):
    before=sites()
    print('pre-existing site count',len(before))
    names=['QA'+nonce+'-'+w for w in ['Alpha','Zulu','Beta']]
    assert not before.intersection(names)
    try:
        with App(exe,*(['--classic'] if exe.name=='PuTTY-Workstation.exe' else [])) as a:
            h=a.window('PuTTYConfigBox')
            wait(lambda:len(enum(h))>=28,what='fields created')
            time.sleep(.45)
            host,port,name,search=[x for x in enum(h) if cls(x)=='Edit' and api(U,'GetDlgCtrlID',I,H)(x)!=31001]
            box=next(x for x in enum(h) if cls(x)=='ListBox' and api(U,'GetDlgCtrlID',I,H)(x)!=31002)
            def rows():
                out=[]
                for i in range(msg(box,0x18b)):
                    b=c.create_unicode_buffer(2048)
                    assert 0<=msg(box,0x18a,i)<2048
                    msg(box,0x189,i,c.addressof(b))
                    out.append(b.value)
                return out
            initial=rows()
            for i,n in enumerate(names[:2]):
                put(host,'127.0.0.'+str(i+1));put(port,str(25001+i));put(name,n)
                assert txt(name)==n
                click(button(h,'Save'))
                wait(lambda:n in sites(),4,'save')
                assert settings(n)==['127.0.0.'+str(i+1),25001+i,1],settings(n)
            print('PASS site create / defaults')
            put(search,'none-'+nonce)
            assert not rows()
            put(search,nonce.upper()+'-zU')
            assert rows()==names[1:2],len(rows())
            print('PASS case-insensitive search, 0 hits, exact filtered row')
            put(host,'127.0.0.1');put(port,'24000')
            assert msg(box,0x186,0)==0
            click(button(h,'Load'))
            assert (txt(host),txt(port),txt(name),txt(search))==('127.0.0.2','25002',names[1],nonce.upper()+'-zU')
            print('PASS filtered Load, exact host / port / name')
            put(name,names[2]);put(port,'25003');click(button(h,'Save'))
            assert settings(names[2])[:2]==['127.0.0.2',25003]
            assert settings(names[1])[1]==25002
            print('PASS save-as while filtered preserves original')
            put(search,'')
            assert all(n in rows() for n in names)
            click(button(h,'Cancel'));wait(a.done,5,'close')
        with App(exe,*(['--classic'] if exe.name=='PuTTY-Workstation.exe' else [])) as a:
            h=a.window('PuTTYConfigBox');wait(lambda:len(enum(h))>=28);time.sleep(.45)
            host,port,name,search=[x for x in enum(h) if cls(x)=='Edit' and api(U,'GetDlgCtrlID',I,H)(x)!=31001]
            box=next(x for x in enum(h) if cls(x)=='ListBox' and api(U,'GetDlgCtrlID',I,H)(x)!=31002)
            for n in names[::-1]:
                put(search,n);assert rows()==[n]
                assert msg(box,0x186,0)==0
                click(button(h,'Delete'))
                assert n not in sites() and not rows()
            put(search,'');assert rows()==initial
            print('PASS restart, filtered delete of temporary sites only, clear filter')
            click(button(h,'Cancel'));wait(a.done,5,'close')
    finally:
        for n in names:
            if n in sites() and n not in before:
                reg.DeleteKey(reg.HKEY_CURRENT_USER,base+'\\'+n)
        assert sites()==before
        print('PASS saved sites restored')
if __name__=='__main__':check(CORE)
