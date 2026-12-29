"""Build portable GlideDesk archives with .NET 10, Python 3.11+ and rcodesign."""
from pathlib import Path
import argparse
import hashlib
import sys
import plistlib
import shutil
import subprocess
import tarfile
import zipfile

root = Path(__file__).resolve().parent
targets = ("win-x64", "linux-x64", "osx-arm64", "osx-x64")
parser = argparse.ArgumentParser()
parser.add_argument("--out", type=Path, default=root / ".artifacts")
parser.add_argument("--rid", choices=targets)
parser.add_argument("--signer", default="rcodesign")
parser.add_argument("--archives-only", action="store_true")
args = parser.parse_args()
output = args.out.resolve()
output.mkdir(exist_ok=True, parents=True)
checksums = []
for rid in ([args.rid] if args.rid else targets):
    mac = rid.startswith("osx")
    folder = output / rid
    bundle = folder / "GlideDesk.app"
    dest = bundle / "Contents" / "MacOS" if mac else folder
    folder.mkdir(exist_ok=True)
    if not args.archives_only:
        if dest.exists() and any(dest.iterdir()):
            raise SystemExit(f"Choose an empty output location for {dest}.")
        command = ["dotnet", "publish", str(root / "GlideDesk.csproj"), "--self-contained",
                   "true", "-c", "Release", "-r", rid, "-o", str(dest), "-p:PublishSingleFile=true"]
        if not mac:
            command.extend(["-p:IncludeNativeLibrariesForSelfExtract=true",
                            "-p:EnableCompressionInSingleFile=true"])
        subprocess.run(command, check=True)
        if mac:
            contents = bundle / "Contents"
            (contents / "Resources").mkdir(exist_ok=True)
            shutil.copy(root / "App" / "GlideDesk.icns", contents / "Resources")
            metadata = dict(CFBundleName="GlideDesk", CFBundleDisplayName="GlideDesk",
                CFBundleExecutable="GlideDesk", CFBundleIconFile="GlideDesk.icns",
                CFBundleIdentifier="com.gptmadeit.glidedesk", CFBundlePackageType="APPL",
                CFBundleVersion="2", CFBundleShortVersionString="0.2.0",
                LSMinimumSystemVersion="14.0", NSHighResolutionCapable=True,
                NSLocalNetworkUsageDescription="Discover and connect to your other GlideDesk computers.")
            (contents / "Info.plist").write_bytes(plistlib.dumps(metadata))
            if sys.platform == "darwin":
                subprocess.run(["codesign", "--deep", "--force", "--sign", "-", str(bundle)], check=True)
                subprocess.run(["codesign", "--verify", "--strict", "--deep", str(bundle)], check=True)
            else:
                subprocess.run([args.signer, "sign", str(bundle)], check=True)
                signature = subprocess.check_output([args.signer, "print-signature-info", str(dest / "GlideDesk")])
                assert b"CodeDirectory" in signature and b"com.gptmadeit.glidedesk" in signature
    shutil.copytree(root / "Notices", folder / "Notices", dirs_exist_ok=True)
    shutil.copy(root / "QUICKSTART.md", folder)
    name = f"GlideDesk-{rid}"
    paths = sorted(f for f in folder.rglob("*") if f.is_file())
    program = dest / ("GlideDesk.exe" if rid.startswith("win") else "GlideDesk")
    assert program in paths
    if rid.startswith("linux"):
        archive = output / (name + ".tar.gz")
        with tarfile.open(archive, "w:gz", compresslevel=4) as tf:
            for path in paths:
                info = tf.gettarinfo(str(path), arcname="GlideDesk/" + path.relative_to(folder).as_posix())
                info.mode = 0o755 if path == program else 0o644
                info.uid = info.gid = 0
                info.uname = info.gname = ""
                with path.open("rb") as src:
                    tf.addfile(info, src)
    else:
        archive = output / (name + ".zip")
        with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as z:
            for path in paths:
                entry = zipfile.ZipInfo.from_file(path, path.relative_to(folder).as_posix())
                entry.create_system = 3
                entry.external_attr = (0o100755 if path == program or path.suffix == ".dylib" else 0o100644) << 16
                z.writestr(entry, path.read_bytes(), compress_type=zipfile.ZIP_DEFLATED, compresslevel=4)
    with archive.open("rb") as f:
        digest = hashlib.file_digest(f, "sha256").hexdigest()
    checksums.append(f"{digest}  {archive.name}\n")
    print(archive.name, digest, flush=True)
(output / ("SHA256SUMS" if not args.rid else args.rid + ".sha256")).write_text("".join(checksums), encoding="ascii", newline="\n")
