"""Local, private OpenSSH and tmux sockets. Run as an unprivileged Linux user."""
from pathlib import Path
import subprocess as sp
import os, socket, shlex, tempfile, time, pwd, base64
import hashlib


def exercise(root):
    def run(args, **kw):
        return sp.check_output(args, timeout=10, **kw)

    for label in ['host','client']:
        run(['ssh-keygen','-q','-t','ed25519','-f',str(root/label),'-N',''])
    with socket.socket() as s:
        s.bind(('127.0.0.1',0))
        port=s.getsockname()[1]
    (root/'hosts').write_text('[127.0.0.1]:%s '%port+(root/'host.pub').read_text())
    conf=root/'sshd_config'
    conf.write_text(f"""ListenAddress 127.0.0.1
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
PermitTTY yes
SetEnv TMUX_TMPDIR={root}
""")
    daemon=sp.Popen(['/usr/sbin/sshd','-D','-e','-f',str(conf)],stderr=sp.PIPE)
    env=dict(os.environ,TMUX_TMPDIR=str(root),TERM='xterm-256color',LC_ALL='C.UTF-8')
    env.pop('TMUX',None)
    clients=[]
    def tm(*args):
        return run(['tmux','-f','/dev/null',*args],env=env)
    def wait(test):
        for _ in range(100):
            if test():return
            time.sleep(.06)
        raise AssertionError('timeout')
    def ssh(name):
        return ['/usr/bin/ssh','-F','/dev/null','-S',str(root/('cm-'+name)),
                '-o','IdentityAgent=none','-i',str(root/'client'),'-o','BatchMode=yes',
                '-o','IdentitiesOnly=yes','-o','StrictHostKeyChecking=yes',
                '-o',f'UserKnownHostsFile={root}/hosts','-o','GlobalKnownHostsFile=/dev/null',
                '-p',str(port),'-l',pwd.getpwuid(os.getuid()).pw_name]
    def channel(name,cmd):
        return run(ssh(name)+['-T','127.0.0.1',cmd],env=env)
    try:
        wait(lambda:(root/'sshd.pid').exists() or daemon.poll()!=None)
        assert daemon.poll() is None,daemon.stderr.read()
        dirs=[root/'source tree',root/'build',root/'測試 $(echo no)']
        for d in dirs:d.mkdir()
        for i,name in enumerate(['a','b']):
            tm('new-session','-d','-s',name,'-c',str(dirs[i*2]),'exec sleep 180')
            client=sp.Popen(ssh(name)+['-tt','-M','127.0.0.1','exec tmux attach-session -t '+name],
                            env=env,stdin=sp.PIPE,stdout=sp.DEVNULL,stderr=sp.PIPE)
            clients.append(client)
            wait(lambda:client.poll()!=None or len(tm('list-clients').splitlines())>i)
            assert client.poll() is None,client.stderr.read()
        tm('split-window','-h','-t','a','-c',str(dirs[1]),'exec sleep 180')
        source=Path(__file__).resolve().parents[3]/'ssh'/'ws-pane.py'
        command="python3 -I -c "+shlex.quote(source.read_text())
        def observe(name):
            return channel(name,command).decode('ascii').rstrip('\n').split(' ')
        def check(name,expected):
            answer=observe(name)
            assert len(answer)==5 and answer[0]=='PW-PANE-1',answer[:2]
            assert Path(base64.b64decode(answer[4],validate=True).decode())==expected
            return tuple(answer[1:4])
        first=check('a',dirs[1])
        other=check('b',dirs[2])
        tm('respawn-pane','-k','-t','a:0.1','-c',str(dirs[1]),
           'echo history-only-120; seq 1 400; echo ready-120; exec sleep 180')
        wait(lambda:b'ready-120' in tm('capture-pane','-p','-t','a:0.1'))
        assert b'history-only-120' not in tm('capture-pane','-p','-t','a:0.1')
        head, data=channel('a',command+' history').split(b'\n',1)
        assert head==b'PW-HISTORY-1 '+first[2].encode()+b' '+base64.b64encode(os.fsencode(dirs[1]))
        assert b'history-only-120' in data and b'ready-120' in data and len(data)<=240*1024
        assert b'history-only-120' not in channel('b',command+' history')
        tm('select-pane','-t','a:0.0')
        assert b'history-only-120' not in channel('a',command+' history')
        tm('select-pane','-t','a:0.1')
        print('PASS one-shot history beyond visible screen, isolated across clients and panes')
        def pane_request(payload):
            return sp.check_output(ssh('a')+['-T','127.0.0.1',command+' panes'],
                                   input=payload+b'\n', timeout=12, env=env)
        tm('select-pane','-t','a:0.0')
        reply=pane_request(b'find '+base64.b64encode(b'HISTORY-only-120')).splitlines()
        assert reply[0]==b'PW-PANES-1 2 0 0' and len(reply)==2,reply[:1]
        listing=pane_request(b'overview').splitlines()
        assert listing[0]==b'PW-PANES-1 2 0 0' and len(listing)==3,listing[:1]
        labels=[base64.b64decode(item.split()[-1]).decode() for item in listing[1:]]
        assert all(any(str(d) in label for label in labels) for d in dirs[:2]),labels
        assert sum('● ' in label for label in labels)==1 and any('ready-120' in label for label in labels)
        print('PASS native pane overview with cwd, command, screen, active flag and login isolation')
        token=b' '.join(reply[1].split()[:6])
        assert check('a',dirs[0])[2]!=first[2] and check('b',dirs[2])==other
        assert not pane_request(b'focus '+token+b'0').startswith(b'PW-FOCUS-1')
        assert check('a',dirs[0])[2]!=first[2]
        assert pane_request(b'focus '+token)==b'PW-FOCUS-1\n'
        assert check('a',dirs[1])==first
        tm('new-window','-t','a','-c',str(dirs[0]),'exec sleep 180')
        assert pane_request(b'focus '+token)==b'PW-FOCUS-1\n'
        assert check('a',dirs[1])==first and check('b',dirs[2])==other
        tm('kill-window','-t','a:1')
        print('PASS cross-pane search, stale process rejection, explicit focus across windows')
        def point(name,directory,session):
            result=channel(name,command+' workspace').strip()
            assert result==b'PW-RETURN-1 '+base64.b64encode(os.fsencode(directory))+b':'+session,result
        point('a',dirs[1],b'a')
        point('b',dirs[2],b'b')
        print('PASS independent tmux workspace positions and exact session names')
        assert first[0]==other[0] and first[1]!=other[1]
        print('PASS two real logins, same tmux server, UTF-8, spaces and shell punctuation')
        for _ in range(5):
            tm('select-pane','-t','a:0.0')
            assert check('a',dirs[0])[2]!=first[2]
            assert check('b',dirs[2])==other
            tm('select-pane','-t','a:0.1')
            assert check('a',dirs[1])==first
        print('PASS ten pane switches, other client stays isolated')
        tm('new-window','-t','a','-c',str(dirs[0]),'exec sleep 180')
        assert check('a',dirs[0])[2]!=first[2]
        tm('select-window','-t','a:0')
        assert check('a',dirs[1])==first
        assert check('b',dirs[2])==other
        print('PASS window changes and return to split')
        tm('respawn-pane','-k','-t','a:0.1','-c',str(dirs[0]),'exec sleep 180')
        wait(lambda:tm('display-message','-p','-t','a:0.1','#{pane_current_path}').rstrip()==os.fsencode(dirs[0]))
        assert check('a',dirs[0])==first
        assert check('b',dirs[2])==other
        print('PASS same pane changes directory without changing identity')
        # Both panes are on the same window. Only the right one has focus.
        def read_link(name, coords):
            return sp.check_output(ssh(name)+['-T','127.0.0.1',command+' url'],
                                   input=coords.encode()+b'\n', timeout=12, env=env).strip()
        geometry = tm('display-message','-p','-t','a:0.1',
                      '#{window_width} #{window_height}').split()
        cols, height = map(int, geometry)
        def coords(index, top=0):
            x, width = map(int,tm('display-message','-p','-t','a:0.'+str(index),
                                  '#{pane_left} #{pane_width}').split())
            return f'{cols} {height+1} {x} {width} {top} {top+2} 3'
        links = ['https://example.org/'+c*(2*cols)+'?q=1&v=2#end' for c in 'LR']
        for i,link in enumerate(links):
            tm('respawn-pane','-k','-t','a:0.'+str(i),'-c',str(dirs[0]),
               "printf 'go %s\\nnext-line\\n' "+shlex.quote(link)+"; exec sleep 180")
        wait(lambda:b'next-line' in tm('capture-pane','-p','-t','a:0.1'))
        for i,link in enumerate(links):
            assert read_link('a', coords(i))==b'PW-URL-1 '+base64.b64encode(link.encode())
        assert check('a',dirs[0])==first
        assert not read_link('b',coords(0)).startswith(b'PW-URL-1 ')
        assert not read_link('a',coords(0).replace(str(cols)+' ',str(cols+2)+' ',1)).startswith(b'PW-URL-1 ')
        assert not read_link('a','invalid').startswith(b'PW-URL-1 ')
        tm('set-option','-t','a','status-position','top')
        assert read_link('a',coords(1,1))==b'PW-URL-1 '+base64.b64encode(links[1].encode())
        tm('set-option','-t','a','status-position','bottom')
        tm('copy-mode','-t','a:0.1')
        assert not read_link('a',coords(1)).startswith(b'PW-URL-1 ')
        tm('send-keys','-X','-t','a:0.1','cancel')
        print('PASS wrapped URLs, inactive pane, top status, hard newline, stale size, copy mode and isolation')
        def read_file(coords, name='a'):
            return sp.check_output(ssh(name)+['-T','127.0.0.1',command+' file'],
                                   input=coords.encode()+b'\n', timeout=12, env=env).strip()
        def units(s):
            return len(s.encode('utf-16-le'))//2
        def verify_file(index, row, reference, prefix, position=0):
            x, width = map(int,tm('display-message','-p','-t','a:0.'+str(index),
                                  '#{pane_left} #{pane_width}').split())
            request=f'{cols} {height+1} {x} {width} 0 {row+position} {height}'
            result=read_file(request).split()
            assert result[:3]==[b'PW-FILE-1',str(units(prefix)).encode(),str(units(reference)).encode()],result[:3]
            assert result[3]==hashlib.sha256(reference.encode()).hexdigest().encode('ascii')
            assert base64.b64decode(result[4],validate=True)==os.fsencode(dirs[index])
            return request
        ref='src/'+'M'*(2*cols)+'/main.cpp:123:4'
        quoted='"資料夾/with space/'+'z'*cols+'.txt"'
        for i in range(2):
            path=dirs[i]
            (path/'same.txt').write_text(str(i))
            tm('respawn-pane','-k','-t','a:0.'+str(i),'-c',str(path),
               "printf '%s\\n' same.txt "+shlex.quote(ref)+' '+shlex.quote(quoted)+" done; exec sleep 180")
        for i in range(2):
            target='a:0.'+str(i)
            wait(lambda:b'done' in tm('capture-pane','-p','-t',target))
            width=int(tm('display-message','-p','-t',target,'#{pane_width}'))
            verify_file(i,0,'same.txt','')
            last=(len(ref)-1)//width
            for j in (0,1,last):
                verify_file(i,1+j,ref,ref[:j*width])
            verify_file(i,2+last,quoted,'')
        assert check('a',dirs[1])==first
        tm('set-option','-t','a','status-position','top')
        # Two selected files with the same name, dropped onto a third,
        # unfocused pane in a mixed horizontal/vertical layout.
        typed=dirs[2]/'received'
        tm('split-window','-d','-v','-t','a:0.1','-c',str(dirs[2]),'stty raw -echo; exec cat >received')
        view=channel('a',command+' map')
        assert len(view.splitlines())==4 and view.startswith(b'PW-MAP-1 '),view[:64]
        target=tm('display-message','-p','-t','a:0.2','#{pane_id}').strip()
        assert any(line.startswith(target+b' ') and line.endswith(base64.b64encode(os.fsencode(dirs[2])))
                   for line in view.splitlines()[1:])
        script=source.read_text()+'\n'+source.with_name('ws-copy.py').read_text()
        copy_command='python3 -I -c '+shlex.quote(script)+' copy'
        inputs=[b'1:'+base64.b64encode(os.fsencode(d/'same.txt')) for d in dirs[:2]]
        request_line=b' '.join([hashlib.sha256(view).hexdigest().encode(),target,b'rename']+inputs)+b'\n'
        def copy_to_third(name):
            return sp.check_output(ssh(name)+['-T','127.0.0.1',copy_command],
                input=request_line+b'+\n'*16,timeout=12,env=env).splitlines()
        result=copy_to_third('a')
        assert result[-1]==b'PW-COPY-1 ok 2 0 1 0',result
        assert (dirs[2]/'same.txt').read_text()=='0' and (dirs[2]/'same (2).txt').read_text()=='1'
        sub=dirs[2]/'sub folder'
        sub.mkdir()
        def send_request(op, args):
            line=b' '.join([hashlib.sha256(view).hexdigest().encode(),target,op]+args)+b'\n'
            return sp.check_output(ssh('a')+['-T','127.0.0.1',copy_command],
                input=line+b'+\n'*32,timeout=12,env=env).splitlines()[-1]
        params=[b'to:'+base64.b64encode(os.fsencode(sub)),inputs[0]]
        assert send_request(b'smart',params)==b'PW-COPY-1 ok 1 0 0 0'
        assert send_request(b'smart',params)==b'PW-COPY-1 ok 0 1 0 0'
        assert (sub/'same.txt').read_text()=='0'
        assert send_request(b'insert',inputs)==b'PW-COPY-1 ok 0 0 0 0'
        expected=' '.join(shlex.quote(str(d/'same.txt')) for d in dirs[:2]).encode()
        wait(lambda:typed.exists() and typed.read_bytes()==expected)
        assert check('a',dirs[1])==first
        print('PASS named folder, duplicate skip and literal paths to inactive pane without Enter')
        assert check('a',dirs[1])==first and check('b',dirs[2])==other
        assert not copy_to_third('b')[-1].startswith(b'PW-COPY-1 ok ')
        tm('kill-pane','-t','a:0.2')
        assert copy_to_third('a')==[b'PW-COPY-1 pane 0 0 0 0']
        assert not (dirs[2]/'same (3).txt').exists()
        print('PASS two-source remote copy to inactive third pane, focus, stale layout and client isolation')
        request=verify_file(0,0,'same.txt','',1)
        assert not read_file(request,'b').startswith(b'PW-FILE-1 ')
        def drop(x,y,columns=cols,name='a'):
            return sp.check_output(ssh(name)+['-T','127.0.0.1',command+' drop'],
                input=f'{columns} {height+1} {x} {y}\n'.encode(),timeout=12,env=env).split()
        def check_drop(i,focus,offset=1):
            x,y,w,h=map(int,tm('display-message','-p','-t','a:0.'+str(i),
                '#{pane_left} #{pane_top} #{pane_width} #{pane_height}').split())
            for px,py in ((x,y+offset),(x+w-1,y+h-1+offset)):
                r=drop(px,py)
                assert r[:2]==[b'PW-DROP-1',b'1' if focus else b'0'],r
                assert r[4]==tm('display-message','-p','-t','a:0.'+str(i),'#{pane_id}').strip()
                assert base64.b64decode(r[5],validate=True)==os.fsencode(dirs[i])
            return x+w,y+h+offset
        def refused(answer):
            assert answer[:1]==[b'PW-PANE-1'] and len(answer)==2,answer
        tm('select-pane','-t','a:0.1')
        border,_=check_drop(0,False)
        check_drop(1,True)
        refused(drop(border,2))
        refused(drop(0,0))
        refused(drop(0,2,cols+1))
        refused(drop(cols,2))
        assert check('a',dirs[1])==first
        tm('select-layout','-t','a','even-vertical')
        _,border=check_drop(0,False)
        check_drop(1,True)
        refused(drop(0,border))
        tm('select-pane','-t','a:0.0')
        check_drop(1,False)
        assert check('a',dirs[0])[2]!=first[2]
        tm('resize-pane','-Z','-t','a:0.0')
        check_drop(0,True)
        tm('resize-pane','-Z','-t','a:0.0')
        tm('select-layout','-t','a','even-horizontal')
        tm('set-option','-t','a','status-position','bottom')
        check_drop(1,False,0)
        refused(drop(0,height))
        tm('copy-mode','-t','a:0.0')
        refused(drop(0,1))
        assert not read_file(request).startswith(b'PW-FILE-1 ')
        tm('send-keys','-X','-t','a:0.0','cancel')
        tm('select-pane','-t','a:0.1')
        print('PASS drop corners, inactive panes, status, separators, zoom, copy mode and active image target')
        print('PASS clicked directory, repeated name, wrapped source location, quoted CJK path, status and copy mode')
        plain=ssh('plain')+['-T','127.0.0.1',command]
        assert run(plain,env=env).strip()==b'PW-PANE-1 unbound'
        print('PASS unrelated SSH login never borrows another client')
        shell=sp.Popen(ssh('c')+['-tt','-M','127.0.0.1',
                       'exec /bin/bash --noprofile --norc -i'],env=env,
                       stdin=sp.PIPE,stdout=sp.DEVNULL,stderr=sp.PIPE)
        clients.append(shell)
        wait(lambda:(root/'cm-c').exists())
        def preview(name):
            return channel(name,command+' preview').strip().split()
        for directory in dirs:
            shell.stdin.write(('cd -- '+shlex.quote(str(directory))+'\n').encode())
            shell.stdin.flush()
            time.sleep(.12)
            result=preview('c')
            assert result[0]==b'PW-CWD-1' and len(result)==2,result[:1]
            assert base64.b64decode(result[1],validate=True)==os.fsencode(directory)
            point('c',directory,b'')
            assert drop(1,1,name='c')==result
            assert observe('c')==['PW-PANE-1','unbound']
        print('PASS foreground shell directory after three changes, no OSC or tmux')
        assert preview('b')[-1]==base64.b64encode(os.fsencode(dirs[2]))
        print('PASS one-shot file lookup for a real tmux pane')
        # Start tmux from the already running Bash session. The original
        # shell is still alive, but its cwd must not override the active pane.
        tm('new-session','-d','-s','c','-c',str(dirs[0]),'exec sleep 180')
        shell.stdin.write(b'tmux attach-session -t c\n')
        shell.stdin.flush()
        wait(lambda:len(tm('list-clients').splitlines())==3)
        def foreground(directory):
            reply=preview('c')
            assert len(reply)==5 and reply[0]==b'PW-PANE-1',reply[:2]
            assert base64.b64decode(reply[4],validate=True)==os.fsencode(directory)
        foreground(dirs[0])
        tm('split-window','-h','-t','c','-c',str(dirs[1]),'exec sleep 180')
        foreground(dirs[1])
        tm('select-pane','-t','c:0.0')
        foreground(dirs[0])
        tm('detach-client','-s','c')
        wait(lambda:len(tm('list-clients').splitlines())==2)
        wait(lambda:preview('c')==[b'PW-CWD-1',base64.b64encode(os.fsencode(dirs[2]))])
        print('PASS Bash to tmux, selected pane overrides parent shell, detach restores shell cwd')
        # Without job control, the waiting shell and the tmux client share
        # the foreground process group, as can happen from a startup file.
        shell.stdin.write(b'set +m\ntmux attach-session -t c\n')
        shell.stdin.flush()
        wait(lambda:len(tm('list-clients').splitlines())==3)
        foreground(dirs[0])
        tm('detach-client','-s','c')
        wait(lambda:len(tm('list-clients').splitlines())==2)
        print('PASS tmux shares foreground process group with waiting Bash')
        extra=sp.Popen(ssh('a')+['-tt','127.0.0.1','exec tmux attach-session -t b'],
                       env=env,stdin=sp.PIPE,stdout=sp.DEVNULL,stderr=sp.PIPE)
        clients.append(extra)
        wait(lambda:len(tm('list-clients').splitlines())==3)
        assert observe('a')==['PW-PANE-1','ambiguous']
        assert not channel('a',command+' workspace').startswith(b'PW-RETURN-1')
        assert not read_link('a',coords(1)).startswith(b'PW-URL-1 ')
        assert preview('a')==[b'PW-PANE-1',b'ambiguous']
        assert not read_file(request).startswith(b'PW-FILE-1 ')
        refused(drop(0,1))
        assert check('b',dirs[2])==other
        print('PASS ambiguous clients on the same connection rejected')
    finally:
        test_socket=root/('tmux-'+str(os.getuid()))/'default'
        if test_socket.is_socket():
            sp.run(['tmux','-S',str(test_socket),'kill-server'],env=env,timeout=6,check=False)
        for client in clients:
            if client.poll() is None:client.terminate()
            client.wait(timeout=5)
        daemon.terminate()
        daemon.wait(timeout=5)


if __name__=='__main__':
    assert __debug__ and os.geteuid()!=0
    with tempfile.TemporaryDirectory(prefix='pw-pane-',dir=Path.home()) as folder:
        exercise(Path(folder))
