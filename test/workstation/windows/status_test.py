"""Local Linux test using a temporary Git repository."""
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


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as tmp:
        git_test(Path(tmp))
