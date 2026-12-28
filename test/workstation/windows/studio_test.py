"""Local fixtures only. Run the same script as the SSH payload."""
from pathlib import Path
import os, sys, base64, json, subprocess, tempfile, time, uuid

src = Path(__file__).resolve().parents[3]/"ssh"
code = (src/"ws-studio.py").read_text()

with tempfile.TemporaryDirectory() as tmp:
    home = Path(tmp)
    env = dict(PATH="/usr/bin:/bin", HOME=tmp, LANG="C.UTF-8",
               GIT_CONFIG_NOSYSTEM="1")
    def run(*args, error=None):
        out = subprocess.run([sys.executable,"-I","-c",code,"studio"],
                             input=json.dumps(args).encode()+b"\n", timeout=30,
                             cwd=tmp, env=env, check=True, stdout=subprocess.PIPE)
        result = json.loads(out.stdout)
        assert result.get("error") == error, (args[0],result.get("error"),error)
        return result

    def git(where,*args):
        subprocess.run(["git","-C",str(where),*args],check=True,env=env,stdout=subprocess.DEVNULL)

    run("artifacts",".","100",error="invalid")
    root=home/"測試 ' $(false)"
    root.mkdir()
    folder=home/"branch one"
    path=str(root)
    git(root,"init","-q")
    git(root,"symbolic-ref","HEAD","refs/heads/main")
    git(root,"config","user.name","Test")
    git(root,"config","user.email","qa@localhost")
    f=root/"main.py"
    f.write_bytes(b"print(1)\r\n")
    git(root,"add",".")
    git(root,"commit","-qm","first")
    base=run("baseline",path)
    st=run("trees",path)
    assert len(st["entries"])==1 and st["branch"]=="main"
    def params(s,dest=str(folder),branch="feature/ui",target=""):
        return [path,s["key"],s["branch"],dest,branch,target]
    run("create",*params(st,branch="feature/../bad"),error="git")
    run("create",*params(st))
    assert len(run("trees",path)["entries"])==2
    run("create",*params(st),error="exists")
    g=folder/"main.py"
    g.write_text("print(2)\n")
    run("remove",*params(st,target=st["key"]),error="dirty")
    git(folder,"commit","-am","second")
    newer=run("trees",str(folder))
    target=newer["key"]
    run("merge",*params(st,target=st["key"]),error="stale")
    assert "print(2)" in run("compare",*params(st,target=target))["text"]
    run("remove",*params(st,target=target),error="git")
    run("merge",*params(st,target=target))
    assert "M  main.py" in run("delta",path,base["key"])["text"]
    run("remove",*params(run("trees",path),target=target))
    assert not folder.exists()
    git(root,"show-ref","--verify","refs/heads/feature/ui")
    print("PASS git create, compare, stale, dirty, unmerged refusal, merge, clean and branch retained")
    relative=run("open","./"+root.name+"/main.py")
    assert relative["path"]==str(f) and run("trees","./"+root.name)["path"]==path
    key=relative["key"]
    value=base64.b64encode("print('我')\n".encode()).decode()
    assert "+print" in run("preview",str(f),key,value)["text"]
    assert "print(2)" in f.read_text()
    f.write_text("other\n")
    run("write",str(f),key,value,error="conflict")
    assert f.read_text()=="other\n"
    f.chmod(0o740)
    key=run("open",str(f))["key"]
    run("write",str(f),key,value)
    assert f.read_text()=="print('我')\n" and f.stat().st_mode&0o777==0o740
    link=root/"link"
    link.symlink_to(f)
    run("open",str(link),error="unavailable")
    run("baseline",path,error="dirty")
    print("PASS UTF-8 diff, conflict refusal, mode, save, symlink and dirty baseline")
    for op in ("history","resume","report","probe"):
        run(op,error="invalid")
    print("PASS retired operations are unavailable")

    p=home/"audit"
    p.mkdir()
    git(p,"init","-q")
    git(p,"config","user.name","Test")
    git(p,"config","user.email","qa@localhost")
    n="code file.py"
    f=p/n
    f.write_bytes(b'old\r\nsame\r\nbefore\r\n')
    git(p,"add",n)
    git(p,"commit","-qm","begin work")
    base=run("baseline",str(p))["key"]
    f.write_bytes(b'new\r\nsame\r\nafter\r\n')
    assert run("review",str(p),base)["entries"][0]["title"]==n
    assert "new" in run("patch",str(p),base)["text"]
    args=[str(p),base,base,n]
    data=run("compare-file",*args)
    assert len(data["entries"])==2 and data["text"].startswith("old")
    patch=run("undo-preview",*args,data["key"],"0")
    assert "+old" in patch["text"] and f.read_bytes().startswith(b"new")
    run("undo",*args,data["key"],"0")
    assert f.read_bytes()==b"old\r\nsame\r\nafter\r\n"
    run("undo",*args,data["key"],"all",error="conflict")
    latest=run("compare-file",*args)
    git(p,"add",n)
    run("undo",*args,latest["key"],"all",error="conflict")
    git(p,"restore","--staged",n)
    run("undo",*args,latest["key"],"all")
    assert f.read_bytes()==b"old\r\nsame\r\nbefore\r\n"
    run("compare-file",str(p),base,base,"../outside",error="stale")
    assert run("search",str(p),"SAME")["entries"][0]["stamp"]==2
    assert run("search-git",str(p),"work")["entries"][0]["key"]==base
    assert "begin work" in run("commit",str(p),base[:12])["text"]
    assert str(os.getpid()) in run("process",".",str(os.getpid()))["text"]
    run("process",".","2;false",error="invalid")
    print("PASS checkpoint block and file restore, conflict, staged/path refusals, Git search, commit and PID")
    from hashlib import sha256
    part=".pw-"+uuid.uuid4().hex+".part"
    dest=str(p/"destination")
    assert run("stage",dest,part)["stamp"]==0
    blob=os.urandom(32*1024*1024+67)
    (p/part).write_bytes(blob)
    (p/part).chmod(0o600)
    state=run("stage",dest,part)
    assert state["key"]==sha256(blob).hexdigest()
    run("publish",dest,part,"1"*64,str(len(blob)),error="conflict")
    run("publish",dest,part,state["detail"],str(len(blob)))
    assert Path(dest).read_bytes()==blob and not (p/part).exists()
    run("stage",dest,part,error="exists")
    (p/part).symlink_to(f)
    run("stage",str(p/"other"),part,error="unavailable")
    print("PASS SHA-256, 32 MiB+67 bytes atomic publish, stale token, duplicate and symlink refusal")
