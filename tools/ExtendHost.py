"""Build API 1 host adapters without replacing an existing plugin archive."""
import argparse
import json
import shutil
import subprocess
from pathlib import Path
from MMUCatalog import FEATURES, add_runtime, digest, encode

root = Path(__file__).resolve().parents[1]
projects = {
    "stronghold": ("Stronghold/Stronghold", "1.0.1"),
    "training": ("TrainingPlanner/TrainingPlanner", "1.0.1"),
    "deeprecognition": ("DeepRecognition/DeepRecognition", "1.0.0"),
    "protocolrank": ("ProtocolRank/Beta2/MaaRank", "1.0.0-beta.2"),
}


def extend(host_dir, store, dest, core, cecil):
    spec = json.loads((root/"manifest.json").read_bytes())
    host = next(h for h in spec["Hosts"] if h["Exe"] == digest((host_dir/"MAA.exe").read_bytes()))
    version = host["Version"]
    for name, key in [("MAA.dll", "StockGui"), ("MaaCore.dll", "StockCore")]:
        if digest((host_dir/name).read_bytes()) != host[key]:
            raise ValueError("Expected original " + name)
    data = json.loads((store/"catalog.json").read_bytes())
    native = core.read_bytes()
    for marker in [b"maybe_deep", b"maybe_training_synthesis", b"independent roll at V", ("v"+version).encode()]:
        if marker not in native:
            raise ValueError("Missing native feature " + str(marker))
    build = dest/"build"
    src = host_dir/"MAA.dll"
    def compile_module(project, tag, part):
        subprocess.run(["dotnet","build",root/(project+".csproj"),"-c","Release","--artifacts-path",build/"obj",
                        "-o",build/part,"-p:MaaPath="+str(src),"-p:MaaVersion="+version,
                        "-p:ExternalDir="+str(host_dir/"externals"),"-p:Version="+tag,
                        "-p:IncludeSourceRevisionInInformationalVersion=false","--no-incremental","-v:q"],check=True)

    compile_module("SharedGui/SharedGui", "1.0.1", "bridge")
    subprocess.run(["pwsh","-NoProfile","-File",root/"SharedGui/Patch.ps1","-Source",src,
                    "-Bridge",build/"bridge/Maybe.Bridge.dll","-Output",build/"MAA.dll","-CecilPath",cecil],check=True)
    output = {}
    add_runtime(data,output,dict(Version="1.0.1",Host=host,Features=",".join(FEATURES.values())),
                {"MAA.dll":(build/"MAA.dll").read_bytes(),"MaaCore.dll":native})
    for key,(project,tag) in projects.items():
        entry=next(p for p in data["Plugins"] if p["Id"]==key)
        release=next(r for r in entry["Releases"] if r["Manifest"]["Version"]==tag)
        info=release["Manifest"]
        if version in info["Builds"] or version in release.get("Modules",{}):
            raise ValueError("Host already included")
        for path,checksum in info["Baseline"].items():
            if digest((host_dir/path).read_bytes())!=checksum:
                raise ValueError("Changed baseline "+path)
        compile_module(project,tag,key)
        blob=(build/key/(info["Extension"]["Assembly"]+".dll")).read_bytes()
        release.setdefault("Modules",{})[version]=dict(Bytes=len(blob),Sha256=digest(blob))
        output[f"modules-v1/{key}/{tag}/{version}/Plugin.dll"]=blob
    local=dest/"local-plugins"
    if local.exists():
        raise ValueError("Use a fresh output folder")
    shutil.copytree(store,local)
    for path,blob in output.items():
        target=local/path
        target.parent.mkdir(exist_ok=True,parents=True)
        with target.open("xb") as file:
            file.write(blob)
    (local/"catalog.json").write_bytes(encode(data))
    print("Local store ready",local)


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    for field in ["host","store","dest","core"]:
        parser.add_argument(field,type=Path)
    parser.add_argument("--cecil",type=Path,default=Path(
        r"C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE\Extensions\Microsoft\AppCAT\Mono.Cecil.dll"))
    args=parser.parse_args()
    extend(args.host.resolve(),args.store.resolve(),args.dest.resolve(),args.core.resolve(),args.cecil.resolve())
