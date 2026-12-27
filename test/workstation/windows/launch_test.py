"""Exercise the real tmux server with private sockets and CLI fixtures only."""
import base64
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import uuid

from status_test import PROXY, src


def main(root):
    env = dict(HOME=str(root), TMUX_TMPDIR=str(root), LANG="C.UTF-8",
               PATH=str(root) + ":/usr/bin:/bin")
    folder = root / "中文 ' $(nothing)"
    folder.mkdir()

    def run(*argv):
        return subprocess.check_output(argv, env=env, cwd=root, timeout=22).decode().strip()

    def query(op, text):
        return json.loads(run(sys.executable, "-I", str(src / "ws-agents.py"),
                              op, base64.b64encode(text.encode()).decode()))

    check = ("sh", str(src / "ws-health.sh"))
    before = run(*check).splitlines()
    assert len(before) == 6 and before[0] == "PW1"
    assert before[1].startswith("python3|ok|") and before[2].startswith("git|ok|")
    assert before[3].startswith("tmux|empty|") and before[-1] == "claude|missing|"
    print("PASS health check on real Python, Git, tmux and missing CLI")
    for tool in ("codex", "claude"):
        cli = root / tool
        cli.write_text("#!" + sys.executable + "\n" + '''
import sys, os, time, json
from pathlib import Path
if sys.argv[1] == "--version":
    print("test-cli 1.0")
    sys.exit()
if sys.argv[-1] == "--help":
    print("proxy --json")
    sys.exit()
if sys.argv[1] in ("resume", "--session-id", "--resume"):
    marker = Path.home() / (Path(sys.argv[0]).name + ".result")
    marker.write_text(json.dumps([os.getcwd(), *sys.argv[1:]]))
    time.sleep(45)
    sys.exit()
''' + PROXY)
        cli.chmod(0o700)
    assert query("claude", "../wrong").get("error")
    assert query("summary", "a") == dict(activity="fileChange", count=1,
                                         started=123, duration=2100)
    print("PASS summary contains only event type, count and timing")
    for tool in ("claude", "codex"):
        result = query(tool, str(folder))
        key = str(uuid.UUID(result["key"]))
        assert result["name"] == "pw-" + tool + "-" + key[:12]
        raw = run("tmux", "display-message", "-p", "-t", result["name"],
                  "#{session_id}.#{session_created}.#{window_id}.#{pane_id}")
        assert result["pane"] == raw.replace("$", "").replace("@", "").replace("%", "")
        marker = root / (tool + ".result")
        for _ in range(50):
            if marker.is_file() and marker.stat().st_size:
                break
            time.sleep(.05)
        expected = ["resume", "--remote", "unix://"] if tool == "codex" else ["--session-id"]
        assert json.loads(marker.read_text()) == [str(folder), *expected, key]
        print("PASS", tool, "fixture argv, exact tmux session, creation time, window and pane")
    assert all("|ok|" in line for line in run(*check).splitlines()[1:])
    print("PASS health check with active tmux and fixture CLIs")
    bundle = "\n".join((src/file).read_text() for file in ("ws-agents.py", "ws-studio.py"))
    for tool in ("claude", "codex"):
        marker = root / (tool + ".result")
        marker.unlink()
        key = str(uuid.uuid4())
        payload = json.dumps(["resume", tool, str(folder), key]).encode()+b"\n"
        response = json.loads(subprocess.check_output([sys.executable, "-I", "-c", bundle, "studio"],
                                                      input=payload, env=env, cwd=root, timeout=16))
        assert response["key"] == key and response["pane"]
        for _ in range(50):
            if marker.is_file() and marker.stat().st_size:
                break
            time.sleep(.05)
        opts = ["--resume"] if tool == "claude" else ["resume", "--remote", "unix://"]
        assert json.loads(marker.read_text()) == [str(folder), *opts, key]
    print("PASS real tmux launched both resume fixtures using exact historical session IDs")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as tmp:
        try:
            main(Path(tmp))
        finally:
            subprocess.run(["tmux", "kill-server"], stderr=subprocess.DEVNULL,
                           env=dict(HOME=tmp, TMUX_TMPDIR=tmp, PATH="/usr/bin:/bin"))
