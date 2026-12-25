"""Isolated loopback SSH test fixture. No command execution or host file access."""
import base64, hashlib, io, os, re, socket, sys, threading, time
import subprocess as sp
import paramiko as p
from PIL import Image
data = io.BytesIO()
main = bytearray()
closed = threading.Event()
exit_event = threading.Event()
mode = sys.argv[1]
requests = []
commands = []

class File(p.SFTPHandle):

    def write(self, off, block):
        if mode == 'writefail':
            return p.SFTP_FAILURE
        assert off == data.tell()
        data.write(block)
        return p.SFTP_OK

    def close(self):
        closed.set()

class Store(p.SFTPServerInterface):

    def open(self, path, flags, attr):
        print('open', path, oct(attr.st_mode), flags)
        assert re.fullmatch('/tmp/putty-[0-9a-f]{32}.png', path)
        assert attr.st_mode == 384
        assert flags & os.O_EXCL and flags & os.O_CREAT and flags & os.O_WRONLY
        requests.append(path)
        if mode == 'refuse':
            return p.SFTP_PERMISSION_DENIED
        return File()

class Server(p.ServerInterface):

    def check_auth_none(self, user):
        print('auth', user)
        return p.AUTH_SUCCESSFUL if user == 'fixture' else p.AUTH_FAILED

    def check_channel_request(self, kind, i):
        print('open channel', kind, i)
        return p.OPEN_SUCCEEDED if kind == 'session' else p.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED

    def check_channel_pty_request(self, *args):
        return True

    def check_channel_shell_request(self, c):
        return True

    def check_channel_exec_request(self, c, command):
        commands.append(command)
        print('command', command)
        return True

    def check_channel_subsystem_request(self, c, name):
        print('subsystem', name)
        if mode == 'nosftp':
            return False
        return super().check_channel_subsystem_request(c, name)

def run():
    cli, _ = sock.accept()
    t = p.Transport(cli)
    t.add_server_key(key)
    t.set_subsystem_handler('sftp', p.SFTPServer, Store)
    t.start_server(server=Server())
    shell = t.accept(10)
    assert shell
    time.sleep(0.4)
    shell.send(b'PuTTY Workstation local test\r\n$ ')
    print('ready')
    while True:
        buf = shell.recv(4096)
        if not buf:
            break
        print('input', buf)
        main.extend(buf)
        if bytes(main).endswith(b'.png'):
            exit_event.set()

def cmd(*args, **kwargs):
    return sp.check_output(args, **kwargs).decode().strip()

def ids(pattern):
    try:
        return cmd('xdotool', 'search', '--onlyvisible', '--name', pattern).splitlines()
    except sp.CalledProcessError:
        return []
key = p.RSAKey.generate(2048)
keyfp = 'SHA256:' + base64.b64encode(hashlib.sha256(key.asbytes()).digest()).decode().rstrip('=')
sock = socket.socket()
sock.bind(('127.0.0.1', 0))
sock.listen(1)
port = sock.getsockname()[1]
threading.Thread(target=run, daemon=True).start()
wine = os.environ['WINELOADER']
if os.environ.get('TEST_DISPLAY') != os.environ['DISPLAY'] or not os.environ.get('WINEPREFIX'):
    sys.exit('Run in the disposable Xvfb display and Wine prefix with run.sh')
assert not ids('^127.0.0.1 - PuTTY$')
profile = ['-load', 'Research-Linux'] if mode == 'profile' else []
proc = sp.Popen([wine, os.environ.get('TEST_PUTTY', 'build/putty.exe'), *profile, '-ssh', '-P', str(port), '-hostkey', keyfp, 'fixture@127.0.0.1'])
clip = None
try:
    for _ in range(150):
        win = ids('^127.0.0.1 - PuTTY$')
        if win:
            break
        time.sleep(0.12)
    assert win
    time.sleep(1)
    wid = win[-1]
    cmd('xdotool', 'windowfocus', wid)
    clip = sp.Popen([wine, os.environ['TEST_CLIPBOARD'], '1400'], stdout=sp.PIPE)
    assert b'ready' in clip.stdout.readline()
    time.sleep(0.4)
    cmd('xdotool', 'windowfocus', wid, 'key', 'ctrl+v')
    if mode != 'profile':
        for _ in range(30):
            prompt = ids('Image upload')
            if prompt:
                break
            time.sleep(0.15)
        assert prompt, 'expected confirmation'
        time.sleep(0.3)
        cmd('xdotool', 'windowfocus', prompt[-1], 'key', 'n' if mode == 'decline' else 'y')
    else:
        assert len(commands) == 1 and commands[0].startswith(b'tmux new-session -A -s herdr herdr;')
    if mode == 'decline':
        time.sleep(0.6)
        assert not main and (not requests)
        print('PASS decline')
    elif mode in ('ok', 'profile'):
        assert exit_event.wait(8), 'path never arrived'
        assert closed.is_set()
        assert main.decode() == requests[0]
        img = Image.open(io.BytesIO(data.getvalue()))
        img.load()
        assert img.size == (1400, 1400)
        print('PASS', mode, img.size, data.tell(), len(main))
    else:
        time.sleep(1.5)
        assert not main
        assert bool(requests) == (mode != 'nosftp')
        dialog = ids('Image upload')
        assert dialog
        cmd('xdotool', 'windowfocus', dialog[-1], 'key', 'Return')
        print('PASS', mode, 'no pasted path')
    clip.terminate()
    clip.wait(timeout=5)
    clip = sp.Popen([wine, os.environ['TEST_CLIPBOARD'], '0'], stdout=sp.PIPE)
    assert b'ready' in clip.stdout.readline()
    time.sleep(0.2)
    cmd('xdotool', 'windowfocus', wid, 'key', 'ctrl+v')
    time.sleep(0.6)
    assert main.endswith(b'\x16')
    print('PASS plain Ctrl+V')
finally:
    if clip:
        clip.terminate()
        clip.wait(timeout=5)
    proc.terminate()
    proc.wait(timeout=5)
    sock.close()
