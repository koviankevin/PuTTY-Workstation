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
            token = hashlib.sha256(data + repr((st.st_dev, st.st_ino, st.st_ctime_ns)).encode()).hexdigest()
            if action == "open":
                check(not before.startswith("\ufeff\ufeff"), "binary")
                return dict(key=token, path=os.path.join(os.path.realpath(parent), name), text=base64.b64encode(data).decode())
            check(expected == token, "conflict")
            new = base64.b64decode(replacement, validate=True)
            after = raw_text(new)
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
            out = os.open(temp, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600, dir_fd=d)
            try:
                with os.fdopen(out, "wb") as stream:
                    stream.write(new)
                    stream.flush()
                    if os.fstat(out).st_gid != st.st_gid:
                        os.fchown(out, -1, st.st_gid)
                    os.fchmod(out, stat.S_IMODE(st.st_mode))
                    os.fsync(out)
                now = os.stat(name, dir_fd=d, follow_symlinks=False)
                check(os.path.samestat(st, now) and now.st_ctime_ns == st.st_ctime_ns
                      and os.path.samestat(os.stat(parent), os.fstat(d)), "conflict")
                os.replace(temp, name, src_dir_fd=d, dst_dir_fd=d)
                temp = None
            finally:
                if temp:
                    os.unlink(temp, dir_fd=d)
            return dict(text="saved")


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


def transfer(op, dest, part="", token="", length=""):
    """Hash regular files, publish verified random parts via exclusive link."""
    dest = absolute(dest)
    parent = os.path.dirname(dest)
    check(parent == os.path.realpath(parent) and os.path.isdir(parent))
    if part:
        check(re.fullmatch(r"\.pw-[a-f0-9]{32}\.part", part))
    name = part or os.path.basename(dest)
    path = os.path.join(parent, name)
    if op == "stage" and part:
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
                os.link(name, os.path.basename(dest), src_dir_fd=d, dst_dir_fd=d, follow_symlinks=False)
                os.unlink(name, dir_fd=d)
                return dict(text="saved")
            h = hashlib.sha256()
            for block in iter(lambda: f.read(1024*1024), b""):
                h.update(block)
            check(os.fstat(fd).st_ctime_ns == st.st_ctime_ns, "conflict")
            return dict(path=dest, key=h.hexdigest(), detail=identity, stamp=st.st_size)


def studio(request):
    op, *args = request
    if op == "process":
        return inspect_token(op, *args)
    if op in ("stage", "publish"):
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
