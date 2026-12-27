"""Prepare an offline MMU store with independent test updates, never changing the input."""
from copy import deepcopy
from pathlib import Path
import json, shutil, sys
from zipfile import ZipFile
from MMUCatalog import add_runtime, add_plugin, encode, digest

def fixtures(store,output,alternate):
    source=json.loads((store/"catalog.json").read_bytes())
    assert source["Schema"]==1
    shutil.copytree(store,output)
    data=deepcopy(source)
    def snapshot(name):
        (output/(name+".json")).write_bytes(encode(data))
    def append(files):
        for name,blob in files.items():
            path=output/name
            path.parent.mkdir(parents=True,exist_ok=True)
            with path.open("xb") as s: s.write(blob)
    def update(ver,minimum,features="training.synthesis"):
        p=next(p for p in data["Plugins"] if p["Id"]=="training")
        m=p["Releases"][-1]["Manifest"]
        with ZipFile(output/"packages-v1/training"/(m["Version"]+".zip")) as z:
            assets={k:z.read("assets/"+k) for k in m["Resources"]}
        assets["docs/version.txt"]=ver.encode()
        out={}
        add_plugin(data,out,dict(p,**{k:v for k,v in m.items() if k!="Id"}) |
                   dict(Version=ver,Runtime=dict(Minimum=minimum,Features=features)),assets)
        append(out)
    if any(r["Version"]=="1.0.0" for r in source["Runtimes"]):
        data["Runtimes"]=[r for r in data["Runtimes"] if r["Version"]=="1.0.0"]
        data["Plugins"]=[p for p in data["Plugins"] if p["Id"]!="protocolrank"]
        snapshot("before-rank")
        data=deepcopy(source)
    update("1.0.2","1.0.0")
    snapshot("module")
    latest={}
    for build in sorted(source["Runtimes"],key=lambda r:tuple(map(int,r["Version"].split(".")))):
        latest[build["Host"]["Version"]]=build
    for build in latest.values():
        host=build["Host"]
        version=host["Version"]
        with ZipFile(store/"runtimes"/build["Version"]/(version+".zip")) as z:
            files={k:z.read(k) for k in z.namelist()}
        if version=="6.23.5":
            files["MAA.dll"]=alternate.read_bytes()
            assert digest(files["MAA.dll"])!=host["Gui"]
        out={}
        add_runtime(data,out,dict(build,Version="1.1.0",Features=build["Features"]+",training.extra"),files)
        append(out)
    snapshot("provider")
    update("1.1.0","1.1.0","training.synthesis,training.extra")
    snapshot("required")
    # A newer provider without a peer's capabilities may not evict that peer.
    next(r for r in data["Runtimes"] if r["Host"]["Version"]=="6.23.5" and r["Version"]=="1.1.0")["Features"]="training.synthesis,training.extra"
    snapshot("incompatible")
    data=json.loads((output/"required.json").read_bytes())
    next(p for p in data["Plugins"] if p["Id"]=="deeprecognition")["Releases"][-1]["Manifest"]["Extension"]["Hooks"]="stronghold.mode"
    snapshot("collision")
    assert source==json.loads((store/"catalog.json").read_bytes())
    print("Independent update fixtures ready",output)

if __name__=="__main__":
    fixtures(*map(Path,sys.argv[1:4]))
