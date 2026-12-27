# ws-diff-v1
"""Bounded, display-only diff for a directory explicitly confirmed by the user."""
import base64
import json
import os
import re
import signal
import subprocess
import sys

CAP = 224 * 1024


def fail(*unused):
    raise TimeoutError()


def git(*args, allow=(0,), limit=1024*1024, stdin=subprocess.DEVNULL):
    cmd = ["git", "--no-pager", "--no-optional-locks", "--no-replace-objects",
           "-c", "core.fsmonitor=false", "-c", "core.hooksPath=/dev/null",
           "-c", "core.untrackedCache=false", "-c", "diff.submodule=short",
           "-c", "diff.suppressBlankEmpty=false", "-c", "color.ui=false", *args]
    env = dict(os.environ, GIT_TERMINAL_PROMPT="0", GIT_ALLOW_PROTOCOL="",
               GIT_NO_LAZY_FETCH="1", LC_ALL="C")
    for key in ("GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_EXTERNAL_DIFF",
                "GIT_DIFF_OPTS", "GIT_PAGER"):
        env.pop(key, None)
    with subprocess.Popen(cmd, stdin=stdin, stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL, env=env) as proc:
        try:
            data = proc.stdout.read(limit+1)
            if len(data) > limit:
                raise OverflowError()
            if proc.wait() not in allow:
                raise ValueError()
            return data
        finally:
            if proc.poll() is None:
                proc.kill()


def records(data):
    for name in data.rstrip(b"\0").split(b"\0"):
        if name:
            yield name.decode("utf-8")


def work(path):
    os.chdir(path)
    root = git("rev-parse", "--show-toplevel").decode().rstrip("\n")
    os.chdir(root)
    if os.path.realpath(os.getcwd()) != os.path.realpath(root):
        raise ValueError()
    # A clean filter can execute code even for an ordinary read-only diff.
    if git("config", "--name-only", "--get-regexp", r"^filter\..*\.(process|clean)$", allow=(0, 1)):
        # A system-wide LFS installation does not imply that this
        # repository uses filters. Evaluate attributes without invoking them.
        tracked = git("ls-files", "-z", "--")
        if tracked:
            import tempfile
            with tempfile.TemporaryFile(dir="/tmp") as names:
                names.write(tracked)
                names.seek(0)
                attrs = git("check-attr", "-z", "--stdin", "filter", stdin=names)
            if any(x not in (b"unspecified", b"unset") for x in attrs.split(b"\0")[2::3]):
                return dict(error="filters")
    branch = git("symbolic-ref", "--quiet", "--short", "HEAD", allow=(0, 1)).decode().strip()
    head = git("rev-parse", "--short", "--verify", "--quiet", "HEAD", allow=(0, 1)).decode().strip()
    result = dict(root=root, branch=branch or "HEAD", head=head or "-", files=[], limited=False)
    remaining = CAP - 8192

    def add(area, kind, name, patch=""):
        nonlocal remaining
        if len(result["files"]) >= 240:
            result["limited"] = True
            return False
        if len(name.encode()) > 4096 or re.search(r"[\x00-\x1f\x7f]", name):
            result["limited"] = True
            return True
        row = dict(area=area, kind=kind, name=name, patch=patch)
        size = len(json.dumps(row, ensure_ascii=False).encode()) + 2
        if size > remaining:
            result["limited"] = True
            row["patch"] = ""
            size = len(json.dumps(row, ensure_ascii=False).encode()) + 2
            if size > remaining:
                return False
        remaining -= size
        result["files"].append(row)
        return True

    for area, extra in (("staged", ["--cached"]), ("work", [])):
        opts = ["diff", "--no-ext-diff", "--no-textconv", "--no-renames",
                "--ignore-submodules=all", "--no-color", *extra]
        raw = git(*opts, "--name-status", "-z", "--")
        if not raw:
            continue
        names = list(records(raw))
        if len(names) % 2:
            raise ValueError()
        patches = []
        try:
            text = git(*opts, "--patch", "--src-prefix=a/", "--dst-prefix=b/",
                       "--", limit=2*1024*1024).decode("utf-8", "replace")
            patches = re.split(r"(?m)(?=^diff --git )", text)[1:]
            if len(patches)*2 != len(names) or git(*opts, "--name-status", "-z", "--") != raw:
                patches = []
                result["limited"] = True
        except OverflowError:
            result["limited"] = True
        for i in range(0, len(names), 2):
            if not add(area, names[i], names[i+1], patches[i//2] if patches else ""):
                break
    try:
        for name in records(git("ls-files", "--others", "--exclude-standard", "-z", "--")):
            if not add("new", "?", name):
                break
    except OverflowError:
        result["limited"] = True
    return result


if __name__ == "__main__":
    signal.signal(signal.SIGALRM, fail)
    signal.alarm(12)
    try:
        path = base64.b64decode(sys.argv[1], validate=True).decode()
        result = work(path)
    except TimeoutError:
        result = dict(error="timeout")
    except OverflowError:
        result = dict(error="large")
    except Exception:
        result = dict(error="git")
    signal.alarm(0)
    sys.stdout.buffer.write(json.dumps(result, ensure_ascii=False).encode())
