"""Combine the tested MMU files with the verified, previously published model."""
from pathlib import Path
from zipfile import ZipFile
from hashlib import sha256
import json
import sys

here=Path(__file__).resolve().parent
sys.path.insert(0,str(here.parent/"ProtocolRank/Beta2"))
from Package import decision_files
from MMUCatalog import archive, digest

with ZipFile(here/"rank-overlay.zip") as z:
    files={k:z.read(k) for k in z.namelist()}
for key,b in decision_files(Path(sys.argv[1])).items():
    if "assets/"+key in files:
        raise ValueError(key)
    files["assets/"+key]=b
manifest=json.loads(files["manifest.json"])
if {k.removeprefix("assets/"):digest(v) for k,v in files.items() if k!="manifest.json"}!=manifest["Resources"]:
    raise ValueError("Resource mismatch")
data=archive(files)
checksum=sha256(data).hexdigest()
if checksum!="6dc81327927d3f00720c0716c15236cee0e20ce59f69c2d0e4123422ed6ef2e3":
    raise ValueError("Unexpected build "+checksum)
target=here/"protocolrank-v1.0.0-beta.2.zip"
target.write_bytes(data)
target.with_suffix(".zip.sha256").write_text(checksum+"  "+target.name+"\n",encoding="ascii",newline="\n")
print(target.name,len(data),checksum)
