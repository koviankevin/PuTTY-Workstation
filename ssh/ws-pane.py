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


def attached(worker, geometry=False):
    fmt = '#{pid} #{client_pid} #{pane_id}'
    if geometry:
        fmt += (' #{window_id} #{client_width} #{client_height} #{window_width}'
                ' #{window_height} #{status-position} #{window_zoomed_flag} #{status}')
    rows = tm('list-clients', '-F', fmt)
    matches = []
    for row in rows.splitlines():
        fields = row.split()
        if len(fields) < 3 or not re.fullmatch(rb'\d+ \d+ %\d+', b' '.join(fields[:3])):
            continue
        try:
            same = login(int(fields[1])) == worker
        except (OSError, ValueError, IndexError):
            continue
        if same:
            matches.append(tuple(fields))
    return matches


def clicked_pane(worker, cols, rows, left, width, first, clicked):
    clients = attached(worker, True)
    if len(clients) != 1:
        raise ValueError()
    server, client, active, window, cw, ch, ww, wh, position, zoom, status = clients[0]
    bars = {b'on': 1, b'off': 0}.get(status)
    if bars is None and re.fullmatch(rb'[0-5]', status):
        bars = int(status)
    if (bars is None or position not in (b'top', b'bottom') or zoom != b'0' or
            not re.fullmatch(rb'@\d+', window) or
            (int(cw), int(ch), int(ww), int(wh)) != (cols, rows, cols, rows-bars)):
        raise ValueError()
    offset = bars if position == b'top' else 0
    # An inactive pane can be clicked. Never switch focus to query it.
    panes = tm('list-panes', '-t', window.decode('ascii'), '-F',
               '#{pid} #{window_id} #{pane_id} #{pane_left} #{pane_top} '
               '#{pane_width} #{pane_height} #{pane_in_mode}')
    matches = []
    for entry in panes.splitlines():
        pid, win, pane, x, y, w, h, mode = entry.split()
        top = int(y) + offset
        if (pid == server and win == window and re.fullmatch(rb'%\d+', pane)
                and mode == b'0' and (int(x), int(w)) == (left, width)
                and top <= first <= clicked < top+int(h)):
            matches.append((pane.decode('ascii'), top, int(h)))
    if len(matches) != 1:
        raise ValueError()
    return clients, matches[0]


def url_lookup():
    args = sys.stdin.buffer.readline(80)
    if not re.fullmatch(rb'(?:[0-9]{1,5} ){6}[0-9]{1,5}\n', args):
        raise ValueError()
    cols, rows, left, width, first, clicked, skip = map(int, args.split())
    worker = login(os.getpid())
    if (not worker or not os.environ.get('SSH_CONNECTION') or not 8 <= width < cols <= 4096
            or left+width > cols or not first <= clicked < rows <= 4096 or skip > width*4):
        raise ValueError()
    coords = (worker, cols, rows, left, width, first, clicked)
    before = clicked_pane(*coords)
    pane, top, height = before[1]
    start = first-top
    end = min(height-1, start+4096//width+2)
    # Only visible rows in this pane. -J preserves hard line breaks. No
    # tmux paste buffer, history, other pane content or terminal keystrokes.
    data = tm('capture-pane', '-p', '-J', '-t', pane, '-S', str(start), '-E', str(end))
    line = data.split(b'\n', 1)[0].decode('utf-8')
    tail = line.encode('utf-16-le')[2*skip:].decode('utf-16-le')
    link = re.match(r'https?://[^\s\\]+', tail, re.IGNORECASE)
    if not link or len(link[0]) > 4096 or clicked_pane(*coords) != before:
        raise ValueError()
    return base64.b64encode(link[0].encode('utf-8')).decode('ascii')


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
    if sys.argv[1:] == ['url']:
        print('PW-URL-1 ' + url_lookup())
        sys.exit(0)
    answer = lookup()
except (OSError, ValueError, IndexError, subprocess.SubprocessError):
    answer = 'unavailable'
if answer.startswith('shell '):
    print('PW-CWD-1 ' + answer[6:])
else:
    print('PW-PANE-1 ' + answer)
