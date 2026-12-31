"""Create a separate offline beta catalog from a verified v1.0.0-beta.1 archive."""
from pathlib import Path
import argparse, json, sys
from hashlib import sha256
from zipfile import ZipFile
from tempfile import TemporaryDirectory
from shutil import copyfile
import Graph

sys.path.insert(0,str(Graph.HERE.parents[1]/"tools"))
from MMUCatalog import add_plugin,encode

PREVIOUS="9efd42b4a92a9ee2051b66752076d0d7ec9430ebd298eef95734c31a438d748a"
MANIFEST="97322cdbdf485ff887743a334da29a4b751e73f04f44e3a20dad2b6cb9cec908"
SOURCE="ff8cfc6344fef13f61594439b80285fb151fa14274c2e7e6f48a3e39dd14a66d"
VERSION="1.0.0-beta.2"


def decision_files(package):
    if sha256(package.read_bytes()).hexdigest()!=PREVIOUS:
        raise ValueError("Unexpected source package")
    with ZipFile(package) as z:
        prefix="assets/Pilot/stronghold_maa/models/alphaark/"
        def verified(file,digest):
            b=z.read(prefix+file)
            if sha256(b).hexdigest()!=digest:
                raise ValueError(file)
            return b
        manifest=verified("manifest.json",MANIFEST)
        files={"Decision/manifest.json":manifest, "Decision/AlphaArk-source.zip":verified("AlphaArk-source.zip",SOURCE)}
        for name,digest in json.loads(manifest)["sha256"].items():
            files["Decision/"+name]=verified(name,digest)
        for name in ("README.md","portable.default","licenses/StrongholdAssistant/LICENSE",
                     "licenses/StrongholdAssistant/LICENSE.upstream","licenses/StrongholdAssistant/NOTICE"):
            files["Decision/"+name]=z.read(prefix+name)
        return files


def build(store,modules,out):
    if store.resolve()==out.resolve() or store.resolve() in out.resolve().parents:
        raise ValueError("Use a separate output folder")
    data=json.loads((store/"catalog.json").read_bytes())
    p=next(p for p in data["Plugins"] if p["Id"]=="protocolrank")
    release=next(r for r in p["Releases"] if r["Manifest"]["Version"]=="1.0.0-beta.1")
    assets=decision_files(store/"packages-v1/protocolrank/1.0.0-beta.1.zip")
    assets["Native/RankReader.dll"]=(modules/"Native/RankReader.dll").read_bytes()
    with TemporaryDirectory() as tmp:
        operators=json.loads(assets["Decision/data/chess.json"])
        Graph.build(tmp,sorted({v["name"] for v in operators.values() if v.get("name")}))
        for f in Path(tmp).rglob("*"):
            if f.is_file():assets["Active/"+f.relative_to(tmp).as_posix()]=f.read_bytes()
    meta={**p,**release["Manifest"],"Version":VERSION}
    meta["Summary"]="独立模拟冲级 · MAA 原生识别和操控"
    meta["Details"]=p["Details"][:2]+[
        "开局重抽默认开启，高风险组合每局最多重抽一次，可能节省反复挑战的时间。解锁 20 级默认停止，可勾选继续挑战。",
        "休整时扫描棋盘，根据位置特征、详情姓名与操作回执核对阵容。",
        "截图、界面识别与触控由 MaaCore 执行。商店批量识别复用 MAA 自带的识别库与模型。AlphaArk 只接收局面数据。",
        "沿用 MAA 的触控设置。支持 MiniTouch 与默认 ADB 滑动时长补偿，无需安装额外的 Python 或 MaaFramework。",
        "感谢 Archettto 和 AlphaArk 贡献者提供决策模型，项目地址 https://github.com/Archettto/alpha-ark",
        "感谢 bluenight258 及 Arknights Stronghold AI 贡献者提供 AlphaArk CPU 适配。"]
    meta["Help"]=p["Help"][:2]+[
        "两个开关按 MAA 配置分别保存。勾选继续后会反复挑战 20 级，直到手动停止或触发安全保护。",
        "测试版可能存在未知问题，请谨慎使用。首次请在旁观察，无法确认地图、存档或操作时可能停止。",
        "国服默认主题，16:9 画面。模型仅限非商业用途。持续等待连接约一分钟后尝试由 MAA 重启配置的客户端。"]
    for build in meta["Builds"]:
        module=(modules/build/"ProtocolRank/Maybe.ProtocolRank.dll").read_bytes()
        if b"MaaPlayer" not in module or b"Python" in module:
            raise ValueError(build)
        assets[f"modules/{build}/Plugin.dll"]=module
    for key in assets:
        if any(s in key.lower() for s in ("python","/pilot/",".py","/ocr/","maaframework","onnxruntime","opencv","maatouch")):
            raise ValueError(key)
    payload={}
    add_plugin(data,payload,meta,assets)
    for f in store.rglob("*.zip"):
        to=out/f.relative_to(store)
        to.parent.mkdir(parents=True,exist_ok=True)
        if not to.exists():copyfile(f,to)
    for name,b in payload.items():
        (out/name).write_bytes(b)
        print(name,sha256(b).hexdigest(),len(b),len(assets)+1)
    (out/"catalog.json").write_bytes(encode(data))


if __name__=="__main__":
    ap=argparse.ArgumentParser(description=__doc__)
    for name in ("store","modules","out"):ap.add_argument(name,type=Path)
    build(**vars(ap.parse_args()))
