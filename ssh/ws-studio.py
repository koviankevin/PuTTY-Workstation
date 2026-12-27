# ws-studio-v1
"""Loaded after ws-agents.py. Receive one bounded JSON array via SSH stdin."""
import difflib
import fcntl
import re
import select
import shutil
import stat
import tempfile
import time
import uuid
from pathlib import Path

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

def uuid_key(value):
    try:
        return str(uuid.UUID(str(value)))
    except ValueError:
        return ""


def clip(value, size=180):
    return re.sub(r"[\x00-\x1f\x7f]+", " ", value[:size]) if isinstance(value, str) else ""


def journal(path, count):
    if path.is_symlink() or not path.is_file():
        return
    with path.open("rb") as src:
        at = max(0, os.fstat(src.fileno()).st_size-count)
        src.seek(at)
        if at:
            src.readline(count)
        for line in src.read(count).splitlines():
            try:
                row = json.loads(line)
                if isinstance(row, dict):
                    yield row
            except (ValueError, UnicodeError):
                pass


def claude_files():
    root = Path(os.environ.get("CLAUDE_CONFIG_DIR") or Path.home()/".claude")/"projects"
    found = []
    if root.is_dir():
        for directory in root.iterdir():
            if directory.is_symlink() or not directory.is_dir():
                continue
            for path in directory.glob("*.jsonl"):
                if uuid_key(path.stem) and not path.is_symlink() and path.is_file():
                    found.append((int(path.stat().st_mtime), path))
                    if len(found) >= 5000:
                        break
            if len(found) >= 5000:
                break
    return sorted(found, reverse=True)


def claude_index():
    for stamp, path in claude_files()[:80]:
        info = dict(tool="claude", key=path.stem, stamp=stamp, title="", path="", branch="")
        for entry in journal(path, 128*1024):
            if entry.get("sessionId", path.stem) != path.stem or entry.get("isSidechain"):
                continue
            if entry.get("cwd"):
                info["path"] = entry["cwd"]
            if entry.get("gitBranch"):
                info["branch"] = clip(entry["gitBranch"])
            if entry.get("customTitle") or entry.get("summary"):
                info["title"] = clip(entry.get("customTitle") or entry.get("summary"))
            if not info["title"] and entry.get("type") == "user":
                info["title"] = clip((entry.get("message") or {}).get("content"))
        if isinstance(info["path"], str) and info["path"].startswith("/"):
            yield info


@contextmanager
def proxy():
    with child(["codex", "app-server", "proxy"]) as proc:
        ch = Channel(proc)
        initialize(ch)
        yield ch


def codex_index():
    with proxy() as ch:
        rows = ch.call("thread/list", dict(sortKey="updated_at", limit=80))["data"]
        seen = {x.get("id") for x in rows}
        try:
            active = ch.call("thread/loaded/list", {"limit": 32})["data"]
            for key in active[:32]:
                if key in seen or not uuid_key(key):
                    continue
                try:
                    item = ch.call("thread/read", {"threadId": key})["thread"]
                    if item.get("id") == key:
                        rows.append(item)
                        seen.add(key)
                except (ValueError, KeyError):
                    pass
        except (ValueError, KeyError):
            pass
        rows.sort(key=lambda item: item.get("updatedAt") or item.get("createdAt") or 0, reverse=True)
        for t in rows[:80]:
            key = uuid_key(t.get("id"))
            if key and t.get("cwd", "").startswith("/"):
                yield dict(tool="codex", key=key, path=t["cwd"], stamp=t.get("updatedAt") or t.get("createdAt") or 0,
                           title=clip(t.get("name") or t.get("preview")),
                           branch=clip((t.get("gitInfo") or {}).get("branch")))


def history():
    items, missing = [], []
    for tool, index in (("codex", codex_index), ("claude", claude_index)):
        signal.alarm(8)
        try:
            items.extend(index())
        except Exception:
            missing.append(tool)
        finally:
            signal.alarm(0)
    found = sorted(items, key=lambda row: row["stamp"], reverse=True)
    return dict(entries=[x for x in found if len(x["path"].encode()) <= 1024][:100],
                text=", ".join(missing), limited=len(found)>100)


def safe_count(x):
    return x if isinstance(x, int) and 0 <= x < 10**12 else 0


def outcome(tool, key):
    check(uuid_key(key) == key and tool in ("codex", "claude"))
    commands, last, tokens, remaining = [], "", 0, -1
    prompt = ""
    if tool == "codex":
        with proxy() as ch:
            thread = ch.call("thread/read", dict(threadId=key))["thread"]
            check(thread.get("id") == key)
            prompt = thread.get("preview") or ""
            turns = ch.call("thread/turns/list", dict(threadId=key, itemsView="full",
                                                       limit=1, sortDirection="desc"))["data"]
            for item in (turns[0].get("items") or []) if turns else []:
                if item.get("type") == "agentMessage":
                    last = item.get("text") or last
                if item.get("type") == "commandExecution":
                    commands.append("[%s / exit %s] %s" % (clip(item.get("status")), item.get("exitCode"),
                                                           clip(item.get("command"), 600)))
                    if item.get("aggregatedOutput"):
                        commands.append(str(item["aggregatedOutput"])[-700:])
            home = Path(os.environ.get("CODEX_HOME") or Path.home()/".codex")/"sessions"
            path = Path(thread.get("path") or ".")
            if (path.is_absolute() and home.resolve() in path.resolve().parents
                    and path.name.endswith(key+".jsonl")):
                for row in journal(path, 2*1024*1024):
                    event = row.get("payload") or {}
                    if row.get("type") != "event_msg" or event.get("type") != "token_count":
                        continue
                    usage = event.get("info") or {}
                    tokens = safe_count((usage.get("total_token_usage") or {}).get("total_tokens")) or tokens
                    cap = safe_count(usage.get("model_context_window"))
                    used = safe_count((usage.get("last_token_usage") or {}).get("total_tokens"))
                    if cap and used:
                        remaining = max(0, cap-used)
    else:
        paths = [p for _, p in claude_files() if p.stem == key]
        check(len(paths) == 1, "missing")
        ids = set()
        for entry in journal(paths[0], 2*1024*1024):
            if entry.get("sessionId") != key or entry.get("isSidechain"):
                continue
            msg = entry.get("message") or {}
            usage = msg.get("usage") or {}
            if usage:
                tokens = sum(safe_count(usage.get(k)) for k in
                             ("input_tokens", "output_tokens", "cache_read_input_tokens", "cache_creation_input_tokens"))
            parts = msg.get("content")
            if entry.get("type") == "user" and isinstance(parts, str) and not prompt:
                prompt = parts
            if not isinstance(parts, list):
                continue
            for part in parts:
                if not isinstance(part, dict):
                    continue
                if entry.get("type") == "user" and part.get("type") == "text" and not prompt:
                    prompt = part.get("text") or ""
                if entry.get("type") == "assistant" and part.get("type") == "text":
                    last = part.get("text") or last
                if part.get("type") == "tool_use" and part.get("name") == "Bash":
                    ids.add(part.get("id"))
                    commands.append(clip((part.get("input") or {}).get("command"), 600))
                if part.get("type") == "tool_result" and part.get("tool_use_id") in ids:
                    commands.append(("[error] " if part.get("is_error") else "[result] ")+str(part.get("content"))[-700:])
    return dict(title=clip(prompt, 3000), text=last[-12000:], detail="\n".join(commands[-16:]), tokens=tokens, remaining=remaining)


def probe(seq):
    import pty
    import termios
    check(re.fullmatch(r"(?:1b){1,2}(?:5b(?:313b3[2-8])?|4f)?4[1-4]", seq))
    payload = bytes.fromhex(seq)
    result = dict(text=payload.hex(), detail="")
    if not shutil.which("tmux"):
        return result
    with tempfile.TemporaryDirectory(prefix="pw-check-") as base:
        sock = base+"/socket"
        # No user shell, configuration, existing session or captured passwords.
        env = dict(TERM="xterm-256color", SHELL="/bin/sh", HOME=base, PATH=os.environ["PATH"])
        args = ["tmux", "-S", sock, "-f", "/dev/null"]
        code = ("import os,tty,time,select;tty.setraw(0);os.write(1,b'PWREADY');"
                "data=os.read(0,128);time.sleep(.12);"
                "data+=os.read(0,128) if select.select([0],[],[],0)[0] else b'';"
                "os.write(1,b'PWRESULT'+data.hex().encode()+b'!');time.sleep(3)")
        pid, fd = pty.fork()
        if not pid:
            try:
                fcntl.ioctl(1, termios.TIOCSWINSZ, struct.pack("HHHH",24,92,0,0))
                os.execvpe("tmux", args+["new-session","-s","check",sys.executable,"-I","-c",code], env)
            finally:
                os._exit(1)
        buf = b""
        sent = False
        try:
            until = time.monotonic()+5
            while time.monotonic() < until:
                if select.select([fd], [], [], .1)[0]:
                    buf += os.read(fd, 4096)
                    if not sent and b"PWREADY" in buf:
                        os.write(fd, payload)
                        sent = True
                    match = re.search(b"PWRESULT([0-9a-f]+)!", buf)
                    if match:
                        result["detail"] = match[1].decode()
                        break
        except OSError:
            pass
        finally:
            os.close(fd)
            if os.path.exists(sock):
                subprocess.run(args+["kill-server"], env=env, timeout=2, stderr=subprocess.DEVNULL)
            os.waitpid(pid, 0)
    return result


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
        text = output(["ps", "-p", value, "-o", "pid,ppid,user,etime,pcpu,pmem,stat,comm"])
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


def artifacts(path, since):
    """Bound both the walk and the returned metadata. Never follow links."""
    root = absolute(path)
    check(root == os.path.realpath(root) and root != "/" and since.isdecimal())
    stamp = int(since)
    stack, entries, budget = [root], [], 5000
    types = {".png", ".jpeg", ".jpg", ".svg", ".bmp", ".pdf", ".html", ".md",
             ".csv", ".txt", ".log", ".json", ".rpt", ".vcd", ".xml", ".zip"}
    while stack and budget and len(entries) < 300:
        base = stack.pop()
        try:
            with os.scandir(base) as files:
                for f in files:
                    budget -= 1
                    if not budget or len(entries) >= 300:
                        break
                    if f.name.startswith(".") or re.search(r"[\x00-\x1f\\]", f.name):
                        continue
                    if f.is_dir(follow_symlinks=False):
                        if f.name not in ("node_modules", "venv", "__pycache__"):
                            stack.append(f.path)
                    elif os.path.splitext(f.name)[1].lower() in types:
                        info = f.stat(follow_symlinks=False)
                        if stat.S_ISREG(info.st_mode) and info.st_mtime >= stamp:
                            entries.append(dict(path=f.path, title=os.path.relpath(f.path, root),
                                                stamp=int(info.st_mtime), tokens=info.st_size))
        except OSError:
            continue
    return dict(entries=sorted(entries, key=lambda x: -x["stamp"]),
                limited=not budget or len(entries) >= 300)


def studio(request):
    op, *args = request
    if op == "artifacts":
        return artifacts(*args)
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
    if op == "history":
        return history()
    if op == "resume":
        tool, path, key = args
        check(uuid_key(key) == key and os.path.isabs(path))
        return launch(tool, path, key)
    if op == "report":
        return outcome(*args)
    if op == "probe":
        return probe(*args)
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
