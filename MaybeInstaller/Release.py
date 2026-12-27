"""Build the public framework archive without downloading or bundling plugins."""
import argparse
from hashlib import sha256
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED, ZIP_STORED
import xml.etree.ElementTree as ET

here = Path(__file__).resolve().parent
root = here.parent
project = ET.parse(here/"maamaybeuseless.csproj")
version = project.findtext("./PropertyGroup/Version")
if not version or project.findall(".//EmbeddedResource"):
    raise ValueError("Expected a versioned framework without bundled resources")
parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument("--source",type=Path,default=root/"publish")
parser.add_argument("--output",type=Path,default=root)
args=parser.parse_args()
args.output.mkdir(parents=True,exist_ok=True)
exe = args.source/"MMU.exe"
if exe.read_bytes()[:2] != b"MZ":
    raise ValueError("Missing Windows build")
files = {
    exe.name: exe.read_bytes(),
    "使用说明.txt": (here/"使用说明.txt").read_text("utf-8").replace("\n","\r\n").encode("utf-8-sig"),
    "LICENSE": (root/"LICENSE").read_bytes(),
}
out = args.output / f"MMU-v{version}-win-x64.zip"
with ZipFile(out.with_suffix(".tmp"), "w") as z:
    for name, data in files.items():
        z.writestr("MMU/"+name,data,compress_type=ZIP_STORED if name==exe.name else ZIP_DEFLATED)
with ZipFile(out.with_suffix(".tmp")) as z:
    if len(z.namelist())!=len(files) or any(z.read("MMU/"+k)!=v for k,v in files.items()):
        raise ValueError("Unexpected archive contents")
out.with_suffix(".tmp").replace(out)
checksum=sha256(out.read_bytes()).hexdigest()
out.with_suffix(".zip.sha256").write_text(f"{checksum}  {out.name}\n",encoding="ascii",newline="\n")
print(out.name,out.stat().st_size,checksum)
print(exe.name,sha256(files[exe.name]).hexdigest())
