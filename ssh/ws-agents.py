# ws-agents-v1
"""Fixed query run via SSH, no file installation or credentials required."""
import base64
import hashlib
import json
import os
import signal
import struct
import subprocess
import sys
from contextlib import contextmanager

LIMIT = 4 * 1024 * 1024


def fail(*unused):
    raise TimeoutError()


@contextmanager
def child(argv):
    proc = subprocess.Popen(argv, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                            stderr=subprocess.DEVNULL)
    try:
        yield proc
    finally:
        if proc.poll() is None:
            proc.kill()
        proc.wait()
        proc.stdout.close()
        proc.stdin.close()


def output(argv):
    with child(argv) as proc:
        proc.stdin.close()
        data = proc.stdout.read(LIMIT + 1)
        if len(data) > LIMIT or proc.wait():
            raise ValueError()
        return data


# The Codex CLI proxy forwards raw Unix socket bytes. Speak the documented
# WebSocket protocol locally through its pipes. Never bind a TCP listener.
class Channel:
    def __init__(self, proc):
        self.reader, self.writer = proc.stdout, proc.stdin
        key = base64.b64encode(os.urandom(16))
        self.writer.write(b"GET / HTTP/1.1\r\nHost: localhost\r\nUpgrade: websocket\r\n"
                          b"Connection: Upgrade\r\nSec-WebSocket-Version: 13\r\n"
                          b"Sec-WebSocket-Key: " + key + b"\r\n\r\n")
        self.writer.flush()
        if self.reader.readline(1024).split()[1] != b"101":
            raise ValueError()
        expected = base64.b64encode(hashlib.sha1(
            key + b"258EAFA5-E914-47DA-95CA-C5AB0DC85B11").digest())
        headers = {}
        for _ in range(40):
            line = self.reader.readline(2048)
            if line == b"\r\n":
                break
            field, value = line.split(b":", 1)
            headers[field.lower()] = value.strip()
        else:
            raise ValueError()
        if headers.get(b"sec-websocket-accept") != expected:
            raise ValueError()
        self.seq = 0

    def send(self, opcode, data):
        size = len(data)
        if size > 65535:
            raise ValueError()
        length = bytes([128 + size]) if size < 126 else b"\xfe" + struct.pack("!H", size)
        mask = os.urandom(4)
        body = bytes(b ^ mask[i % 4] for i, b in enumerate(data))
        self.writer.write(bytes([128 | opcode]) + length + mask + body)
        self.writer.flush()

    def receive(self):
        data = bytearray()
        while True:
            flag, length = self.reader.read(2)
            opcode = flag & 15
            if length > 127 or flag & 112 or opcode not in (0, 1, 9, 10):
                raise ValueError()
            if length == 126:
                length = struct.unpack("!H", self.reader.read(2))[0]
            elif length == 127:
                length = struct.unpack("!Q", self.reader.read(8))[0]
            if length + len(data) > LIMIT or (opcode >= 8 and length > 125):
                raise ValueError()
            chunk = self.reader.read(length)
            if len(chunk) != length:
                raise EOFError()
            if opcode == 9:
                self.send(10, chunk)
            elif opcode != 10:
                data.extend(chunk)
                if flag & 128:
                    return json.loads(data)

    def call(self, method, params):
        self.seq += 1
        packet = dict(method=method, params=params, id=self.seq)
        self.send(1, json.dumps(packet).encode())
        while True:
            message = self.receive()
            if message.get("id") == self.seq and "method" not in message:
                if "error" in message:
                    raise ValueError()
                return message["result"]


def initialize(channel):
    channel.call("initialize", {"clientInfo": {"name": "putty_workstation",
                 "title": "PuTTY Workstation", "version": "1.6.0"}})
    channel.send(1, b'{"method":"initialized"}')


def codex_rows(channel):
    initialize(channel)
    page = channel.call("thread/loaded/list", {"limit": 33})
    for key in page["data"][:33]:
        try:
            t = channel.call("thread/read", {"threadId": key})["thread"]
            if t["id"] != key:
                continue
            status = t["status"]
            mode = status["type"]
            flags = status.get("activeFlags", [])
            if mode == "notLoaded":
                continue
            state = {"active": "running", "systemError": "error", "idle": "idle"}.get(mode, "unknown")
            if mode == "active":
                if "waitingOnApproval" in flags:
                    state = "approval"
                elif "waitingOnUserInput" in flags:
                    state = "input"
            if mode == "idle":
                try:
                    turns = channel.call("thread/turns/list", dict(
                        threadId=key, limit=1, itemsView="notLoaded"))["data"]
                    if turns:
                        state = {"completed": "done", "failed": "error",
                                 "interrupted": "stopped"}.get(turns[0]["status"], state)
                except (ValueError, KeyError):
                    pass
            yield dict(tool="codex", key=key, cwd=t.get("cwd"), state=state,
                       since=int(t.get("createdAt") or 0))
        except (ValueError, KeyError):
            continue


def codex():
    with child(["codex", "app-server", "proxy"]) as proc:
        yield from codex_rows(Channel(proc))


def claude_rows(entries):
    if not isinstance(entries, list):
        raise ValueError()
    for t in entries:
        key = t.get("sessionId") or t.get("id")
        if not key and t.get("pid") and t.get("startedAt"):
            key = "pid-%s-%s" % (t["pid"], t["startedAt"])
        if not key:
            continue
        waiting = t.get("waitingFor")
        status = t.get("status")
        stage = t.get("state")
        state = {"done": "done", "failed": "error", "stopped": "stopped",
                 "working": "running", "blocked": "input"}.get(stage, "unknown")
        if status == "waiting":
            state = "approval" if waiting in ("permission prompt", "sandbox request") else "input"
        elif status == "busy":
            state = "running"
        elif status == "idle" and state == "unknown":
            state = "idle"
        yield dict(tool="claude", key=key, cwd=t.get("cwd"), state=state,
                   since=int(t.get("startedAt") or 0)//1000,
                   reason=waiting if waiting in ("permission prompt", "sandbox request",
                       "input needed", "worker request", "dialog open") else "")


def claude():
    entries = json.loads(output(["claude", "agents", "--json", "--all"]))
    entries.sort(key=lambda x: (x.get("status") not in ("waiting", "busy"),
                                x.get("state") not in ("blocked", "working"),
                                -(x.get("startedAt") or 0)))
    yield from claude_rows(entries)


def main():
    signal.signal(signal.SIGALRM, fail)
    report = dict(version=1, jobs=[], codex=False, claude=False, limited=False)
    for tool, query in (("codex", codex), ("claude", claude)):
        signal.alarm(5)
        try:
            seen = set()
            for item in query():
                if len(seen) >= 32:
                    report["limited"] = True
                    break
                key, path = item["key"], item["cwd"] or ""
                if not isinstance(key, str) or not 0 < len(key) <= 160:
                    continue
                if key in seen:
                    continue
                seen.add(key)
                if not isinstance(path, str) or len(path.encode()) > 2048:
                    item["cwd"] = ""
                report["jobs"].append(item)
            report[tool] = True
        except Exception:
            pass
        finally:
            signal.alarm(0)
    sys.stdout.buffer.write(json.dumps(report, ensure_ascii=False).encode())


def launch(tool, directory, resume=None):
    """Create an explicitly requested session, never reuse a named pane."""
    import re
    import shutil
    import uuid
    if not os.path.isabs(directory) and directory != ".":
        raise ValueError()
    os.chdir(directory)
    if tool not in ("codex", "claude") or not shutil.which("tmux") or not shutil.which(tool):
        raise ValueError()

    def create(key):
        key = str(uuid.UUID(key))
        name = "pw-" + tool + "-" + key[:12]
        fmt = "#{session_id}.#{session_created}.#{window_id}.#{pane_id}"
        # Multiple argv entries request tmux's direct exec form, not a shell string.
        args = ([tool, "resume", "--remote", "unix://", key] if tool == "codex"
                else [tool, "--resume" if resume else "--session-id", key])
        address = output(["tmux", "new-session", "-d", "-s", name, "-P",
                          "-F", fmt, "-c", os.getcwd(), *args]).decode().strip()
        match = re.fullmatch(r"\$(\d+)\.(\d+)\.@(\d+)\.%(\d+)", address)
        if not match:
            raise ValueError()
        return dict(key=key, pane=".".join(match.groups()), name=name)
    if resume:
        return create(resume)
    if tool == "claude":
        return create(str(uuid.uuid4()))
    with child(["codex", "app-server", "proxy"]) as proc:
        channel = Channel(proc)
        initialize(channel)
        t = channel.call("thread/start", {"cwd": os.getcwd()})["thread"]
        # A new empty thread may be memory-only until its first metadata write.
        # Give it a non-sensitive name, then check it can be read before attach.
        key = str(uuid.UUID(t["id"]))
        channel.call("thread/name/set", dict(threadId=key, name="pw-codex-" + key[:12]))
        channel.call("thread/turns/list", dict(threadId=key, limit=1, itemsView="notLoaded"))
        return create(key)


def inspect_turn(key):
    with child(["codex", "app-server", "proxy"]) as proc:
        channel = Channel(proc)
        initialize(channel)
        turns = channel.call("thread/turns/list", dict(
            threadId=key, limit=1, itemsView="summary", sortDirection="desc"))["data"]
        if not turns:
            return {}
        turn = turns[0]
        items = turn.get("items") or []
        return dict(activity=items[-1].get("type") if items else "",
                    started=turn.get("startedAt") or 0,
                    duration=turn.get("durationMs") or 0, count=len(items))


def explicit_query():
    signal.signal(signal.SIGALRM, fail)
    signal.alarm(15)
    try:
        op = sys.argv[1]
        arg = base64.b64decode(sys.argv[2], validate=True).decode("utf-8")
        data = inspect_turn(arg) if op == "summary" else launch(op, arg)
    except Exception:
        data = dict(error="unavailable")
    signal.alarm(0)
    print(json.dumps(data))


if __name__ == "__main__" and sys.argv[1:] != ["studio"]:
    if len(sys.argv) == 1:
        main()
    else:
        explicit_query()
