# ws-pane-v1
"""One read-only lookup for the SSH transport running this exec channel."""
import base64
import hashlib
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


def pane_view(worker, cols=None, rows=None):
    clients = attached(worker, True)
    if len(clients) != 1:
        raise ValueError()
    server, client, active, window, cw, ch, ww, wh, position, zoom, status = clients[0]
    if cols is None:
        cols, rows = int(cw), int(ch)
    bars = {b'on': 1, b'off': 0}.get(status)
    if bars is None and re.fullmatch(rb'[0-5]', status):
        bars = int(status)
    if (bars is None or position not in (b'top', b'bottom') or zoom not in (b'0', b'1') or
            not re.fullmatch(rb'@\d+', window) or
            (int(cw), int(ch), int(ww), int(wh)) != (cols, rows, cols, rows-bars)):
        raise ValueError()
    offset = bars if position == b'top' else 0
    # An inactive pane can be clicked. Never switch focus to query it.
    panes = tm('list-panes', '-t', window.decode('ascii'), '-F',
               '#{pid} #{window_id} #{pane_id} #{pane_left} #{pane_top} '
               '#{pane_width} #{pane_height} #{pane_in_mode}')
    visible = []
    for entry in panes.splitlines():
        pid, win, pane, x, y, w, h, mode = entry.split()
        top = int(y) + offset
        if (pid == server and win == window and re.fullmatch(rb'%\d+', pane)
                and (zoom == b'0' or pane == active) and mode == b'0'):
            visible.append((pane.decode('ascii'), int(x), top, int(w), int(h)))
    return clients[0], visible


def clicked_pane(worker, cols, rows, left, width, first, clicked):
    client, visible = pane_view(worker, cols, rows)
    matches = []
    for pane, x, top, w, h in visible:
        # A file drop has a point, including over empty cells. Text picks
        # additionally require an exact match for the captured rectangle.
        horizontal = (x <= left < x+w if width is None else (x, w) == (left, width))
        if horizontal and top <= first <= clicked < top+h:
            matches.append((pane, top, h))
    if len(matches) != 1:
        raise ValueError()
    return client, matches[0]


def pane_map():
    worker = login(os.getpid())
    if not worker or not os.environ.get('SSH_CONNECTION'):
        raise ValueError()
    client, panes = pane_view(worker)
    if not 1 <= len(panes) <= 128:
        raise ValueError()
    head = b' '.join((client[0], client[1], client[3], client[4], client[5]))
    lines = ['PW-MAP-1 ' + head.decode('ascii')]
    for pane, x, top, w, h in panes:
        path = pane_path(client[0], pane.encode('ascii'))
        lines.append('%s %d %d %d %d %s' % (pane, x, top, w, h,
                     base64.b64encode(path).decode('ascii')))
    if pane_view(worker) != (client, panes):
        raise ValueError()
    return '\n'.join(lines) + '\n'


def pick_coordinates():
    args = sys.stdin.buffer.readline(80)
    if not re.fullmatch(rb'(?:[0-9]{1,5} ){6}[0-9]{1,5}\n', args):
        raise ValueError()
    cols, rows, left, width, first, clicked, extra = map(int, args.split())
    worker = login(os.getpid())
    if (not worker or not os.environ.get('SSH_CONNECTION') or not 1 <= width <= cols <= 4096
            or left+width > cols or not first <= clicked < rows <= 4096):
        raise ValueError()
    return worker, cols, rows, left, width, first, clicked, extra


def url_lookup():
    worker, cols, rows, left, width, first, clicked, skip = pick_coordinates()
    if not 8 <= width < cols or skip > width*4:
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


def pane_path(server, pane):
    result = tm('display-message', '-p', '-t', pane.decode('ascii'),
                '#{pid} #{pane_id} #{pane_in_mode} #{pane_current_path}')
    prefix = server + b' ' + pane + b' 0 '
    if not result.startswith(prefix) or not result.endswith(b'\n'):
        raise ValueError()
    path = result[len(prefix):-1]
    if (not path.startswith(b'/') or len(path) > 4096 or
            any(unicodedata.category(c) in ('Cc', 'Cf') for c in path.decode('utf-8'))):
        raise ValueError()
    return path


def file_lookup():
    worker, cols, rows, left, width, first, clicked, last = pick_coordinates()
    limit = 4096//width+2
    if not clicked <= last < rows or max(clicked-first, last-clicked) > limit:
        raise ValueError()
    # The snapshot can extend beyond the top or bottom of a stacked pane.
    coords = (worker, cols, rows, left, width, clicked, clicked)
    before = clicked_pane(*coords)
    pane, top, height = before[1]
    target = before[0][0], pane.encode('ascii')
    directory = pane_path(*target)
    start, end = max(0, first-top), min(height-1, last-top)

    def capture(row):
        return tm('capture-pane', '-p', '-J', '-t', pane, '-S', str(row), '-E', str(end))

    # Count real newlines back from the same end row. This locates the
    # clicked logical line even when identical filenames repeat on screen.
    screen = capture(start)
    tail = screen if start == clicked-top else capture(clicked-top)
    if not tail or not screen.endswith(tail):
        raise ValueError()
    prefix = screen[:len(screen)-len(tail)].rsplit(b'\n', 1)[-1]
    line = (prefix + tail.split(b'\n', 1)[0]).rstrip(b' ')
    if (not line or len(line) > 65536 or pane_path(*target) != directory or
            clicked_pane(*coords) != before):
        raise ValueError()
    # Keep the terminal text on its own host. Windows checks the digest
    # against the original rectangle before reusing its file token parser.
    def units(data):
        return len(data.decode('utf-8').encode('utf-16-le'))//2
    return '%d %d %s %s' % (units(prefix), units(line), hashlib.sha256(line).hexdigest(),
                            base64.b64encode(directory).decode('ascii'))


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


def drop_lookup(worker):
    args = sys.stdin.buffer.readline(32)
    if not re.fullmatch(rb'(?:[0-9]{1,4} ){3}[0-9]{1,4}\n', args):
        raise ValueError()
    cols, rows, x, y = map(int, args.split())
    if not (x < cols <= 4096 and y < rows <= 4096):
        raise ValueError()
    coords = (worker, cols, rows, x, None, y, y)
    before = clicked_pane(*coords)
    server, client, active = before[0][:3]
    pane = before[1][0].encode('ascii')
    directory = pane_path(server, pane)
    if clicked_pane(*coords) != before:
        raise ValueError()
    # Only the focused pane can receive the optional terminal paste.
    return b' '.join((b'1' if pane == active else b'0', server, client, pane,
                      base64.b64encode(directory))).decode('ascii')


def lookup():
    worker = login(os.getpid())
    if not worker or not os.environ.get('SSH_CONNECTION'):
        return 'unbound'
    if sys.argv[1:] in (['preview'], ['drop']):
        direct = shell_path(worker)
        if direct:
            if direct != shell_path(worker):
                return 'changed'
            return 'shell ' + base64.b64encode(direct[1]).decode('ascii')
    if sys.argv[1:] == ['drop']:
        return 'drop ' + drop_lookup(worker)
    matches = attached(worker)
    if len(matches) != 1:
        return 'ambiguous' if matches else 'unbound'
    server, client, pane = matches[0]
    path = pane_path(server, pane)
    if attached(worker) != matches:
        return 'changed'
    return ' '.join(x.decode('ascii') for x in
                    (server, client, pane, base64.b64encode(path)))


def workspace_location():
    """Only identify the foreground shell or the client on this SSH transport."""
    worker = login(os.getpid())
    if not worker or not os.environ.get('SSH_CONNECTION'):
        raise ValueError()
    direct = shell_path(worker)
    if direct:
        if shell_path(worker) != direct:
            raise ValueError()
        return base64.b64encode(direct[1]).decode('ascii') + ':'
    matches = attached(worker)
    if len(matches) != 1:
        raise ValueError()
    server, client, pane = matches[0]
    def session():
        rows = tm('list-clients', '-F', '#{pid} #{client_pid} #{pane_id} #{session_name}')
        prefix = b' '.join((server, client, pane, b''))
        names = [row[len(prefix):] for row in rows.splitlines() if row.startswith(prefix)]
        if len(names) != 1 or not re.fullmatch(rb'[a-zA-Z0-9_][a-zA-Z0-9_-]{0,63}', names[0]):
            raise ValueError()
        return names[0].decode('ascii')
    name = session()
    path = pane_path(server, pane)
    if attached(worker) != matches or session() != name:
        raise ValueError()
    return base64.b64encode(path).decode('ascii') + ':' + name


def search_binding():
    worker = login(os.getpid())
    if not worker or not os.environ.get('SSH_CONNECTION'):
        raise ValueError()
    clients = attached(worker)
    if len(clients) != 1:
        raise ValueError()
    server, client, pane = clients[0]
    prefix = server + b' ' + client + b' ' + pane + b' '
    rows = tm('list-clients', '-F', '#{pid} #{client_pid} #{pane_id} #{session_id}')
    session, = [line[len(prefix):] for line in rows.splitlines() if line.startswith(prefix)]
    if not re.fullmatch(rb'\$\d+', session):
        raise ValueError()
    return server, client, session, pane


def search_panes():
    # Enumerate only the session attached to this SSH connection. The query is
    # sent on stdin. No terminal input, hooks, shell interpolation or buffers.
    request = sys.stdin.buffer.readline(4098).rstrip(b'\n')
    before = search_binding()
    server, client, session, active = before
    target = session.decode('ascii')
    rows = tm('list-panes', '-s', '-t', target, '-F',
              '#{pid} #{session_id} #{window_id} #{pane_id} #{pane_pid} '
              '#{window_index} #{pane_index} #{pane_in_mode}')
    panes = []
    for line in rows.splitlines():
        if not re.fullmatch(rb'\d+ \$\d+ @\d+ %\d+ \d+ \d+ \d+ [01]', line):
            raise ValueError()
        pid, sid, win, pane, proc, wi, pi, mode = line.split()
        if sid != session or pid != server:
            raise ValueError()
        token = b' '.join([server, client, session, win, pane, proc])
        panes.append((token, pane, wi, pi, mode))
    if request.startswith(b'focus '):
        token = request[6:]
        hit, = [p for p in panes if p[0] == token]
        if hit[4] != b'0' or any(p[1] == active and p[4] != b'0' for p in panes):
            raise ValueError()
        if before != search_binding():
            raise ValueError()
        # Both targets are exact identifiers from the fresh, validated listing.
        tm('select-window', '-t', target + ':' + token.split()[3].decode('ascii'),
           ';', 'select-pane', '-t', hit[1].decode('ascii'))
        if search_binding() != (server, client, session, hit[1]):
            raise ValueError()
        return b'PW-FOCUS-1\n'
    if request == b'overview':
        result, skipped = [], 0
        for token, pane, wi, pi, mode in panes[:64]:
            if mode != b'0':
                skipped += 1
                continue
            try:
                ident = pane.decode('ascii')
                raw = tm('display-message', '-p', '-t', ident,
                         '#{pane_pid}\n#{pane_current_command}\n#{pane_current_path}')
                proc, cmd, cwd = raw.rstrip(b'\n').split(b'\n')
                if proc != token.split()[-1]:
                    raise ValueError()
                screen = tm('capture-pane', '-p', '-J', '-t', ident, '-S', '-0', '-E', '-')
                summary = next((line.strip() for line in reversed(screen.splitlines()) if line.strip()), b'')
                def clean(value, limit):
                    text = value.decode('utf8', 'replace')
                    return ''.join(c for c in text if c.isprintable())[:limit]
                label = ('\u25cf ' if pane == active else '') + clean(cmd, 40) + '    ' + clean(cwd, 190)
                label += '    \u00b7    ' + clean(summary, 120)
                result.append(b' '.join([token, wi, pi, base64.b64encode(label.encode())]))
            except (ValueError, subprocess.SubprocessError):
                skipped += 1
        if before != search_binding():
            raise ValueError()
        header = ('PW-PANES-1 %d %d %d\n' % (min(64, len(panes)), skipped, len(panes) > 64)).encode()
        return header + b'\n'.join(result)
    if not request.startswith(b'find '):
        raise ValueError()
    query = base64.b64decode(request[5:], validate=True).decode('utf8').casefold()
    if not query.strip() or len(query) > 768 or any(ord(c) < 32 for c in query):
        raise ValueError()
    result, skipped, clipped = [], 0, len(panes) > 64
    for token, pane, wi, pi, mode in panes[:64]:
        if mode != b'0':
            skipped += 1
            continue
        try:
            raw = tm('capture-pane', '-p', '-J', '-t', pane.decode('ascii'),
                     '-S', '-5000', '-E', '-')
        except subprocess.SubprocessError:
            skipped += 1
            continue
        if len(raw) > 2 * 1024 * 1024:
            raw = raw[-2 * 1024 * 1024:]
            clipped = True
        hits = 0
        for line in reversed(raw.decode('utf8', 'replace').splitlines()):
            pos = line.casefold().find(query)
            if pos < 0:
                continue
            if hits >= 32 or len(result) >= 180:
                clipped = True
                break
            snippet = line[max(0, pos-60):pos+130].encode('utf8')
            result.append(b' '.join([token, wi, pi, base64.b64encode(snippet)]))
            hits += 1
    if before != search_binding():
        raise ValueError()
    header = ('PW-PANES-1 %d %d %d\n' % (min(64, len(panes)), skipped, clipped)).encode()
    return header + b'\n'.join(result)


def history():
    worker = login(os.getpid())
    if not worker or not os.environ.get('SSH_CONNECTION'):
        raise ValueError()
    clients = attached(worker)
    if len(clients) != 1:
        raise ValueError()
    server, _, pane = clients[0]
    cwd = pane_path(server, pane)
    data = tm('capture-pane', '-p', '-J', '-t', pane.decode('ascii'),
              '-S', '-5000', '-E', '-')
    if attached(worker) != clients or pane_path(server, pane) != cwd:
        raise ValueError()
    # Drop a truncated first line rather than turning its suffix into a path.
    if len(data) > 240 * 1024:
        data = data[-240 * 1024:].partition(b'\n')[2]
    return b'PW-HISTORY-1 ' + pane + b' ' + base64.b64encode(cwd) + b'\n' + data


def pane_main():
    try:
        if sys.argv[1:] == ['panes']:
            sys.stdout.buffer.write(search_panes())
            return
        if sys.argv[1:] == ['history']:
            sys.stdout.buffer.write(history())
            return
        if sys.argv[1:] == ['workspace']:
            print('PW-RETURN-1 ' + workspace_location())
            return
        if sys.argv[1:] == ['map']:
            print(pane_map(), end='')
            return
        if sys.argv[1:] == ['file']:
            print('PW-FILE-1 ' + file_lookup())
            return
        if sys.argv[1:] == ['url']:
            print('PW-URL-1 ' + url_lookup())
            return
        answer = lookup()
    except (OSError, ValueError, IndexError, subprocess.SubprocessError):
        answer = 'unavailable'
    if answer.startswith('shell '):
        print('PW-CWD-1 ' + answer[6:])
    elif answer.startswith('drop '):
        print('PW-DROP-1 ' + answer[5:])
    else:
        print('PW-PANE-1 ' + answer)


if sys.argv[1:] != ['copy']:
    pane_main()
