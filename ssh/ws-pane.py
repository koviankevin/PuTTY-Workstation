# ws-pane-v1
"""One read-only lookup for the SSH transport running this exec channel."""
import base64
import os
import re
import subprocess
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


def lookup():
    worker = login(os.getpid())
    if not worker or not os.environ.get('SSH_CONNECTION'):
        return 'unbound'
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
print('PW-PANE-1 ' + answer)
