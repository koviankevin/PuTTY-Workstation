"""Feed the two observed DECCKM sequences into a private tmux with no config."""
import os, sys, time, select, tty, pty, uuid, subprocess, fcntl, struct, termios, tempfile, shlex
if __name__=='__main__' and len(sys.argv)>1 and sys.argv[1]=='--pane':
    tty.setraw(0)
    os.write(1,b'\x1b[?1hREADY_FOR_KEYS')
    for i in range(2):
        data=os.read(0,128)
        while select.select([0],[],[],0.12)[0]:
            data+=os.read(0,128)
        os.write(1,b'\r\nRESULT'+str(i).encode()+b'='+data.hex().encode()+b'!')
    time.sleep(2)
    sys.exit()
def receive(fd,marker):
    buf=bytearray()
    until=time.monotonic()+8
    while time.monotonic()<until:
        if select.select([fd],[],[],.15)[0]:
            buf.extend(os.read(fd,8192))
            if marker in buf:return
    raise AssertionError((marker,bytes(buf[-160:])))
def test():
    with tempfile.TemporaryDirectory(prefix='workstation-check-') as base:
        sock=os.path.join(base,'test.sock')
        env=dict(os.environ,TERM='xterm-256color',SHELL='/bin/sh',HOME=base)
        env.pop('TMUX',None)
        args=['/usr/bin/tmux','-S',sock,'-f','/dev/null']
        child,fd=pty.fork()
        if not child:
            fcntl.ioctl(1,termios.TIOCSWINSZ,struct.pack('HHHH',24,92,0,0))
            program=shlex.join([sys.executable,os.path.abspath(__file__),'--pane'])
            os.execve(args[0],args+['new-session','-s','qa',program],env)
        try:
            receive(fd,b'READY_FOR_KEYS')
            for i,seq in enumerate([b'\x1bOD',b'\x1b[1;2D']):
                os.write(fd,seq)
                receive(fd,b'RESULT'+str(i).encode()+b'='+seq.hex().encode()+b'!')
                print('PASS tmux pane received',repr(seq))
        finally:
            if os.path.exists(sock):
                subprocess.run(args+['kill-server'],env=env,timeout=5,check=False)
            os.close(fd)
            os.waitpid(child,0)
if __name__=='__main__':test()
