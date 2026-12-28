"""Validate a tested Windows ZIP and publish it to the designated GitHub release."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import tempfile
import zipfile


ROOT = Path(__file__).resolve().parents[1]
REPO = "koviankevin/PuTTY-Workstation"
GH_REPO = f"github.com/{REPO}"
APP = "PuTTY-Workstation"
GUI = APP + ".exe"
MANIFEST = "SHA256SUMS.txt"


def require(condition, message):
    if not condition:
        raise SystemExit(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT)


def make_package(package, commit, directory):
    """Use the tested single executable and only allowlisted files from the tag."""
    files = {GUI: (directory / GUI).read_bytes()}
    for name in ("LICENCE", "README.md", "CHANGELOG.md", "WINDOWS-QA.md"):
        files[name] = git("show", f"{commit}:{name}")
    files["START.txt"] = git("show", f"{commit}:windows/workspace/START.txt")
    entries = git("ls-tree", "-r", "--name-only", commit, "--", "screenshots").decode()
    for name in entries.splitlines():
        if re.fullmatch(r"screenshots/[a-zA-Z0-9_-]+\.png", name):
            files[name] = git("show", f"{commit}:{name}")
    files["README.md"] = files["README.md"].replace(
        b"](test/workstation/windows/README.md)",
        f"](https://github.com/{REPO}/blob/{commit}/test/workstation/windows/README.md)".encode())
    files[MANIFEST] = "".join(f"{digest(files[k])}  {k}\n" for k in sorted(files)).encode("ascii")
    with zipfile.ZipFile(package, "x", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for name in sorted(files):
            z.writestr(f"{APP}/{name}", files[name])


def check_package(tag, package, pack_from=None):
    require(re.fullmatch(r"v\d+\.\d+\.\d+(?:-preview)?", tag), "Invalid version tag")
    version = tag[1:].split("-")[0]
    require(package.name == f"{APP}-{tag[1:]}-win64.zip", "ZIP name does not match tag")
    commit = git("rev-parse", "--verify", f"refs/tags/{tag}^{{commit}}").decode().strip()
    if pack_from:
        make_package(package, commit, pack_from)

    def source(name):
        return git("show", f"{commit}:{name}")

    log = source("CHANGELOG.md")
    heading = re.search(rf"(?m)^## {re.escape(tag)}(?:[ \t].*)?$", log.decode())
    require(heading, "Missing changelog section")
    changes = log.decode()[heading.end():].split("\n## ", 1)[0].strip()
    require(changes, "Empty changelog section")
    require(f'Workstation {version} (' in source("version.h").decode(), "Wrong source version")
    required = {GUI, "LICENCE", "README.md", "WINDOWS-QA.md", "CHANGELOG.md", MANIFEST}
    files = {}
    with zipfile.ZipFile(package) as z:
        for item in z.infolist():
            prefix = APP + "/"
            name = item.filename.removeprefix(prefix)
            require(item.filename.startswith(prefix) and name not in files and
                    (name in required or name == "START.txt" or
                     re.fullmatch(r"screenshots/[a-zA-Z0-9_-]+\.png", name)),
                    f"Unexpected or duplicate ZIP entry: {item.filename}")
            files[name] = z.read(item)
    require(required <= files.keys(), f"Missing ZIP entries: {required - files.keys()}")
    sums = files.pop(MANIFEST).decode("ascii").splitlines()
    require(sorted(sums) == sorted(f"{digest(data)}  {name}" for name, data in files.items()),
            "Internal checksums do not match the package")
    for name in files:
        if name in {"CHANGELOG.md", "LICENCE", "WINDOWS-QA.md"} or name.startswith("screenshots/"):
            require(files[name] == source(name), f"ZIP differs from tagged source: {name}")
    gui = files[GUI]
    require(f"Workstation {version} (".encode() in gui and
            (version + ".0\0").encode("utf-16le") in gui, "Wrong executable version")
    require(b"Workstation.UI.dll" in gui and b"Workspace.xaml" in gui, "Missing embedded UI")
    offset = int.from_bytes(gui[60:64], "little")
    require(gui[:2] == b"MZ" and gui[offset:offset+6] == b"PE\0\0\x64\x86",
            "Expected a Windows x64 executable")
    for marker in ("WS_TEST_FORMAT", "results.txt", "synthetic.png"):
        require(all(marker.encode(enc) not in gui for enc in ("ascii", "utf-16le")),
                "Test binary detected")
    return commit, changes, gui


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tag")
    parser.add_argument("package", type=Path)
    parser.add_argument("--pack-from", type=Path, help="Create a new ZIP from the tested executable")
    parser.add_argument("--visibility", choices=("public", "private"), default="public",
                        help="Require the specified repository visibility. Does not change visibility.")
    parser.add_argument("--gh", default="gh", help="GitHub CLI path")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--publish", action="store_true", help="Create a new release")
    mode.add_argument("--verify", action="store_true", help="Check an existing release")
    args = parser.parse_args()
    tag, package = args.tag, args.package.resolve()
    commit, changes, gui = check_package(tag, package, args.pack_from)
    sha = digest(package.read_bytes())
    print(f"Checked {commit}  {package.name}  {sha}", flush=True)
    if not (args.publish or args.verify):
        return

    detached = package.with_suffix(".zip.sig")
    signed = tuple(map(int,tag[1:].split("-")[0].split("."))) >= (1,8,0)
    if signed:
        require(detached.is_file() and detached.stat().st_size == 384,
                "Missing detached release signature")
        import base64
        from cryptography.hazmat.primitives import hashes
        from cryptography.hazmat.primitives.asymmetric import rsa, padding
        pem = git("show", f"{commit}:windows/workspace/Distribution.cs")
        pinned = re.search(br"<Modulus>([^<]+)</Modulus><Exponent>AQAB</Exponent>", pem)
        require(pinned, "Missing RSA key in tagged release")
        modulus = int.from_bytes(base64.b64decode(pinned[1], validate=True), "big")
        key = rsa.RSAPublicNumbers(65537, modulus).public_key()
        key.verify(detached.read_bytes(), package.read_bytes(), padding.PKCS1v15(), hashes.SHA256())

    def gh(*cmd):
        return subprocess.check_output([args.gh, *cmd]).decode("utf-8")

    def check_remote():
        def api(path):
            return json.loads(gh("api", "--hostname", "github.com", f"repos/{REPO}" + path))
        repo = api("")
        require(repo["full_name"] == REPO and repo["visibility"] == args.visibility
                and repo["private"] == (args.visibility == "private") and repo["id"] == 1512207090,
                "Wrong repository or visibility")
        require(api(f"/commits/{tag}")["sha"] == commit, "Remote tag mismatch")

    check_remote()
    preview = tag.endswith("-preview")
    signature = "執行檔未經 Authenticode 簽章。"
    if signed:
        signature += "免安裝包另附專案 RSA-SHA256 分離簽章 (.zip.sig)。"
    base = f"https://github.com/{REPO}/blob/{tag}/"
    changes = changes.replace("](WINDOWS-QA.md)", f"]({base}WINDOWS-QA.md)")
    notes = (
        f"[直接下載 {GUI}](https://github.com/{REPO}/releases/download/{tag}/{GUI}) 即可執行。"
        f"需要說明文件和專案簽章時，請下載 **{package.name}** 及對應的 **.zip.sig**。\n\n"
        f"這是基於 PuTTY 的非官方 Windows x64 版本。{signature}[使用說明]({base}README.md) · "
        f"[測試範圍及限制]({base}WINDOWS-QA.md)\n\n"
        f"### 本版更新\n\n{changes}\n\n### EXE 的 SHA-256\n\n    {digest(gui)}\n\n### ZIP 的 SHA-256\n\n    {sha}\n"
    )
    with tempfile.TemporaryDirectory(prefix="putty-release-") as temp:
        out = Path(temp)
        standalone = out / GUI
        standalone.write_bytes(gui)
        manifest = out / MANIFEST
        manifest.write_bytes(f"{sha}  {package.name}\n".encode("ascii"))
        repo_args = ["--repo", GH_REPO]
        if args.publish:
            notes_file = out / "release.md"
            notes_file.write_text(notes, encoding="utf-8")
            flags = ["--prerelease", "--latest=false"] if preview else []
            print(gh("release", "create", tag, str(standalone), str(package), str(manifest),
                     *([str(detached)] if signed else []), *repo_args,
                     "--verify-tag", "--title", f"PuTTY Workstation {tag} · Windows x64",
                     "--notes-file", str(notes_file), *flags).strip(), flush=True)
        release = json.loads(gh("release", "view", tag, *repo_args, "--json",
                                "tagName,isDraft,isPrerelease,assets,url"))
        require(release["tagName"] == tag and not release["isDraft"] and
                release["isPrerelease"] == preview, "Unexpected release state")
        expected = {GUI: digest(gui), package.name: sha, MANIFEST: digest(manifest.read_bytes())}
        if signed:
            expected[detached.name] = digest(detached.read_bytes())
        require(expected.keys() <= {a["name"] for a in release["assets"]}, "Missing assets")
        dest = out / "download"
        dest.mkdir()
        gh("release", "download", tag, *repo_args, "--dir", str(dest),
           "--pattern", GUI, "--pattern", package.name, "--pattern", MANIFEST,
           *(["--pattern", detached.name] if signed else []))
        for name, checksum in expected.items():
            require(digest((dest / name).read_bytes()) == checksum, f"Download differs: {name}")
        check_remote()
        print("VERIFIED", release["url"], args.visibility, "prerelease" if preview else "stable",
              "downloaded assets match")


if __name__ == "__main__":
    main()
