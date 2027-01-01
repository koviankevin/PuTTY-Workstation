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
    row=run("fingerprints",str(f),"")["hits"][0]
    assert "value" not in run("fingerprints",str(f),row["kind"])["hits"][0]
    f.write_text("print(3)\n")
    row2=run("fingerprints",str(f),row["kind"])["hits"][0]
    assert row2["size"]==row["size"] and row2["value"]!=row["value"]
    f.write_text("print(2)\n")
    print("PASS same-size artifact replacement, digest and identity cache")
    folder=root/"子目錄"
    folder.mkdir()
    test_file=folder/"-a ;$中文.log"
    test_file.write_text("one\nERROR [a].\nthree\n")
    (folder/"ignored").symlink_to(f)
    (folder/"image.bin").write_bytes(b"ERROR\0")
    hits=run("search",str(root),"*.log","[a].")
    assert hits["hits"][0]["line"]==2 and hits["hits"][0]["name"]=="子目錄/"+test_file.name
    assert len(run("search",str(root),"","error")["hits"])==1
    assert len(run("search",str(root),"中文","")["hits"])==1
    assert run("search",str(root),"","--help")["hits"]==[]
    assert run("search",str(root),"","\";$(false)")["hits"]==[]
    run("search",str(root),"","",error="invalid")
    manifest=run("manifest",str(root))
    assert manifest["stamp"]==1 and len(manifest["hits"])==4
    assert run("manifest",str(f))["key"]==run("stage",str(f))["key"]
    test_file.write_text("hit\n"*1000)
    hits=run("search",str(root),"*.log","hit")
    assert len(hits["hits"])==200 and hits["detail"]=="partial"
    print("PASS remote search, wildcards, literal text, nested Unicode paths, link skip, manifest and limit")
    assert run("resolve",".")["path"] == str(home)
    block = home/"copy-source.bin"
    block.write_bytes(b"abcde"*1800000)
    dup = home/"copy-result.bin"
    part = ".pw-"+uuid.uuid4().hex+".part"
    token = run("stage",block.name)["detail"]
    offset = run("copychunk",block.name,dup.name,part,token,"0")["stamp"]
    assert offset == 8*1024*1024 and not dup.exists()
    run("copychunk",block.name,dup.name,part,token,str(offset-1),error="conflict")
    assert run("prefix",block.name,"",token,str(offset))["key"]==run("stage",dup.name,part)["key"]
    total=run("copychunk",block.name,dup.name,part,token,str(offset))["stamp"]
    stage=run("stage",dup.name,part)
    assert stage["key"]==run("stage",block.name)["key"]
    run("publish",dup.name,part,stage["detail"],str(total))
    assert dup.read_bytes()==block.read_bytes()
    print("PASS same-session 8 MiB checkpoint, wrong offset rejected, prefix and final digest, publish")
    dup.write_bytes(b"old");dup.chmod(0o640)
    old=run("stage",dup.name)["key"]
    assert run("stage",dup.name,part,"","",old)["stamp"]==0
    (home/part).write_bytes(b"new");(home/part).chmod(0o600)
    candidate=run("stage",dup.name,part,"","",old)
    dup.write_bytes(b"concurrent change")
    run("publish",dup.name,part,candidate["detail"],"3",old,error="conflict")
    assert dup.read_bytes()==b"concurrent change" and (home/part).exists()
    dup.write_bytes(b"old")
    run("publish",dup.name,part,candidate["detail"],"3",old)
    assert dup.read_bytes()==b"new" and dup.stat().st_mode & 0o777 == 0o640
    print("PASS selected replacement, concurrent edit preserved, permission bits and atomic publication")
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
    reply=run("write",str(f),key,value)
    assert f.read_text()=="print('我')\n" and f.stat().st_mode&0o777==0o740
    from hashlib import sha256
    for edit in range(12):
        assert reply["key"]==run("open",str(f))["key"]
        assert reply["detail"]==sha256(f.read_bytes()).hexdigest()
        next_text=("\ufeff測試 %d\r\n"%edit).encode()
        reply=run("write",str(f),reply["key"],base64.b64encode(next_text).decode())
        assert f.read_bytes()==next_text and (f.stat().st_mode&0o777)==0o740
    f.write_bytes(b"external change")
    run("write",str(f),reply["key"],value,error="conflict")
    assert f.read_bytes()==b"external change" and not list(root.glob(".pw-edit-*"))
    print("PASS 12 editor saves, returned digest, rotating version and conflict retention")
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
    for offset in (0,1,262143,262144,262145,len(blob)):
        result=run("prefix",str(p/part),"",state["detail"],str(offset))
        assert result["key"]==sha256(blob[:offset]).hexdigest()
        assert result["stamp"]==offset and result["detail"]==state["detail"]
    for offset in (-1,len(blob)+1):
        run("prefix",str(p/part),"",state["detail"],str(offset),error="conflict")
    run("discard",dest,part,state["detail"],error="conflict")
    run("unchanged",str(p/part),"",state["detail"],str(len(blob)))
    print("PASS remote prefix hashes and 64-bit length checks, nonempty part retained")
    run("publish",dest,part,"1"*64,str(len(blob)),error="conflict")
    run("publish",dest,part,state["detail"],str(len(blob)))
    assert Path(dest).read_bytes()==blob and not (p/part).exists()
    Path(dest).write_bytes(b"!"+blob[1:])
    run("prefix",dest,"",state["detail"],"2048",error="conflict")
    run("unchanged",dest,"",state["detail"],str(len(blob)),error="conflict")
    (p/part).touch(mode=0o600)
    empty=run("stage",str(p/"next"),part)
    run("discard",str(p/"next"),part,empty["detail"])
    assert not (p/part).exists()
    run("stage",dest,part,error="exists")
    (p/part).symlink_to(f)
    run("stage",str(p/"other"),part,error="unavailable")
    print("PASS SHA-256, 32 MiB+67 bytes atomic publish, stale token, duplicate and symlink refusal")
