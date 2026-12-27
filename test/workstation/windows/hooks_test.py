"""Read the literal hook strings and use an isolated, disposable interactive shell."""
from pathlib import Path
import base64
import os
import re
import shutil
import subprocess
import tempfile
import time

src = Path(__file__).resolve().parents[3]
text = (src / "windows/workspace/Integration.cs").read_text()
for name in ("bash", "zsh"):
    if not shutil.which(name):
        print("SKIP missing", name)
        continue
    hook = re.search(r'const string '+name.capitalize()+r'Hook=@"(.*)";', text).group(1).replace('""','"')
    assert '\n' not in hook and len(hook.encode()) < 8192
    with tempfile.TemporaryDirectory() as tmp:
        folder = Path(tmp) / "with space"
        folder.mkdir()
        cmds = [name, "--noprofile", "--norc", "-i"] if name == "bash" else [name, "-f", "-i"]
        env = dict(PATH="/bin:/usr/bin", HOME=tmp, TERM="dumb", HISTFILE="/dev/null",
                   ZDOTDIR=tmp, LANG="C.UTF-8", PS1="test> ")
        script = hook+"\ncd 'with space'\nprintf 'success\\n'\nfalse\nexit 0\n"
        result = subprocess.run(cmds, input=script.encode(), stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                cwd=tmp, env=env, timeout=10, check=True)
        output = result.stdout + result.stderr
        assert (b"file://"+str(folder).encode()) in output
        assert b"\033]777;PW+C\007" in output
        events = re.findall(rb"\033]777;PW\+D;(\d+);(\d+);([A-Za-z0-9+/=]+)\007", output)
        records = [(int(x),int(y),base64.b64decode(z)) for x,y,z in events]
        assert any(x==1 and y<10 and z==b"false" for x,y,z in records),records
        assert any(x==0 and z.startswith(b"printf") for x,y,z in records),records
        print("PASS", name, "command start, exit codes, history, directory with spaces")
