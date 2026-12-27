"""Local Linux test. Uses a temporary git repo and synthetic CLI executables."""
import base64
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

src = Path(__file__).resolve().parents[3] / "ssh"


def run(script, *args):
    return json.loads(subprocess.check_output([sys.executable, "-I", str(src / script), *args],
                                              timeout=18))


def git_test(root):
    def git(*args):
        return subprocess.check_output(["git", *args], cwd=repo)

    def diff():
        return run("ws-diff.py", base64.b64encode(os.fsencode(repo)).decode())

    repo = root / "測試 ' $(echo BAD)"
    repo.mkdir()
    git("init", "-q")
    git("config", "user.name", "Test")
    git("config", "user.email", "test@example.invalid")
    code = repo / "筆記 example.sv"
    code.write_text("old\n")
    git("add", ".")
    assert diff()["files"][0]["kind"] == "A"
    git("commit", "-qm", "init")
    assert diff()["files"] == []
    code.write_text("middle\n")
    git("add", ".")
    code.write_text("latest\n")
    (repo / "README.md").write_text("untracked")
    (repo / "test.bin").write_bytes(b"\0\1binary")
    git("add", "test.bin")
    before = git("status", "--porcelain")
    result = diff()
    rows = {(f["area"], f["name"]): f["patch"] for f in result["files"]}
    assert "+middle\n" in rows["staged", code.name]
    assert "+latest\n" in rows["work", code.name]
    assert "Binary files" in rows["staged", "test.bin"]
    assert rows["new", "README.md"] == ""
    assert before == git("status", "--porcelain")
    print("PASS staged, modified, binary, untracked, empty repo, unchanged index and UTF-8 paths")
    code.write_bytes(b"X" * 500000)
    assert diff()["limited"]
    git("config", "filter.demo.clean", "touch unwanted")
    assert diff()["limited"]  # no tracked paths use the installed filter
    (repo / ".gitattributes").write_text("* filter=demo\n")
    assert diff()["error"] == "filters" and not (repo / "unwanted").exists()
    print("PASS oversized patch bounded, external filter not executed")


PROXY = r'''
import sys, hashlib, base64, json, struct
assert sys.argv[1:]==["app-server","proxy"]
r,w = sys.stdin.buffer,sys.stdout.buffer
assert r.readline().startswith(b"GET / HTTP/")
headers={}
while True:
    line=r.readline()
    if line==b"\r\n":break
    key,val=line.strip().split(b": ",1)
    headers[key]=val
token=base64.b64encode(hashlib.sha1(headers[b"Sec-WebSocket-Key"]+b"258EAFA5-E914-47DA-95CA-C5AB0DC85B11").digest())
w.write(b"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: "+token+b"\r\n\r\n")
w.flush()
def request():
    op,n=r.read(2)
    assert op==129 and n&128
    n&=127
    if n==126:n=struct.unpack("!H",r.read(2))[0]
    mask=r.read(4)
    return json.loads(bytes(x^mask[i%4] for i,x in enumerate(r.read(n))))
def send(op,body):
    n=len(body)
    w.write(bytes([op,n]) if n<126 else bytes([op,126])+struct.pack("!H",n))
    w.write(body);w.flush()
keys=["a","b","c","d","e","f","g","h"]
while True:
    q=request()
    m,p=q["method"],q.get("params",{})
    if m=="initialize":ans={"userAgent":"test"}
    elif m=="initialized":continue
    elif m=="thread/start":ans={"thread":{"id":"332ce138-d6bb-458c-88e4-8a8ab1fc8011"}}
    elif m=="thread/name/set":
        assert p["name"]=="pw-codex-332ce138-d6b"
        ans={}
    elif m=="thread/turns/list" and p.get("itemsView")=="summary":
        assert p["limit"]==1 and p["sortDirection"]=="desc"
        ans={"data":[dict(durationMs=2100,startedAt=123,items=[dict(type="fileChange",text="never forward this")])]}
    elif m=="thread/loaded/list":ans={"data":keys}
    elif m=="thread/read":
        key=p["threadId"]
        flags={"a":["waitingOnApproval"],"b":["waitingOnUserInput"]}.get(key,[])
        mode="active" if key in "abc" else "systemError" if key=="d" else "idle"
        ans={"thread":dict(id=key,cwd="/work/rtl",status=dict(type=mode,activeFlags=flags),preview="never forward this")}
    elif m=="thread/turns/list":
        assert p["itemsView"]=="notLoaded" and p["limit"]==1
        value={"e":"completed","f":"interrupted","g":"failed"}.get(p["threadId"])
        ans={"data":[dict(status=value)] if value else []}
    else:raise AssertionError(m)
    packet=json.dumps(dict(id=q["id"],result=ans)).encode()
    send(1,packet[:5]);send(128,packet[5:])
'''


def agents_test(root):
    def install(name, script):
        p = root / name
        p.write_text("#!" + sys.executable + "\n" + script)
        p.chmod(0o700)

    os.environ["PATH"] = str(root)
    assert run("ws-agents.py")["jobs"] == []
    install("codex", PROXY)
    rows = [
        dict(sessionId="x", cwd="/work", status="waiting", waitingFor="permission prompt"),
        dict(sessionId="y", cwd="/work", status="waiting", waitingFor="input needed"),
        dict(id="z", cwd="/work", state="done", name="never forward this"),
        dict(id="r", cwd="/work", state="failed"),
        dict(id="s", cwd="/work", state="working", status="idle"),
    ]
    install("claude", "import sys\nassert sys.argv[1:]==['agents','--json','--all']\nprint(%r)\n" % json.dumps(rows))
    report = run("ws-agents.py")
    assert report["codex"] and report["claude"] and "never forward this" not in str(report)
    assert {j["key"]: j["state"] for j in report["jobs"]} == dict(
        a="approval", b="input", c="running", d="error", e="done",
        f="stopped", g="error", h="idle", x="approval", y="input", z="done", r="error", s="running")
    print("PASS masked WebSocket requests, fragmented frames, exact states, privacy and missing tools")
    install("claude", "print('invalid')\n")
    report = run("ws-agents.py")
    assert report["codex"] and not report["claude"] and len(report["jobs"]) == 8
    print("PASS incompatible Claude CLI does not hide Codex results")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        os.environ.clear()
        os.environ.update(PATH="/usr/bin:/bin", HOME=tmp, GIT_CONFIG_NOSYSTEM="1", LANG="C.UTF-8")
        git_test(root)
        agents_test(root)
