# ws-copy-v1. Appended only to the fixed ws-pane query for a confirmed
# remote copy. Request data and flow control use stdin, never shell syntax.
import contextlib
import shlex
import stat
import time


class CopyStop(Exception):
    pass


@contextlib.contextmanager
def directory(path):
    # Walk every component without following symlinks. Open descriptors
    # anchor creation and publication even if a parent is renamed.
    flags = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW
    fd = os.open(b'/', flags)
    try:
        if path != b'/':
            for segment in path[1:].split(b'/'):
                if segment in (b'', b'.', b'..'):
                    raise CopyStop('path')
                child = os.open(segment, flags, dir_fd=fd)
                os.close(fd)
                fd = child
        yield fd
    finally:
        os.close(fd)


def info(fd, name):
    try:
        return os.stat(name, dir_fd=fd, follow_symlinks=False)
    except FileNotFoundError:
        return None


def stamp(st):
    if st is not None:
        return st.st_dev, st.st_ino, st.st_mode, st.st_size, st.st_mtime_ns, st.st_ctime_ns


class RemoteCopy:
    def __init__(self):
        self.plan = []
        self.count = self.total = self.sent = self.done = 0
        self.skipped = self.renamed = self.replaced = 0
        self.next_report = 0
        self.used = set()

    def progress(self, phase, force=False):
        if force or time.monotonic() >= self.next_report:
            print('PW-MORE-1', phase, self.count, self.done, self.sent, self.total, flush=True)
            if sys.stdin.buffer.readline(3) != b'+\n':
                raise CopyStop('cancel')
            self.next_report = time.monotonic() + .12

    def checksum(self, parent, name, before):
        fd = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=parent)
        digest = hashlib.sha256()
        with os.fdopen(fd, 'rb') as stream:
            if stamp(os.fstat(fd)) != stamp(before):
                raise CopyStop('changed')
            for chunk in iter(lambda: stream.read(1024*1024), b''):
                self.progress('scan')
                digest.update(chunk)
            if stamp(os.fstat(fd)) != stamp(before) or stamp(info(parent, name)) != stamp(before):
                raise CopyStop('changed')
        return digest.digest()

    def smart_target(self, parent, name, dest, before):
        # Only merge real directories. Never replace a differing file.
        folder, leaf = os.path.split(dest)
        if folder not in self.parents:
            return dest  # the new parent will be created exclusively
        with directory(folder) as out:
            if stamp(os.fstat(out))[:2] != self.parents[folder]:
                raise CopyStop('changed')
            old = info(out, leaf)
            if old is not None and dest not in self.used:
                if stat.S_ISDIR(before.st_mode) and stat.S_ISDIR(old.st_mode):
                    self.parents[dest] = stamp(old)[:2]
                    self.used.add(dest)
                    return dest
            stem, ext = (leaf, b'') if stat.S_ISDIR(before.st_mode) else os.path.splitext(leaf)
            n = 1
            digest = None
            while old is not None or dest in self.used:
                self.progress('scan')
                if (old is not None and stat.S_ISREG(before.st_mode)
                        and stat.S_ISREG(old.st_mode) and before.st_size == old.st_size):
                    if digest is None:
                        digest = self.checksum(parent, name, before)
                    if digest == self.checksum(out, leaf, old):
                        self.skipped += 1
                        return None
                n += 1
                leaf = stem + b' (%d)' % n + ext
                dest = os.path.join(folder, leaf)
                old = info(out, leaf)
            self.renamed += int(n > 1)
            self.used.add(dest)
            return dest

    def scan(self, parent, name, source, dest, before, old=None, depth=0):
        self.count += 1
        if self.count > 10000 or depth > 50:
            raise CopyStop('limit')
        self.progress('scan')
        if self.smart and (stat.S_ISREG(before.st_mode) or stat.S_ISDIR(before.st_mode)):
            dest = self.smart_target(parent, name, dest, before)
            if dest is None:
                return
        if stat.S_ISREG(before.st_mode):
            self.total += before.st_size
            self.plan.append((source, dest, before, old))
        elif stat.S_ISDIR(before.st_mode):
            if dest not in self.parents:
                self.plan.append((source, dest, before, None))
            fd = os.open(name, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=parent)
            try:
                if stamp(os.fstat(fd)) != stamp(before):
                    raise CopyStop('changed')
                with os.scandir(fd) as listing:
                    for entry in listing:
                        leaf = os.fsencode(entry.name)
                        self.scan(fd, leaf, os.path.join(source, leaf), os.path.join(dest, leaf),
                                  entry.stat(follow_symlinks=False), depth=depth+1)
            finally:
                os.close(fd)
        else:
            self.skipped += 1

    def prepare(self, target, roots, policy):
        self.smart = policy == 'smart'
        used = set()
        checked = {}
        originals = set()
        with directory(target) as out:
            self.parents = {target: stamp(os.fstat(out))[:2]}
            for source, size in roots:
                parent, name = os.path.split(source)
                with directory(parent) as fd:
                    st = info(fd, name)
                    if st is None or not (stat.S_ISDIR(st.st_mode) if size == 'd' else
                                          stat.S_ISREG(st.st_mode) and str(st.st_size) == size):
                        raise CopyStop('changed')
                    originals.add(stamp(st)[:2])
                    checked[source] = stamp(st)
                    if size == 'd' and (target == source or target.startswith(source+b'/')):
                        raise CopyStop('recursive')
            for source, size in roots:
                parent, name = os.path.split(source)
                with directory(parent) as fd:
                    src = info(fd, name)
                    if stamp(src) != checked[source]:
                        raise CopyStop('changed')
                    if stamp(os.fstat(fd))[:2] == self.parents[target]:
                        self.skipped += 1
                        continue
                    if self.smart:
                        self.scan(fd, name, source, os.path.join(target, name), src)
                        continue
                    dest = name
                    old = info(out, dest)
                    if old is not None or dest in used:
                        if policy == 'skip':
                            self.skipped += 1
                            continue
                        if policy == 'replace' and dest not in used:
                            if (size == 'd' or not stat.S_ISREG(old.st_mode)
                                    or stamp(old)[:2] in originals):
                                self.skipped += 1
                                continue
                        else:
                            stem, ext = (name, b'') if size == 'd' else os.path.splitext(name)
                            number = 2
                            while dest in used or info(out, dest) is not None:
                                self.progress('scan')
                                dest = stem + b' (%d)' % number + ext
                                number += 1
                            old = None
                            self.renamed += 1
                    used.add(dest)
                    self.scan(fd, name, source, os.path.join(target, dest), src, old)
        for _, _, st, _ in self.plan:
            if stat.S_ISDIR(st.st_mode) and stamp(st)[:2] == self.parents[target]:
                raise CopyStop('recursive')

    def write_file(self, parent, name, out, leaf, before, old):
        tmp = b'.pw-copy-' + os.urandom(16).hex().encode('ascii') + b'.part'
        src = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=parent)
        with os.fdopen(src, 'rb') as reader:
            if stamp(os.fstat(src)) != stamp(before):
                raise CopyStop('changed')
            dest = os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW,
                           0o600, dir_fd=out)
            try:
                with os.fdopen(dest, 'wb') as writer:
                    remaining = before.st_size
                    while remaining:
                        self.progress('copy')
                        buf = reader.read(min(remaining, 1024*1024))
                        if not buf:
                            raise CopyStop('changed')
                        writer.write(buf)
                        remaining -= len(buf)
                        self.sent += len(buf)
                    writer.flush()
                    os.fchmod(dest, 0o600 | (before.st_mode & 0o100))
                if stamp(os.fstat(src)) != stamp(before):
                    raise CopyStop('changed')
                self.progress('copy')
                if old is None:
                    # A racing destination must never be overwritten by rename/skip.
                    os.link(tmp, leaf, src_dir_fd=out, dst_dir_fd=out, follow_symlinks=False)
                else:
                    if stamp(info(out, leaf)) != stamp(old):
                        raise CopyStop('changed')
                    os.replace(tmp, leaf, src_dir_fd=out, dst_dir_fd=out)
                    tmp = None
                    self.replaced += 1
            finally:
                if tmp is not None:
                    os.unlink(tmp, dir_fd=out)

    def execute(self):
        self.progress('copy', True)
        for source, dest, before, old in self.plan:
            self.progress('copy')
            parent, name = os.path.split(source)
            target, leaf = os.path.split(dest)
            with directory(parent) as fd, directory(target) as out:
                if (stamp(os.fstat(out))[:2] != self.parents[target] or
                        stamp(info(fd, name)) != stamp(before)):
                    raise CopyStop('changed')
                if stat.S_ISDIR(before.st_mode):
                    os.mkdir(leaf, 0o700, dir_fd=out)
                    self.parents[dest] = stamp(info(out, leaf))[:2]
                else:
                    self.write_file(fd, name, out, leaf, before, old)
            self.done += 1

    def run(self):
        request = sys.stdin.buffer.readline(262144)
        if not request.endswith(b'\n'):
            raise CopyStop('path')
        digest, dest, policy, *args = request.decode('ascii').split()
        folder = None
        if args and args[0].startswith('to:'):
            folder = base64.b64decode(args.pop(0)[3:], validate=True)
        if policy not in ('rename', 'skip', 'replace', 'smart', 'insert') or not 1 <= len(args) <= 32:
            raise CopyStop('path')
        view = pane_map()
        if hashlib.sha256(view.encode('ascii')).hexdigest() != digest:
            raise CopyStop('pane')
        panes = {row.split()[0]: base64.b64decode(row.split()[-1], validate=True)
                 for row in view.splitlines()[1:]}
        if dest not in panes:
            raise CopyStop('pane')
        roots = []
        for arg in args:
            size, encoded = arg.split(':', 1)
            source = base64.b64decode(encoded, validate=True)
            if (not source.startswith(b'/') or len(source) > 4096 or
                    any(p in (b'', b'.', b'..') for p in source.split(b'/')[1:]) or
                    any(unicodedata.category(c) in ('Cc', 'Cf') for c in source.decode('utf-8'))):
                raise CopyStop('path')
            roots.append((source, size))
        if policy == 'insert':
            # Literal text goes only to the still-bound pane, with no Enter.
            text = ' '.join(shlex.quote(p.decode('utf-8')) for p, _ in roots)
            if folder or len(text.encode('utf-8')) > 8192 or view != pane_map():
                raise CopyStop('pane')
            tm('send-keys', '-t', dest, '-l', '--', text)
            return
        target = folder if folder is not None else panes[dest]
        if not target.startswith(b'/') or len(target) > 4096 or b'\x00' in target:
            raise CopyStop('path')
        self.prepare(target, roots, policy)
        if view != pane_map():
            raise CopyStop('pane')
        self.execute()


def copy_main():
    job = RemoteCopy()
    result = 'ok'
    try:
        job.run()
    except CopyStop as exc:
        result = str(exc)
    except (ValueError, OSError, IndexError, subprocess.SubprocessError):
        result = 'failed'
    print('PW-COPY-1', result, job.done, job.skipped, job.renamed, job.replaced, flush=True)


if __name__ == '__main__' and sys.argv[1:] == ['copy']:
    copy_main()
