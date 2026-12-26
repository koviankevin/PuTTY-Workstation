"""WSL Ubuntu smoke tests. No user tmux server, SSH keys, or known_hosts."""
from pathlib import Path
import os, pwd, socket, subprocess as sp, tempfile, time, shlex, sys

def run(args, **kw):
    return sp.check_output(args, timeout=15, text=True, **kw).strip()

def tmux(root):
    env = dict(os.environ, TMUX_TMPDIR=str(root), HOME=str(root), TERM='xterm-256color')
    env.pop('TMUX',None)
    env.pop('TMUX_PANE',None)
    def call(*args):
        return run(['/usr/bin/tmux','-f','/dev/null',*args],env=env)
    def wait(predicate):
        for _ in range(50):
            if predicate(): return
            time.sleep(.05)
        raise RuntimeError('tmux session did not reach expected state')
    def attach(*args):
        cmd = shlex.join(['/usr/bin/tmux','-f','/dev/null',*args])
        return sp.Popen(['/usr/bin/script','-qec',cmd,'/dev/null'],env=env,
                        stdin=sp.PIPE,stdout=sp.DEVNULL,stderr=sp.PIPE)
    client=attach('new-session','-A','-s','workstation')
    try:
        time.sleep(.4)
        wait(lambda:call('display-message','-p','-t','workstation','#{session_attached}')=='1')
        rows = call('list-sessions','-F','#{session_id}|#{session_windows}|#{session_name}')
        sid, count, name = rows.split('|')
        assert sid[0]=='$' and count=='1' and name=='workstation'
        print('PASS tmux new-session and list-sessions',rows)
        pid = call('display-message','-p','-t',sid,'#{pane_pid}')
        call('send-keys','-t',sid,'printf "WORKSTATION_%s\\n" SESSION_OK','Enter')
        wait(lambda:'WORKSTATION_SESSION_OK' in call('capture-pane','-p','-t',sid))
        call('detach-client','-s',sid)
        assert client.wait(4)==0
        assert call('display-message','-p','-t',sid,'#{session_attached}')=='0'
        client=attach('attach-session','-t',sid)
        wait(lambda:call('display-message','-p','-t',sid,'#{session_attached}')=='1')
        assert call('display-message','-p','-t',sid,'#{pane_pid}')==pid
        assert 'WORKSTATION_SESSION_OK' in call('capture-pane','-p','-t',sid)
        print('PASS tmux detach and reattach by session id, same shell and scrollback')
        call('detach-client','-s',sid)
        assert client.wait(4)==0
        client=attach('new-session','-A','-s','workstation')
        wait(lambda:call('display-message','-p','-t',sid,'#{session_attached}')=='1')
        assert call('display-message','-p','-t',sid,'#{pane_pid}')==pid
        print('PASS tmux new-session -A resumed original pane')
    finally:
        sp.run(['/usr/bin/tmux','-f','/dev/null','kill-server'],env=env,timeout=5,check=False)
        client.wait(5)

def check_display():
    import ctypes as c
    details=run(['/usr/bin/xdpyinfo'])
    assert 'version number:' in details and 'localhost:' in details
    x=c.CDLL('libX11.so.6')
    def bind(name, result, *args):
        fn=getattr(x,name)
        fn.restype=result
        fn.argtypes=args
        return fn
    ptr, xid, unit, num = c.c_void_p, c.c_ulong, c.c_uint, c.c_int
    d=bind('XOpenDisplay',ptr,c.c_char_p)(None)
    assert d
    try:
        root=bind('XDefaultRootWindow',xid,ptr)(d)
        create=bind('XCreateSimpleWindow',xid,ptr,xid,num,num,unit,unit,unit,xid,xid)
        window=create(d,root,0,0,64,48,0,0,0)
        assert window
        try:
            query=bind('XGetGeometry',num,ptr,xid,*([ptr]*7))
            parent=xid()
            fields=[num(),num(),unit(),unit(),unit(),unit()]
            assert query(d,window,c.byref(parent),*[c.byref(f) for f in fields])
            assert (fields[2].value,fields[3].value)==(64,48)
            print('PASS unshown X11 window 64x48 on',details.splitlines()[0],flush=True)
        finally:
            bind('XDestroyWindow',num,ptr,xid)(d,window)
    finally:
        bind('XCloseDisplay',num,ptr)(d)

def x11(root):
    assert os.geteuid()!=0 and os.environ.get('DISPLAY')
    for label in ['host','client']:
        run(['ssh-keygen','-q','-t','ed25519','-f',str(root/label),'-N',''])
    with socket.socket() as candidate:
        candidate.bind(('127.0.0.1',0))
        port=candidate.getsockname()[1]
    (root/'hosts').write_text('[127.0.0.1]:%s '%port+(root/'host.pub').read_text())
    auth=root/'fixture-auth'
    auth.write_text(f'#!/bin/sh\nexport XAUTHORITY={root}/server.cookie\nexec /usr/bin/xauth "$@"\n')
    auth.chmod(0o700)
    (root/'server.cookie').touch(mode=0o600)
    program=root/'display.py'
    program.write_bytes(Path(__file__).read_bytes())
    config=root/'sshd_config'
    config.write_text(f"""ListenAddress 127.0.0.1
Port {port}
HostKey {root}/host
PidFile {root}/sshd.pid
AuthorizedKeysFile {root}/client.pub
AuthenticationMethods publickey
PasswordAuthentication no
ChallengeResponseAuthentication no
AllowAgentForwarding no
AllowTcpForwarding no
PermitUserRC no
PermitTTY no
X11Forwarding yes
X11UseLocalhost yes
XAuthLocation {auth}
ForceCommand /usr/bin/env XAUTHORITY={root}/server.cookie /usr/bin/python3 {program} --display
""")
    server=sp.Popen(['/usr/sbin/sshd','-D','-e','-f',str(config)],stderr=sp.PIPE,text=True)
    try:
        for _ in range(50):
            if (root/'sshd.pid').exists() or server.poll()!=None: break
            time.sleep(.04)
        assert server.poll() is None,server.stderr.read()
        user=pwd.getpwuid(os.getuid()).pw_name
        env=dict(os.environ, HOME=str(root), XAUTHORITY=str(root/'client.cookie'))
        options=['-X','-o','ForwardX11Trusted=no','-o','ForwardAgent=no','-o','ClearAllForwardings=yes','-S','none']
        out=run(['/usr/bin/ssh',*options,'-F','/dev/null','-o','IdentityAgent=none',
            '-i',str(root/'client'),'-o','BatchMode=yes','-o','IdentitiesOnly=yes',
            '-o','StrictHostKeyChecking=yes','-o',f'UserKnownHostsFile={root}/hosts',
            '-o','GlobalKnownHostsFile=/dev/null','-p',str(port),'-l',user,'--','127.0.0.1','xdpyinfo'],env=env)
        assert 'PASS unshown X11 window' in out
        print('PASS ssh -X through local sshd to WSLg',out)
    finally:
        server.terminate()
        server.wait(5)
        server.stderr.close()

if __name__=='__main__':
    if not __debug__: raise SystemExit("Run with assertions enabled")
    if sys.argv[1:]==['--display']:
        check_display()
        sys.exit()
    with tempfile.TemporaryDirectory(prefix='.pw-smoke-', dir=Path.home()) as folder:
        for check in sys.argv[1:]:
            {'tmux': tmux,'x11': x11}[check](Path(folder))
