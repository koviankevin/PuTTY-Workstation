"""Local fixtures only. Run the same script as the SSH payload."""
from pathlib import Path
import os, sys, base64, json, subprocess, tempfile, time, uuid

src = Path(__file__).resolve().parents[3]/"ssh"
code = (src/"ws-studio.py").read_text()

with tempfile.TemporaryDirectory() as tmp:
    home = Path(tmp)
    env = dict(PATH="/usr/bin:/bin", HOME=tmp, LANG="C.UTF-8")
    def run(*args, error=None):
        out = subprocess.run([sys.executable,"-I","-c",code,"studio"],
                             input=json.dumps(args).encode()+b"\n", timeout=30,
                             cwd=tmp, env=env, check=True, stdout=subprocess.PIPE)
        result = json.loads(out.stdout)
        assert result.get("error") == error, (args[0],result.get("error"),error)
        return result

    run("artifacts",".","100",error="invalid")
    root=home/"測試 ' $(false)"
    root.mkdir()
    f=root/"main.py"
    f.write_text("print(2)\n")
    relative=run("open","./"+root.name+"/main.py")
    assert relative["path"]==str(f)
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
    print("PASS UTF-8 edit, conflict refusal, mode, save and symlink")
    for op in ("history","resume","report","probe","trees","commit","patch","search-git","merge","review"):
        run(op,error="invalid")
    print("PASS retired operations are unavailable")

    p=home/"audit"
    p.mkdir()
    assert str(os.getpid()) in run("process",".",str(os.getpid()))["text"]
    run("process",".","2;false",error="invalid")
    print("PASS process details")
    from hashlib import sha256
    log=root/"-file ' 中文.log"
    term="-完成ok:.*$'()"
    hit=term.upper().encode()
    content=hit+b"\r\n"+b"abc\r\n"*50000+hit+b" "+hit+b"\n"+b"123\n"*48000+hit
    log.write_bytes(content)
    def search(word):
        return run("grep",str(log),word,str(len(content)))
    answer=search(term)
    assert answer["key"]=="grep-v1" and answer["stamp"]==4
    assert len(answer["text"])<400 and term not in answer["text"]
    counts=[]
    for block in answer["text"].splitlines():
        start,length,line,count,digest=block.split(",")
        start,length=int(start),int(length)
        part=content[start:start+length]
        assert int(line)==content[:start].count(b"\n")+1 and part.count(hit)==int(count)
        assert sha256(part).digest()==base64.b64decode(digest)
        counts.append(int(count))
    assert counts==[1,2,1]
    assert search("not found")==dict(version=1,key="grep-v1",stamp=0,text="")
    run("grep",str(log),"bad\npattern",str(len(content)),error="invalid")
    run("grep",str(log),term,"42",error="invalid")
    run("grep",str(link),term,"0",error="unavailable")
    log.write_bytes(b"x"*200000+b"end")
    run("grep",str(log),"end","200003",error="large")
    print("PASS grep UTF-8 literals, CRLF, repeated hits, range hashes, no hits and unsupported inputs")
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
