"""Exercise the real OperProgress parser without starting a task or connecting to a game."""
import argparse
import ctypes as ct
import hashlib, json, os, tempfile
from pathlib import Path
from TestCorePackage import core_package

root = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("maa", type=Path, help="MAA directory")
parser.add_argument("store", type=Path, help="MMU catalog directory")
parser.add_argument("mode", choices=("stock","shared"))
parser.add_argument("version", nargs="?", help="Test this shared host version using the provided resources")
parser.add_argument("--sample", type=Path, default=root/"TrainingPlanner/Tests/bin/Release/net10.0-windows/sample.json",
                    help="sample.json written by TrainingPlanner.Tests")
args = parser.parse_args()
if args.version and args.mode != "shared":
    parser.error("An explicit version is only available for shared runtime tests")
maa, store = args.maa.resolve(), args.store.resolve()
sample = json.loads(args.sample.read_bytes())
units = json.loads((root/"TrainingPlanner/Data/operators.json").read_bytes())
tasks = json.loads((maa/"resource/tasks/tasks.json").read_text(encoding="utf-8-sig"))
for n in range(3):
    assert "MiniGame@MaterialSynthesis@Workshop" in tasks[f"OperProgress@MasteryMaterial{n}JumpProcessing"]["next"]
assert "InfrastTrainingMasterybusy" in tasks["InfrastTrainingConfirm"]["next"]
exe = None if args.version else hashlib.sha256((maa/"MAA.exe").read_bytes()).hexdigest().upper()
logs = Path(tempfile.mkdtemp(prefix="mmu-training-"))
host,core,_=core_package(store,"training",version=args.version,exe=exe,assets=logs)
if args.version: print("Resources",maa.name)
lib = maa/"MaaCore.dll"
expected = host["StockCore"]
if args.mode=="shared":
    expected = host["Core"]
    lib=logs/"MaaCore.dll"
    lib.write_bytes(core)
assert hashlib.sha256(lib.read_bytes()).hexdigest().upper()==expected
with os.add_dll_directory(str(maa)):
    native=ct.WinDLL(str(lib))
    def function(name, result, *args):
        fn=getattr(native,"Asst"+name)
        fn.restype=result
        fn.argtypes=list(args)
        return fn
    ptr, text, num = ct.c_void_p, ct.c_char_p, ct.c_int
    assert function("SetUserDir",num,text)(str(logs).encode())
    assert function("LoadResource",num,text)(str(maa).encode())
    obj=function("Create",ptr)()
    assert obj
    try:
        tid=function("AppendTask",num,ptr,text,text)(obj,b"OperProgress",json.dumps(sample,ensure_ascii=False).encode())
        assert tid > 0
        update=function("SetTaskParams",num,ptr,num,text)
        if args.mode=="shared":
            append=function("AppendTask",num,ptr,text,text)
            recovery=logs/"Recovery"
            graph=json.loads((recovery/"resource/tasks/MMUTrainingReturn.json").read_bytes())
            start="OperProgress@ReturnToMasteryPage"
            def check_route(name,seen):
                if name=="OperProgress@MasteryPage": return
                assert name not in seen and (name==start or name.startswith("MMUTraining")), name
                for child in graph[name]["next"]: check_route(child,seen|{name})
            check_route(start,set())
            assert graph[start]["action"]=="DoNothing"
            assert function("LoadResource",num,text)(str(recovery).encode())
            for name in graph:
                assert append(obj,b"Custom",json.dumps(dict(task_names=[name])).encode())>0,name
            print("OK packaged recovery graph resolves without a back loop")
            for kind,params in [(b"Infrast",{"facility":["Training"], "continue_training":True}),
                                (b"OperProgress",{"plans":sample["plans"]})]:
                assert append(obj,kind,json.dumps(params,ensure_ascii=False).encode())>0
                for flag in (False,True,"true",1,None):
                    payload=dict(params,maybe_training_synthesis=flag)
                    test_id=append(obj,kind,json.dumps(payload,ensure_ascii=False).encode())
                    assert (test_id>0)==isinstance(flag,bool),(kind,flag,test_id)
            print("OK both tasks accept only boolean synthesis options")
        checked=0
        for op in units:
            for i in range(len(op["skills"])):
                levels=[0,0,0]
                levels[i]=3
                payload={"plans":[{"name":op["name"],"role":op["role"],"skill_mastery":levels}]}
                assert update(obj,tid,json.dumps(payload,ensure_ascii=False).encode()), payload
                checked+=1
        print("OK",args.mode,host["Version"],checked,"skills and WPF plan accepted")
    finally:
        function("Destroy",None,ptr)(obj)
