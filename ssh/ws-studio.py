# ws-studio-v1
"""Receive one bounded JSON array via SSH stdin."""
import base64
import hashlib
import json
import os
import signal
import subprocess
import sys
from contextlib import contextmanager
import difflib
import fcntl
import re
import stat
import uuid
import fnmatch
import time
import unicodedata



def fail(*unused):
    raise TimeoutError()


MAX_TEXT = 112 * 1024


class Refused(Exception):
    pass


def check(ok, message="invalid"):
    if not ok:
        raise Refused(message)


def absolute(path):
    check(isinstance(path, str) and path and not path.startswith("~")
          and not re.search(r"[\x00-\x1f\x7f]", path))
    return os.path.abspath(path)


def raw_text(blob):
    check(len(blob) <= MAX_TEXT, "large")
    s = blob.decode("utf-8")
    check(not re.search(r"[\x00-\x08\x0b\x0c\x0e-\x1f\x7f]", s), "binary")
    check("\r" not in s.replace("\r\n", "") and
          ("\r" not in s or "\n" not in s.replace("\r\n", "")), "mixed")
    return s


def edit_token(data, st):
    return hashlib.sha256(data + repr((st.st_dev, st.st_ino, st.st_ctime_ns)).encode()).hexdigest()


def edit(action, path, expected="", replacement=""):
    parent, name = os.path.split(absolute(path))
    check(name and action in ("open", "preview", "write"))
    # Pin the parent directory. Avoid symlinks, FIFOs, ACLs and hard links.
    with directory_fd(parent) as d:
        fd = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=d)
        with os.fdopen(fd, "rb") as original:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            st = os.fstat(fd)
            check(stat.S_ISREG(st.st_mode) and st.st_nlink == 1 and st.st_uid == os.geteuid()
                  and st.st_mode & 0o200 and not st.st_mode & 0o7000 and
                  not os.listxattr(fd), "unsupported")
            check(st.st_size <= MAX_TEXT, "large")
            data = original.read(MAX_TEXT+1)
            before = raw_text(data)
            token = edit_token(data, st)
            if action == "open":
                check(not before.startswith("\ufeff\ufeff"), "binary")
                return dict(key=token, path=os.path.join(os.path.realpath(parent), name), text=base64.b64encode(data).decode())
            check(expected == token, "conflict")
            new = base64.b64decode(replacement, validate=True)
            after = raw_text(new)
            check(not after.startswith("\ufeff\ufeff"), "binary")
            if action == "preview":
                patch = "".join(difflib.unified_diff(before.splitlines(True), after.splitlines(True),
                                                   "original", "edited"))
                # Avoid ambiguous output when the final line has no terminator.
                if not before.endswith("\n") or not after.endswith("\n"):
                    patch = "\n".join(difflib.unified_diff(before.split("\n"), after.split("\n"),
                                                          "original", "edited", lineterm=""))
                check(not re.search(r"[\u202a-\u202e\u2066-\u2069]", patch), "binary")
                check(len(patch.splitlines()) < 2999 and
                      all(len(line.encode("utf-16-le")) <= 3180 for line in patch.splitlines()), "large")
                return dict(text=patch)
            temp = ".pw-edit-" + uuid.uuid4().hex
            out = os.open(temp, os.O_CREAT | os.O_EXCL | os.O_RDWR, 0o600, dir_fd=d)
            try:
                with os.fdopen(out, "w+b") as stream:
                    fcntl.flock(out, fcntl.LOCK_EX | fcntl.LOCK_NB)
                    stream.write(new)
                    stream.flush()
                    if os.fstat(out).st_gid != st.st_gid:
                        os.fchown(out, -1, st.st_gid)
                    os.fchmod(out, stat.S_IMODE(st.st_mode))
                    os.fsync(out)
                    stream.seek(0)
                    check(stream.read(MAX_TEXT+1) == new, "conflict")
                    now = os.stat(name, dir_fd=d, follow_symlinks=False)
                    check(os.path.samestat(st, now) and now.st_ctime_ns == st.st_ctime_ns
                          and os.path.samestat(os.stat(parent), os.fstat(d)), "conflict")
                    check(os.path.samestat(os.stat(temp, dir_fd=d, follow_symlinks=False),
                                            os.fstat(out)), "conflict")
                    os.replace(temp, name, src_dir_fd=d, dst_dir_fd=d)
                    temp = None
                    saved = os.fstat(out)
                    check(os.path.samestat(saved, os.stat(name, dir_fd=d, follow_symlinks=False)), "conflict")
            finally:
                if temp:
                    os.unlink(temp, dir_fd=d)
            return dict(text="saved", key=edit_token(new, saved), detail=hashlib.sha256(new).hexdigest())


@contextmanager
def directory_fd(path):
    fd = os.open(path, os.O_DIRECTORY | os.O_RDONLY)
    try:
        yield fd
    finally:
        os.close(fd)


def inspect_token(op, path, value):
    if op == "process":
        check(re.fullmatch("[1-9][0-9]{0,8}", value))
        text = subprocess.check_output(["ps", "-p", value, "-o", "pid,ppid,user,etime,pcpu,pmem,stat,comm"],
                                       stdin=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        return dict(text=text.decode() if isinstance(text, bytes) else text)


def replace_checked(d, parent, dest, part, fd, digest):
    """Replace only the user-approved regular file after checking its digest again."""
    name = os.path.basename(dest)
    check(name != part and re.fullmatch(r"[0-9a-f]{64}", digest))
    old = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=d)
    with os.fdopen(old, "rb") as stream:
        fcntl.flock(old, fcntl.LOCK_EX | fcntl.LOCK_NB)
        st = os.fstat(old)
        check(stat.S_ISREG(st.st_mode) and st.st_nlink == 1 and st.st_uid == os.geteuid()
              and st.st_mode & 0o200 and not st.st_mode & 0o7000 and not os.listxattr(old), "unsupported")
        h = hashlib.sha256()
        for block in iter(lambda: stream.read(1024*1024), b""):
            h.update(block)
        check(h.hexdigest() == digest, "conflict")
        if os.fstat(fd).st_gid != st.st_gid:
            os.fchown(fd, -1, st.st_gid)
        os.fchmod(fd, stat.S_IMODE(st.st_mode))
        try:
            os.fsync(fd)
            now = os.stat(name, dir_fd=d, follow_symlinks=False)
            check(os.path.samestat(st, now) and now.st_ctime_ns == st.st_ctime_ns
                  and os.path.samestat(os.stat(parent), os.fstat(d))
                  and os.path.samestat(os.stat(part, dir_fd=d, follow_symlinks=False), os.fstat(fd)), "conflict")
            os.replace(part, name, src_dir_fd=d, dst_dir_fd=d)
        except BaseException:
            os.fchmod(fd, 0o600)
            raise


def copy_chunk(source, dest, part, token, offset):
    """Same-login copies keep payload bytes on the server. The client verifies
    the existing prefix, final digest and source identity before publishing."""
    source, dest, pos = absolute(source), absolute(dest), int(offset)
    directory = os.path.dirname(dest)
    check(source != dest and pos >= 0 and os.path.realpath(source) == source
          and os.path.realpath(directory) == directory and not os.path.lexists(dest)
          and re.fullmatch(r"\.pw-[a-f0-9]{32}\.part", part))
    with directory_fd(directory) as d:
        src = os.open(source, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(src, "rb") as stream:
            st = os.fstat(src)
            state = repr((st.st_dev, st.st_ino, st.st_size, st.st_ctime_ns))
            check(stat.S_ISREG(st.st_mode) and hashlib.sha256(state.encode()).hexdigest() == token
                  and pos <= st.st_size, "conflict")
            flags = os.O_APPEND if pos else os.O_CREAT | os.O_EXCL
            out = os.open(part, os.O_WRONLY | os.O_NOFOLLOW | os.O_NONBLOCK | flags, 0o600, dir_fd=d)
            with os.fdopen(out, "ab") as target:
                fcntl.flock(out, fcntl.LOCK_EX | fcntl.LOCK_NB)
                temp = os.fstat(out)
                check(stat.S_ISREG(temp.st_mode) and temp.st_nlink == 1 and temp.st_size == pos and
                      temp.st_uid == os.geteuid() and not temp.st_mode & 0o077 and
                      not os.path.samestat(st, temp), "conflict")
                stream.seek(pos)
                count = min(8*1024*1024, st.st_size-pos)
                data = stream.read(count)
                check(len(data) == count and target.write(data) == count, "conflict")
                target.flush()
                check(os.fstat(out).st_size == pos+count, "conflict")
                return dict(stamp=pos+count, detail=token)


def transfer(op, dest, part="", token="", length="", expected=""):
    """Hash regular files, publish verified random parts via exclusive link."""
    dest = absolute(dest)
    parent = os.path.dirname(dest)
    check(parent == os.path.realpath(parent) and os.path.isdir(parent))
    if part:
        check(re.fullmatch(r"\.pw-[a-f0-9]{32}\.part", part))
    name = part or os.path.basename(dest)
    path = os.path.join(parent, name)
    if op == "stage" and part:
        if expected:
            check(transfer("stage", dest)["key"] == expected, "conflict")
        else:
            check(not os.path.lexists(dest), "exists")
        if not os.path.lexists(path):
            return dict(path=dest, stamp=0)
    with directory_fd(parent) as d:
        fd = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=d)
        with os.fdopen(fd,"rb") as f:
            st = os.fstat(fd)
            check(stat.S_ISREG(st.st_mode) and (not part or
                  (st.st_nlink == 1 and st.st_uid == os.geteuid() and not st.st_mode & 0o077)))
            state = repr((st.st_dev, st.st_ino, st.st_size, st.st_ctime_ns))
            identity = hashlib.sha256(state.encode()).hexdigest()
            if op == "publish":
                check(part and identity == token and int(length) == st.st_size, "conflict")
                os.fsync(fd)
                check(os.stat(name,dir_fd=d,follow_symlinks=False).st_ctime_ns == st.st_ctime_ns
                      and os.path.samestat(st,os.stat(name,dir_fd=d,follow_symlinks=False)), "conflict")
                if expected:
                    replace_checked(d, parent, dest, name, fd, expected)
                    return dict(text="saved")
                os.link(name, os.path.basename(dest), src_dir_fd=d, dst_dir_fd=d, follow_symlinks=False)
                os.unlink(name, dir_fd=d)
                return dict(text="saved")
            count = st.st_size
            if op in ("prefix", "unchanged"):
                check(not part and token == identity, "conflict")
                count = int(length)
                check(0 <= count <= st.st_size, "conflict")
                if op == "unchanged":
                    check(count == st.st_size, "conflict")
                    return dict(detail=identity, stamp=count)
            h = hashlib.sha256()
            left = count
            while left:
                block = f.read(min(1024*1024, left))
                check(block, "conflict")
                h.update(block)
                left -= len(block)
            check(os.fstat(fd).st_ctime_ns == st.st_ctime_ns and
                  os.path.samestat(st, os.stat(name, dir_fd=d, follow_symlinks=False)), "conflict")
            return dict(path=dest, key=h.hexdigest(), detail=identity, stamp=count)


def grep_index(path, term, size):
    """Return only the ranges of complete lines containing hits, never the log."""
    check(0 < len(term) <= 160 and not re.search(r"[\0\r\n]", term))
    fd = os.open(absolute(path), os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, "rb"):
        st = os.fstat(fd)
        check(stat.S_ISREG(st.st_mode) and st.st_size == int(size))
        # Keep both the literal and the path out of the command line. Pin the
        # file while grep scans and pread collects bounded context for hashing.
        args = ["/usr/bin/grep", "-aFinbo", "-f", "-", "--", f"/proc/self/fd/{fd}"]
        blocks = []
        end = total = 0
        with subprocess.Popen(args, pass_fds=(fd,), env={"LC_ALL": "C.UTF-8"},
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                              stderr=subprocess.DEVNULL) as proc:
            try:
                proc.stdin.write(term.encode() + b"\n")
                proc.stdin.close()
                for row in iter(lambda: proc.stdout.readline(1024), b""):
                    check(row.endswith(b"\n"))
                    number, offset, match = row[:-1].split(b":", 2)
                    line, pos = int(number), int(offset)
                    check(match and 0 <= pos < st.st_size and line > 0)
                    if pos >= end:
                        check(len(blocks) < 1800, "large")
                        start = max(end, pos - 32768)
                        data = os.pread(fd, 131072, start)
                        left = 0 if start == end else data.find(b"\n", 0, pos-start) + 1
                        right = len(data) if start+len(data) == st.st_size else data.rfind(b"\n")+1
                        check((start == end or left) and pos-start+len(match) <= right, "large")
                        first = line - data.count(b"\n", left, pos-start)
                        digest = base64.b64encode(hashlib.sha256(data[left:right]).digest()).decode()
                        blocks.append([start+left, right-left, first, 0, digest])
                        end = start + right
                    blocks[-1][3] += 1
                    total += 1
                # grep exits 1 on a successful search with no matches.
                check(proc.wait() == (0 if total else 1), "unsupported")
            finally:
                if proc.poll() is None:
                    proc.kill()
        check(os.fstat(fd).st_ctime_ns == st.st_ctime_ns, "conflict")
        return dict(key="grep-v1", stamp=total,
                    text="\n".join(",".join(map(str, block)) for block in blocks))


def tree_report(op, path, pattern="", term=""):
    """Search or fingerprint on the server. Never expand a shell command."""
    root = absolute(path)
    check(os.path.realpath(root) == root and len(pattern) <= 256 and
          len(term) <= 256 and not re.search(r"[\r\n\x00]", term + pattern))
    compare = op == "manifest"
    if compare and os.path.isfile(root):
        report = transfer("stage", root)
        report.update(text="file", path=root)
        return report
    check(os.path.isdir(root))
    if not compare:
        check(pattern or term)
    hits, skipped, scanned, used, output = [], 0, 0, 0, 0
    stop = time.monotonic() + 17
    mask = pattern.casefold() or "*"
    if not any(c in mask for c in "*?["):
        mask = "*" + mask + "*"
    def add(name, size, kind, line=0, snippet=""):
        nonlocal output
        result = dict(name=name, size=size, kind=kind, line=line, value=snippet)
        output += len(json.dumps(result, ensure_ascii=False).encode()) + 2
        if len(hits) >= (400 if compare else 200) or output > 230000:
            raise OverflowError()
        hits.append(result)
    def visit(folder, depth):
        nonlocal skipped, scanned, used
        if depth > 40:
            raise OverflowError()
        with os.scandir(folder) as entries:
            for entry in entries:
                scanned += 1
                if scanned > 30000 or time.monotonic() > stop:
                    raise OverflowError()
                if not compare and entry.name in (".git", ".hg", ".svn"):
                    continue
                rel = os.path.relpath(entry.path, root)
                if ("\\" in rel or any(unicodedata.category(c) in ("Cc", "Cf", "Cs") for c in rel)
                        or len(os.fsencode(entry.path)) > 4096):
                    skipped += 1
                    continue
                try:
                    st = entry.stat(follow_symlinks=False)
                    if stat.S_ISDIR(st.st_mode):
                        if compare:
                            add(rel, 0, "dir")
                        if os.path.realpath(entry.path) != entry.path:
                            raise OSError()
                        visit(entry.path, depth + 1)
                    elif not stat.S_ISREG(st.st_mode):
                        skipped += 1
                    elif compare:
                        used += st.st_size
                        if used > 256*1024*1024:
                            raise OverflowError()
                        data = transfer("stage", entry.path)
                        add(rel, data["stamp"], "file", 0, data["key"])
                    elif fnmatch.fnmatchcase((rel if "/" in mask else entry.name).casefold(), mask):
                        if not term:
                            add(rel, st.st_size, "file")
                            continue
                        if st.st_size > 8*1024*1024:
                            skipped += 1
                            continue
                        used += st.st_size
                        if used > 256*1024*1024:
                            raise OverflowError()
                        fd = os.open(entry.path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
                        with os.fdopen(fd, "rb") as source:
                            live = os.fstat(fd)
                            if not stat.S_ISREG(live.st_mode) or live.st_size != st.st_size:
                                raise OSError()
                            block = source.read(st.st_size)
                        if b"\0" in block:
                            continue
                        if os.access("/usr/bin/grep", os.X_OK):
                            result = subprocess.run(
                                ["/usr/bin/grep", "-inF", "-m", "201", "--", term], input=block,
                                stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=2)
                            if result.returncode not in (0, 1):
                                raise OSError()
                            rows = (row.partition(b":") for row in result.stdout.split(b"\n") if row)
                            matches = ((int(n), v.decode("utf-8", "replace")) for n, _, v in rows)
                        else:
                            matches = ((n, v) for n, v in enumerate(block.decode().split("\n"), 1)
                                       if term.casefold() in v.casefold())
                        for n, value in matches:
                            pos = max(0, value.casefold().find(term.casefold()) - 60)
                            add(rel, st.st_size, "file", n, value[pos:pos+240].strip())
                except (OSError, UnicodeError, subprocess.TimeoutExpired):
                    if compare:
                        raise
                    skipped += 1
    limited = False
    try:
        visit(root, 0)
    except OverflowError:
        check(not compare, "large")
        limited = True
    return dict(text="directory", path=root, hits=hits, stamp=skipped,
                detail="partial" if limited else "complete")


def studio(request):
    op, *args = request
    if op == "fingerprints":
        # Batch identity checks. Only rehash files whose inode, ctime or size
        # changed. A fresh session supplies no cached identity.
        check(0 < len(args) <= 64 and not len(args) % 2)
        hits = []
        for path, previous in zip(args[::2], args[1::2]):
            path = absolute(path)
            parent = os.path.dirname(path)
            check(os.path.realpath(parent) == parent)
            st = os.stat(path, follow_symlinks=False)
            check(stat.S_ISREG(st.st_mode))
            state = repr((st.st_dev, st.st_ino, st.st_size, st.st_ctime_ns))
            identity = hashlib.sha256(state.encode()).hexdigest()
            if previous and identity == previous:
                hits.append(dict(kind=identity, size=st.st_size))
            else:
                row = transfer("stage", path)
                hits.append(dict(kind=row["detail"], size=row["stamp"], value=row["key"]))
        return dict(hits=hits)
    if op == "copychunk":
        return copy_chunk(*args)
    if op == "resolve":
        path = absolute(args[0])
        check(os.path.realpath(path) == path and os.path.isdir(path))
        return dict(path=path)
    if op in ("search", "manifest"):
        return tree_report(op, *args)
    if op in ("folder", "make", "discard"):
        dest = absolute(args[0])
        parent, name = os.path.split(dest)
        check(parent == os.path.realpath(parent))
        with directory_fd(parent) as fd:
            if op == "discard":
                part = args[1]
                check(re.fullmatch(r"\.pw-[a-f0-9]{32}\.part", part))
                st = os.stat(part, dir_fd=fd, follow_symlinks=False)
                check(stat.S_ISREG(st.st_mode) and st.st_uid == os.geteuid()
                      and st.st_nlink == 1 and not st.st_mode & 0o077)
                if len(args) > 2:
                    state = repr((st.st_dev, st.st_ino, st.st_size, st.st_ctime_ns))
                    check(st.st_size == 0 and args[2] == hashlib.sha256(state.encode()).hexdigest(), "conflict")
                os.unlink(part, dir_fd=fd)
            else:
                if op == "make":
                    os.mkdir(name, 0o700, dir_fd=fd)
                check(stat.S_ISDIR(os.stat(name or ".", dir_fd=fd, follow_symlinks=False).st_mode))
        return dict(text="ok")
    if op == "grep":
        return grep_index(*args)
    if op == "process":
        return inspect_token(op, *args)
    if op in ("stage", "publish", "prefix", "unchanged"):
        return transfer(op, *args)
    if op in ("open", "preview", "write"):
        return edit(op, *args)
    raise Refused("invalid")


def request_once():
    signal.signal(signal.SIGALRM, fail)
    signal.alarm(24)
    try:
        req = json.loads(sys.stdin.buffer.readline(262145))
        check(isinstance(req, list) and all(isinstance(arg, str) for arg in req))
        answer = studio(req)
        answer["version"] = 1
        data = json.dumps(answer, ensure_ascii=False).encode()
        check(len(data) <= 256*1024, "large")
    except Refused as e:
        data = json.dumps(dict(error=str(e))).encode()
    except Exception:
        data = b'{"error":"unavailable"}'
    finally:
        signal.alarm(0)
    sys.stdout.buffer.write(data)


if __name__ == "__main__":
    request_once()
