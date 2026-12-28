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

LIMIT = 4 * 1024 * 1024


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


def git(base, *args, allow=(0,)):
    env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
    env.update(GIT_ALLOW_PROTOCOL="", GIT_TERMINAL_PROMPT="0", GIT_NO_LAZY_FETCH="1",
               LC_ALL="C", GIT_MERGE_AUTOEDIT="no")
    cmd = ["git", "--no-pager", "--no-replace-objects", "-C", base,
           "-c", "core.fsmonitor=false", "-c", "core.hooksPath=/dev/null",
           "-c", "submodule.recurse=false", "-c", "color.ui=false",
           "-c", "core.untrackedCache=false", "-c", "gc.auto=0", *args]
    with subprocess.Popen(cmd, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL, env=env) as p:
        try:
            result = p.stdout.read(LIMIT+1)
            check(len(result) <= LIMIT, "large")
            check(p.wait() in allow, "git")
            return result.decode("utf-8").rstrip("\n")
        finally:
            if p.poll() is None:
                p.kill()


def root_at(path):
    root = git(absolute(path), "rev-parse", "--show-toplevel")
    check(root == os.path.realpath(root) and root != "/", "git")
    return root


def git_safe(root, ref="HEAD"):
    # Avoid executing configured content filters even for status and checkout.
    filters = git(root, "config", "--name-only", "--get-regexp",
                  r"^filter\..*\.(process|clean|smudge)$", allow=(0, 1))
    if filters:
        attrs = git(root, "ls-tree", "-r", "--name-only", "-z", ref, "--").split("\0")
        meta = git(root, "rev-parse", "--git-path", "info/attributes")
        check(not any(os.path.basename(p) == ".gitattributes" for p in attrs)
              and not git(root, "ls-files", "--cached", "--others", "--", ".gitattributes", "*/.gitattributes")
              and not os.path.isfile(os.path.join(root, meta))
              and not (Path.home()/".config"/"git"/"attributes").is_file()
              and not git(root, "config", "--get", "core.attributesfile", allow=(0, 1)),
              "filters")


def status(root, ignored=False):
    return git(root, "status", "--porcelain=v1", "-z", "--untracked-files=all",
               *(["--ignored"] if ignored else []))


def trees(root):
    # -z is absent in older Git versions. Never act on quoted paths.
    raw = git(root, "-c", "core.quotePath=false", "worktree", "list", "--porcelain")
    result = []
    for block in raw.split("\n\n"):
        fields = dict(x.partition(" ")[::2] for x in block.splitlines())
        path = fields.get("worktree", "")
        if not path.startswith("/") or not fields.get("HEAD"):
            continue
        branch = fields.get("branch", "")
        result.append(dict(path=path, key=fields["HEAD"], branch=branch[11:] if
                           branch.startswith("refs/heads/") else "", title="locked" if
                           "locked" in fields or "prunable" in fields else ""))
    return result


def workspace(op, path, *args):
    root = root_at(path)
    head = git(root, "rev-parse", "--verify", "HEAD")
    branch = git(root, "symbolic-ref", "--quiet", "--short", "HEAD", allow=(0, 1))
    result = dict(path=root, key=head, branch=branch)
    if op == "trees":
        result["entries"] = trees(root)
        return result
    git_safe(root)
    if op == "baseline":
        check(not status(root), "dirty")
        return result
    if op == "delta":
        base, = args
        check(re.fullmatch(r"[0-9a-f]{40,64}", base), "invalid")
        git(root, "merge-base", "--is-ancestor", base, head)
        entries = git(root, "diff", "--no-ext-diff", "--no-textconv", "--no-renames",
                      "--name-status", "-z", base, "--").strip("\0").split("\0")
        lines = [s+"  "+n for s, n in zip(entries[::2], entries[1::2])]
        lines.extend("?  "+n for n in git(root, "ls-files", "--others", "--exclude-standard",
                                          "-z").split("\0") if n)
        result["text"] = "\n".join(lines[:400]) + ("\n..." if len(lines) > 400 else "")
        return result
    expected, current, dest, label, target = args
    check(head == expected and branch == current and branch, "stale")
    check(os.path.isabs(dest) and dest == os.path.realpath(absolute(dest)) and dest != root, "invalid")
    check(re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9_./-]{0,119}", label), "branch")
    git(root, "check-ref-format", "--branch", label)
    if op == "create":
        check(not os.path.lexists(dest) and os.path.isdir(os.path.dirname(dest))
              and not dest.startswith(root+"/"), "exists")
        git(root, "worktree", "add", "-b", label, "--", dest, head)
        return dict(path=dest, branch=label, key=head)
    match = next((t for t in trees(root) if t["path"] == dest and t["branch"] == label
                  and t["key"] == target and not t["title"]), None)
    check(match and root_at(dest) == dest and git(dest, "rev-parse", "HEAD") == target, "stale")
    git_safe(dest)
    if op == "compare":
        patch = git(root, "diff", "--no-ext-diff", "--no-textconv", head, target, "--")
        return dict(text=patch[:60000], limited=len(patch)>60000)
    check(not status(dest, True), "dirty")
    if op == "merge":
        git_safe(root, target)
        check(not status(root, True), "dirty")
        git(root, "merge-base", "--is-ancestor", head, target)
        git(root, "-c", "merge.autoStash=false", "merge", "--ff-only", "--no-edit", target)
    elif op == "remove":
        git(root, "merge-base", "--is-ancestor", target, head)
        git(root, "worktree", "remove", "--", dest)
    else:
        raise Refused("invalid")
    return dict(text="ok")

def clip(value, size=180):
    return re.sub(r"[\x00-\x1f\x7f]+", " ", value[:size]) if isinstance(value, str) else ""


def review(op, path, base, *args):
    """Only restore content of an existing tracked text file, never the index."""
    root = root_at(path)
    check(root == absolute(path) and re.fullmatch(r"[0-9a-f]{40,64}", base))
    git_safe(root)
    head = git(root, "rev-parse", "HEAD")
    git(root, "merge-base", "--is-ancestor", base, head)
    diff = ["diff", "--no-ext-diff", "--no-textconv", "--no-renames"]
    if op == "patch":
        return dict(text=git(root, *diff, base, "--")[:24000])
    if op == "review":
        names = git(root, *diff, "--name-only", "-z", base, "--").split("\0")
        names += git(root, "ls-files", "--others", "--exclude-standard", "-z").split("\0")
        names = sorted(set(n for n in names if n and not re.search(r"[\x00-\x1f\\]", n)))
        return dict(key=head, entries=[dict(path=os.path.join(root, n), title=n)
                                        for n in names[:400]], limited=len(names)>400)
    expected_head, name, *rest = args
    file = os.path.join(root, name)
    check(expected_head == head and name and not os.path.isabs(name) and
          file == os.path.realpath(file) and ".git" not in name.split("/") and
          os.path.commonpath([root, file]) == root, "stale")
    obj = base+":"+name
    check(git(root, "cat-file", "-t", obj) == "blob", "unsupported")
    check(not git(root, "--literal-pathspecs", "ls-files", "-u", "--", name), "conflict")
    check(not git(root, "--literal-pathspecs", "diff", "--cached", "--name-only", "--", name),
          "conflict")
    # Use raw bytes: git() trims trailing newlines.
    check(int(git(root, "cat-file", "-s", obj)) <= MAX_TEXT, "large")
    env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
    env.update(GIT_NO_LAZY_FETCH="1", GIT_ALLOW_PROTOCOL="")
    old = subprocess.check_output(["git", "--no-replace-objects", "-C", root,
                                   "cat-file", "blob", obj], env=env, stderr=subprocess.DEVNULL)
    prev = raw_text(old).splitlines(True)
    data = edit("open", file)
    cur = raw_text(base64.b64decode(data["text"])).splitlines(True)
    check(len(prev)+len(cur) < 12000, "large")
    blocks = [q[1:] for q in difflib.SequenceMatcher(None, prev, cur).get_opcodes()
              if q[0] != "equal"]
    check(0 < len(blocks) <= 400, "unsupported")
    if op == "compare-file":
        return dict(text="".join(prev), detail="".join(cur), key=data["key"],
                    entries=[dict(path=file, title="%d-%d  ->  %d-%d" %
                                  (a+1, max(a+1, b), c+1, max(c+1, d)),
                                  stamp=a, tokens=c, remaining=d-c) for a,b,c,d in blocks])
    token, choice = rest
    check(token == data["key"], "conflict")
    if choice == "all":
        result = old
    else:
        index = int(choice)
        check(0 <= index < len(blocks))
        a,b,c,d = blocks[index]
        result = "".join(cur[:c]+prev[a:b]+cur[d:]).encode()
    check(git(root, "rev-parse", "HEAD") == head, "stale")
    return edit("preview" if op == "undo-preview" else "write", file, token,
                base64.b64encode(result).decode())


def inspect_token(op, path, value):
    if op == "process":
        check(re.fullmatch("[1-9][0-9]{0,8}", value))
        text = subprocess.check_output(["ps", "-p", value, "-o", "pid,ppid,user,etime,pcpu,pmem,stat,comm"],
                                       stdin=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        return dict(text=text.decode() if isinstance(text, bytes) else text)
    root = root_at(path)
    git_safe(root)
    if op == "commit":
        check(re.fullmatch("[a-fA-F0-9]{7,64}", value))
        oid = git(root, "rev-parse", "--verify", value+"^{commit}")
        return dict(text=git(root, "show", "--no-ext-diff", "--no-textconv",
                             "--format=medium", "--stat", "-p", oid, "--")[:36000])
    check(1 <= len(value) <= 140 and not re.search(r"[\x00-\x1f]", value))
    if op == "search-git":
        text = git(root, "log", "-i", "--fixed-strings", "--grep="+value,
                   "--format=%H %s", "-n", "30", "HEAD", "--")
        return dict(entries=[dict(path=root, key=s[:40], title=clip(s))
                             for s in text.splitlines() if re.match("[0-9a-f]{40}", s)])
    # Tracked files only. Do not descend into ignored trees or follow links.
    result, budget = [], 16*1024*1024
    names = git(root, "ls-files", "-z").strip("\0").split("\0")
    for name in names[:2000]:
        file = os.path.join(root, name)
        if not name or re.search(r"[\x00-\x1f\\]", name) or file != os.path.realpath(file):
            continue
        if value.casefold() in name.casefold():
            result.append(dict(path=file, title=clip(name)))
        try:
            with os.fdopen(os.open(file, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb") as f:
                st = os.fstat(f.fileno())
                if not stat.S_ISREG(st.st_mode) or st.st_size > 1024*1024:
                    continue
                data = f.read(min(budget, 1024*1024))
                budget -= len(data)
                if b"\0" not in data:
                    for number, line in enumerate(data.decode("utf-8").splitlines(), 1):
                        if value.casefold() in line.casefold():
                            result.append(dict(path=file, stamp=number, title=clip(line)))
                            if len(result) >= 60:
                                break
        except (OSError, UnicodeError):
            pass
        if budget <= 0 or len(result) >= 60:
            break
    return dict(entries=result[:60], limited=budget<=0 or len(result)>=60 or len(names)>2000)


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
    if op in ("review", "compare-file", "undo-preview", "undo", "patch"):
        return review(op, *args)
    if op in ("process", "commit", "search", "search-git"):
        return inspect_token(op, *args)
    if op in ("stage", "publish"):
        return transfer(op, *args)
    if op in ("trees", "create", "compare", "remove", "merge", "baseline", "delta"):
        return workspace(op, *args)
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
