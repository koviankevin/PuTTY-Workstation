"""Private desktop only. The separate, opt-in real_clipboard.py runner
uses the interactive window station just for the clipboard test."""
import ctypes as c, os, sys, time, subprocess, uuid, hashlib, winreg as reg
from pathlib import Path
from ctypes import wintypes as wt
ROOT=Path(__file__).resolve().parents[3]
sys.path.insert(0,str(ROOT/'qa/deps'))
assert sys.platform=='win32' and c.sizeof(c.c_void_p)==8 and __debug__
U=c.WinDLL('user32',use_last_error=True)
K=c.WinDLL('kernel32',use_last_error=True)
H=c.c_void_p
S=c.c_wchar_p
I=c.c_int
D=c.c_uint32
L=c.c_ssize_t
def api(lib,name,ret,*types):
    f=getattr(lib,name)
    f.argtypes=types
    f.restype=ret
    return f
def ok(x):
    if not x: raise c.WinError(c.get_last_error())
    return x
nonce=uuid.uuid4().hex[:12]
shared=(Path(sys.argv[0]).name=='real_clipboard.py' and sys.argv[1:]==['--real-clipboard'])
if shared:
    ws=ok(api(U,'GetProcessWindowStation',H)())
else:
    ws=ok(api(U,'CreateWindowStationW',H,S,D,D,H)(None,0,0x37f,None))
    ok(api(U,'SetProcessWindowStation',I,H)(ws))
_name=c.create_unicode_buffer(256)
ok(api(U,'GetUserObjectInformationW',I,H,I,H,D,H)(ws,2,_name,c.sizeof(_name),None))
station=_name.value
assert station and (station.lower()=='winsta0')==shared
lab='WorkstationQA_'+nonce
desk=ok(api(U,'CreateDesktopW',H,S,H,H,D,D,H)(lab,None,None,0,0x1ff,None))
ok(api(U,'SetThreadDesktop',I,H)(desk))
def private():
    h=api(U,'GetProcessWindowStation',H)()
    name=c.create_unicode_buffer(256)
    ok(api(U,'GetUserObjectInformationW',I,H,I,H,D,H)(h,2,name,c.sizeof(name),None))
    flags=(D*3)()
    ok(api(U,'GetUserObjectInformationW',I,H,I,H,D,H)(h,1,flags,c.sizeof(flags),None))
    assert name.value==station and bool(flags[2]&1)==shared
    assert api(U,'GetThreadDesktop',H,D)(K.GetCurrentThreadId())==desk
private()
print('Private desktop ready',sys.getwindowsversion().build,flush=True)
class SI(c.Structure):
    _fields_=[('cb',D),('reserved',S),('desktop',S),('title',S),('dimensions',D*7),('flags',D),('show',wt.WORD),('reserved2',wt.WORD),('ptr',H),('handles',H*3)]
class PI(c.Structure):
    _fields_=[('proc',H),('thread',H),('pid',D),('tid',D)]
def wait(fn,timeout=6,what='condition'):
    until=time.monotonic()+timeout
    while time.monotonic()<until:
        v=fn()
        if v:return v
        time.sleep(.04)
    raise AssertionError('timeout: '+what)
CB=c.WINFUNCTYPE(I,H,L)
def enum(parent=0):
    out=[]
    if parent:api(U,'EnumChildWindows',I,H,CB,L)(parent,CB(lambda h,l:out.append(h) or 1),0)
    else:api(U,'EnumDesktopWindows',I,H,CB,L)(desk,CB(lambda h,l:out.append(h) or 1),0)
    return out
def pid(h):
    p=D()
    api(U,'GetWindowThreadProcessId',D,H,H)(h,c.byref(p))
    return p.value
def cls(h):
    b=c.create_unicode_buffer(100)
    api(U,'GetClassNameW',I,H,S,I)(h,b,100)
    return b.value
def msg(h,m,w=0,l=0):
    val=L()
    ok(api(U,'SendMessageTimeoutW',L,H,D,L,L,D,D,H)(h,m,w,l,2,3000,c.byref(val)))
    return val.value
def txt(h):
    b=c.create_unicode_buffer(2048)
    msg(h,13,2048,c.addressof(b))
    return b.value
def put(h,v):
    b=c.create_unicode_buffer(v)
    assert msg(h,12,0,c.addressof(b))
def click(h):
    parent=api(U,'GetParent',H,H)(h)
    assert parent and pid(parent)==pid(h)
    msg(parent,0x111,api(U,'GetDlgCtrlID',I,H)(h),h)
def button(h,label):
    return next(x for x in enum(h) if cls(x)=='Button' and txt(x).replace('&','')==label)
def visible(h):return api(U,'IsWindowVisible',I,H)(h)
class App:
    def __init__(self,exe,*args):
        private()
        exe=exe.resolve()
        assert exe.is_relative_to(ROOT) and exe.name in ['PuTTY-Workstation.exe','PuTTY-Core.exe','putty.exe','QA-test.exe']
        si=SI();si.cb=c.sizeof(si);si.desktop=station+'\\'+lab
        self.p=PI()
        cmd=c.create_unicode_buffer(subprocess.list2cmdline([str(exe),*args]))
        ok(api(K,'CreateProcessW',I,S,S,H,H,I,D,H,S,H,H)(str(exe),cmd,None,None,0,0,None,str(exe.parent),c.byref(si),c.byref(self.p)))
        api(K,'CloseHandle',I,H)(self.p.thread)
    def windows(self):
        return [x for x in enum() if pid(x)==self.p.pid]
    def window(self,cl,timeout=8):
        try:return wait(lambda:next((x for x in self.windows() if cls(x)==cl),None),timeout,cl)
        except AssertionError:
            print('window classes',[(cls(x),txt(x)[:45]) for x in self.windows()],'exit',self.done())
            raise
    def done(self):return api(K,'WaitForSingleObject',D,H,D)(self.p.proc,0)==0
    def __enter__(self):return self
    def __exit__(self,*_):
        if not self.done():
            api(K,'TerminateProcess',I,H,D)(self.p.proc,0)
            api(K,'WaitForSingleObject',D,H,D)(self.p.proc,3000)
        api(K,'CloseHandle',I,H)(self.p.proc)
CORE=ROOT/'qa/build/release/PuTTY-Workstation.exe'
