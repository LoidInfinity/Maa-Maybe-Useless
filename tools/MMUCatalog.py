"""Create and extend an MMU schema 1 store locally. Does not push or publish."""
import argparse
from hashlib import sha256
from io import BytesIO
import json
from pathlib import Path
import re
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED

FEATURES = {"stronghold":"stronghold.independent","training":"training.synthesis",
            "deeprecognition":"operbox.deep","protocolrank":"stronghold.rank"}
def digest(data):
    return sha256(data).hexdigest().upper()

def encode(obj):
    return (json.dumps(obj, ensure_ascii=False, indent=2)+"\n").encode()

def ver(version):
    if not re.fullmatch(r"(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)",version):
        raise ValueError("Expected a version like 1.0.0")
    return tuple(map(int,version.split(".")))

def plugin_ver(version):
    core,sep,labels=version.partition("-")
    if len(version)>96 or not core.isascii() or any(n>2147483647 for n in ver(core)):
        raise ValueError("Bad plugin version")
    if sep and any(not re.fullmatch("[a-zA-Z0-9-]+",s) or
                   (s.isdigit() and s.startswith("0") and len(s)>1) for s in labels.split(".")):
        raise ValueError("Invalid plugin prerelease version")

def archive(files):
    stream=BytesIO()
    with ZipFile(stream,"w") as z:
        for name,blob in sorted(files.items()):
            z.writestr(ZipInfo(name),blob,compress_type=ZIP_DEFLATED,compresslevel=9)
    return stream.getvalue()

def add_runtime(data,output,meta,files):
    version=meta["Version"]
    h=meta["Host"].copy()
    ver(version)
    ver(h["Version"])
    if set(files)!={"MAA.dll","MaaCore.dll"}:
        raise ValueError("Expected the runtime pair")
    if any(r["Version"]==version and r["Host"]["Version"]==h["Version"] for r in data["Runtimes"]):
        raise ValueError("A released runtime is immutable")
    for path,key in [("MAA.dll","Gui"),("MaaCore.dll","Core")]:
        h[key]=digest(files[path])
    payload=archive(files)
    data["Runtimes"].append(dict(Version=version,Host=h,Api=1,Features=meta["Features"],
                                  Sha256=digest(payload),Bytes=len(payload)))
    output[f'runtimes/{version}/{h["Version"]}.zip']=payload

def add_plugin(data,output,meta,assets):
    key,version=meta["Id"],meta["Version"]
    if not re.fullmatch("[a-z][a-z0-9_-]{0,47}",key): raise ValueError("Bad plugin id")
    plugin_ver(version)
    if not assets or any(name.startswith("/") or "\\" in name or ":" in name or
           set(name.split("/")) & {"",".",".."} or name.split("/")[-1].lower() in {"maa.dll","maacore.dll"}
           for name in assets):
        raise ValueError("Plugins may contain only their own modules and resources")
    entry=next((e for e in data["Plugins"] if e["Id"]==key),None)
    if entry is None:
        entry={"Id":key,"Releases":[]}
        data["Plugins"].append(entry)
    if any(r["Manifest"]["Version"]==version for r in entry["Releases"]):
        raise ValueError("A released plugin is immutable")
    entry.update({k:meta[k] for k in ("Name","Summary","Details","Help","Icon") if k in meta})
    need=meta["Runtime"]
    if meta["Extension"]["Api"]!=1: raise ValueError("API 1 required")
    for build in meta["Builds"]:
        ver(build)
        if f"modules/{build}/Plugin.dll" not in assets: raise ValueError("Missing module for "+build)
        if not any(r["Host"]["Version"]==build and ver(r["Version"])>=ver(need["Minimum"])
                   and set(need["Features"].split(","))<=set(r["Features"].split(",")) for r in data["Runtimes"]):
            raise ValueError("No compatible runtime for "+build)
    manifest={k:meta[k] for k in ("Id","Version","Builds","Extension","Runtime","Baseline")}
    manifest["Resources"]={k:digest(v) for k,v in sorted(assets.items())}
    payload=archive({"manifest.json":encode(manifest),**{"assets/"+k:v for k,v in assets.items()}})
    entry["Releases"].append(dict(Manifest=manifest,Bytes=len(payload),Sha256=digest(payload)))
    output[f"packages-v1/{key}/{version}.zip"]=payload

def stronghold_assets(root,resources):
    assets={}
    for path,checksum in resources.items():
        blob=(root/"IndependentBuild"/path).read_bytes()
        if digest(blob)!=checksum:
            raise ValueError("Unexpected source resource: "+path)
        assets[path]=blob

    # Keep the normal event graph intact when adding the Followers route.
    path="Independent/resource/tasks/StrongholdProtocolNavigation.json"
    tasks=json.loads(assets[path])
    overlay=json.loads((root/"Stronghold/Followers.json").read_bytes())
    if tasks.keys() & overlay.keys() != {"StrongholdProtocol@BountyTitle", "StrongholdProtocol@BountyMiddleCard"}:
        raise ValueError("Unexpected collision with another Stronghold event")
    tasks.update(overlay)
    for suffix in ("ConfirmEquipment","WaitForShop"):
        tasks["StrongholdProtocol@"+suffix]["next"].insert(0,"StrongholdProtocol@FollowersAfterSupply")
    assets[path]=json.dumps(tasks,ensure_ascii=False,indent=4).encode()
    return assets

def bootstrap(stage,versions=None,rank_archives=None,online=False):
    root=Path(__file__).resolve().parents[1]
    spec=json.loads((root/"manifest.json").read_bytes())
    hosts=[h for h in spec["Hosts"] if versions is None or h["Version"] in versions]
    builds=[h["Version"] for h in hosts]
    if not builds or (versions is not None and sorted(builds)!=sorted(versions)):
        raise ValueError("Unknown or duplicate host version")
    data=dict(Schema=1,Plugins=[],Runtimes=[])
    output={}
    for host in hosts:
        build=host["Version"]
        files={name:(stage/build/name).read_bytes() for name in ("MAA.dll","MaaCore.dll")}
        if b"Maybe.Bridge.dll" not in files["MAA.dll"]:
            raise ValueError("Missing MMU bridge for "+build)
        markers=[("v"+build).encode(),b"independent roll at V",b"maybe_training_synthesis",b"maybe_deep"]
        if not all(marker in files["MaaCore.dll"] for marker in markers):
            raise ValueError("Missing native runtime features or wrong host for "+build)
        add_runtime(data,output,dict(Version="1.0.1",Host=host,Features=",".join(FEATURES.values())),files)

    modules=[
        ("protocolrank","ProtocolRank","Maybe.ProtocolRank","stronghold.mode","mmu_protocol_rank"),
        ("stronghold","Stronghold","Maybe.Stronghold","stronghold.mode","badge_independent"),
        ("training","TrainingPlanner","Maybe.Training","infrast.panel,infrast.submit,operprogress.filter","maybe_training_synthesis"),
        ("deeprecognition","DeepRecognition","Maybe.DeepRecognition","operbox.deep","maybe_deep"),
    ]
    for key,project,assembly,hooks,marker in modules:
        info=json.loads((root/"tools"/(key+".json")).read_bytes())
        if info["Id"]!=key: raise ValueError("Unexpected plugin id for "+key)
        version=spec["Version"] if key==spec["Id"] else info.get("Version","1.0.0")
        meta=dict(info,Version=version,Builds=builds,Extension=dict(Api=1,Hooks=hooks,Assembly=assembly),
                  Runtime=dict(Minimum="1.0.0",Features=FEATURES[key]),
                  Baseline=spec["Baseline"] if key=="stronghold" else {})
        assets=stronghold_assets(root,spec["Resources"]) if key=="stronghold" else {}
        if key=="protocolrank":
            from ProtocolRankAssets import level_assets
            meta["Extension"]["Mode"]=marker
            meta["Runtime"]["Minimum"]="1.0.1"
            meta["Baseline"]=spec["Baseline"]
            from PrepareProtocolRank import runtime
            assets=level_assets(root,stronghold_assets(root,spec["Resources"]))
            for name,blob in runtime(rank_archives or root/"tools/local/protocol-rank"):
                key_path="Pilot/"+name
                if key_path in assets:
                    raise ValueError("Duplicate asset: "+key_path)
                assets[key_path]=blob
        if key=="training":
            path="Recovery/resource/tasks/MMUTrainingReturn.json"
            assets[path]=(root/project/path).read_bytes()
        for build in builds:
            module=(stage/build/project/(assembly+".dll")).read_bytes()
            if marker.encode("utf-16-le") not in module:
                raise ValueError(f"Unexpected {project} module for {build}")
            assets[f"modules/{build}/Plugin.dll"]=module
        add_plugin(data,output,meta,assets)
    return data,output

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action",choices=["bootstrap","runtime","plugin"])
    parser.add_argument("store",type=Path)
    parser.add_argument("metadata",type=Path,help="JSON file, or build stage for bootstrap")
    parser.add_argument("files",type=Path,nargs="?",help="component folder for plugin or runtime")
    parser.add_argument("--versions",nargs="+",help="subset of hosts to bootstrap")
    parser.add_argument("--online-layout",action="store_true",help="Use catalog-v2.json in a local checkout")
    parser.add_argument("--rank-archives",type=Path,help="Local preview input directory containing reference.zip and match-ai.zip")
    args=parser.parse_args()
    index=args.store/("catalog-v2.json" if args.online_layout else "catalog.json")
    if args.action=="bootstrap":
        if args.files: parser.error("bootstrap requires just the output store and build stage")
        if index.exists(): raise FileExistsError(index)
        data,output=bootstrap(args.metadata,args.versions,args.rank_archives,args.online_layout)
    else:
        if not args.files or args.versions: parser.error("Supply the metadata and component folder")
        data=json.loads(index.read_bytes())
        if data["Schema"]!=1: raise ValueError("Expected an MMU v1 catalog")
        meta=json.loads(args.metadata.read_bytes())
        output={}
        files={p.relative_to(args.files).as_posix():p.read_bytes() for p in args.files.rglob("*") if p.is_file()}
        (add_plugin if args.action=="plugin" else add_runtime)(data,output,meta,files)
    for name,blob in output.items():
        if args.online_layout and name.startswith("packages-v1/protocolrank/"):
            tag="protocolrank-v"+Path(name).stem
            path=args.store.parent/"release-assets"/(tag+".zip")
            print("Upload to the GitHub release for",tag,path)
        else:
            path=args.store/name
        if path.exists() and path.read_bytes()!=blob: raise FileExistsError(path)
        path.parent.mkdir(exist_ok=True,parents=True)
        if not path.exists():
            with path.open("xb") as f: f.write(blob)
        print(name,len(blob),digest(blob))
    temp=index.with_suffix(".json.tmp")
    temp.write_bytes(encode(data))
    temp.replace(index)

if __name__=="__main__":
    main()
