# ws-pane-v1
"""One read-only lookup for the SSH transport running this exec channel."""
import base64
import os
import re
import subprocess
import sys
import unicodedata


def login(pid):
    # The PTY shell and exec channel are siblings below the same sshd worker.
    # Stop at the nearest worker; never fall back to the sshd listener or uid.
    for _ in range(32):
        if pid < 2:
            break
        with open('/proc/%d/stat' % pid, 'rb') as stream:
            line = stream.read(4096)
        name, fields = line.rsplit(b')', 1)
        if name.split(b'(', 1)[1] in (b'sshd', b'sshd-session'):
            return pid
        pid = int(fields.split()[1])
    return None


def tm(*args):
    # Only the default socket in this login's tmux temp directory is supported.
    env = os.environ.copy()
    env.pop('TMUX', None)
    env.pop('TMUX_PANE', None)
    return subprocess.check_output(
        ['tmux', '-u', '-L', 'default', *args], env=env, timeout=2,
        stdin=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def attached(worker):
    rows = tm('list-clients', '-F', '#{pid} #{client_pid} #{pane_id}')
    matches = []
    for row in rows.splitlines():
        if not re.fullmatch(rb'\d+ \d+ %\d+', row):
            continue
        server, client, pane = row.split()
        try:
            same = login(int(client)) == worker
        except (OSError, ValueError, IndexError):
            continue
        if same:
            matches.append((server, client, pane))
    return matches


def tty_children(parent):
    # Only inspect direct PTY children within this login. Do not read
    # command lines, shell history, environment files or terminal text.
    with open('/proc/%d/task/%d/children' % (parent, parent), 'rb') as stream:
        children = stream.read(4097)
    if len(children) > 4096:
        raise ValueError('too many children')
    for child in children.split():
        pid = int(child)
        try:
            with open('/proc/%d/stat' % pid, 'rb') as stream:
                name, fields = stream.read(4096).rsplit(b')', 1)
        except FileNotFoundError:
            continue
        fields = fields.split()
        if int(fields[1]) == parent and int(fields[4]) != 0:
            yield pid, name.split(b'(', 1)[1], fields


def shell_path(worker):
    sessions = list(tty_children(worker))
    if len(sessions) != 1:
        return None
    pid, name, fields = sessions[0]
    if name.lstrip(b'-') not in (b'sh', b'bash', b'dash', b'zsh', b'fish',
                                 b'ksh', b'ksh93', b'csh', b'tcsh', b'ash'):
        return None
    if fields[2] != fields[5] or int(fields[3]) != pid:
        return None  # not the foreground login shell
    # A login script can start tmux before Bash enables job control.
    # Its waiting shell still belongs to the foreground process group.
    # A child sharing that group and PTY means the shell is not a safe
    # source of cwd. Fall through to the connection-bound client lookup.
    if any(child[4] == fields[4] and child[2] == fields[5]
           for _, _, child in tty_children(pid)):
        return None
    path = os.readlink(b'/proc/%d/cwd' % pid)
    if (not path.startswith(b'/') or len(path) > 4096 or path.endswith(b' (deleted)') or
            any(unicodedata.category(c) in ('Cc', 'Cf') for c in path.decode('utf-8'))):
        return None
    return pid, path


def lookup():
    worker = login(os.getpid())
    if not worker or not os.environ.get('SSH_CONNECTION'):
        return 'unbound'
    if sys.argv[1:] == ['preview']:
        direct = shell_path(worker)
        if direct:
            if direct != shell_path(worker):
                return 'changed'
            return 'shell ' + base64.b64encode(direct[1]).decode('ascii')
    matches = attached(worker)
    if len(matches) != 1:
        return 'ambiguous' if matches else 'unbound'
    server, client, pane = matches[0]
    result = tm('display-message', '-p', '-t', pane.decode('ascii'),
                '#{pid} #{pane_id} #{pane_current_path}')
    prefix = server + b' ' + pane + b' '
    if not result.startswith(prefix) or not result.endswith(b'\n'):
        return 'changed'
    path = result[len(prefix):-1]
    if (not path.startswith(b'/') or len(path) > 4096 or
            any(unicodedata.category(c) in ('Cc', 'Cf') for c in path.decode('utf-8'))):
        return 'invalid'
    if attached(worker) != matches:
        return 'changed'
    return ' '.join(x.decode('ascii') for x in
                    (server, client, pane, base64.b64encode(path)))


try:
    answer = lookup()
except (OSError, ValueError, IndexError, subprocess.SubprocessError):
    answer = 'unavailable'
if answer.startswith('shell '):
    print('PW-CWD-1 ' + answer[6:])
else:
    print('PW-PANE-1 ' + answer)
