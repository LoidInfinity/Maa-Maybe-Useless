"""Offline integration test of the packaged recursive workshop plugin.

Pass HOST, LOCAL_CATALOG, and a fixture directory. The fixtures are private
1280x720 game recordings. parent.png shows a polymerization preparation,
child.png shows a concentrated rock, and satisfied.png shows a filled order.
Both recipes must be at quantity 1. No emulator or real ADB is used.
Only the parent/child navigation markers, count ROI and loot transition are
simulated. The native recursion, OCR, item recognition, stock checks, actions
and completion callbacks run on the actual packaged MaaCore.
"""
from pathlib import Path
import sys

if sys.argv[1]=="--fixture":
    root=Path(sys.argv[2])
    op=sys.argv[3]
    state=root/"frame"
    current=state.read_text()
    if op=="frame":
        sys.stdout.buffer.write((root/(current+".png")).read_bytes())
    elif op in ("click","swipe"):
        args=list(map(int,sys.argv[4:]))
        with (root/"events").open("a") as stream:
            print(current,op,*args,file=stream)
        if op=="click":
            x,y=args
            if current=="parent" and 670<x<740 and 230<y<310:
                state.write_text("child")
            elif current=="satisfied" and 250<x<350 and 130<y<230:
                state.write_text("parent")
            elif 935<x<1279 and 560<y<717:
                state.write_text("satisfied")
    else:
        print(dict(devices="fixture\tdevice",uuid="feedbeef",size="1280 720",version="13",orientation="0")[op])
    sys.exit(0)

import os, json, ctypes as ct, shutil, time
from hashlib import sha256
from tempfile import mkdtemp

host,store,frames=[Path(arg).resolve() for arg in sys.argv[1:4]]
work=Path(mkdtemp(prefix='workshop-'))
print(work,flush=True)
sys.path.insert(0,str(host/'Python'))
from asst.asst import Asst
from asst.utils import InstanceOptionType
script=Path(__file__).resolve()
os.chdir(work)
for name in ("parent.png","child.png","satisfied.png"):
    shutil.copyfile(frames/name,work/name)
resource=work/"resource"
(resource/"tasks").mkdir(parents=True)
(resource/"template").mkdir()
cfg=json.loads((host/"resource/config.json").read_bytes())
cfg["options"]["taskDelay"]=20
cmd=f'[Adb] -S "{script}" --fixture "{work}" '
cfg["connection"]=[dict(configName="Fixture",devices=cmd+"devices",addressRegex="(.+)\tdevice",
    uuid=cmd+"uuid",version=cmd+"version",display=cmd+"size",displayFormat="%d%d",
    orientation=cmd+"orientation",screencapEncode=cmd+"frame",click=cmd+"click [x] [y]",
    swipe=cmd+"swipe [x1] [y1] [x2] [y2]")]
(resource/"config.json").write_text(json.dumps(cfg,ensure_ascii=False),encoding='utf-8')
from TestCorePackage import core_package
_,payload,_=core_package(store,"training",exe=sha256((host/'MAA.exe').read_bytes()).hexdigest().upper())
(work/'MaaCore.dll').write_bytes(payload)
with os.add_dll_directory(str(host)):
    lib=ct.WinDLL(str(work/'MaaCore.dll'))
Asst._Asst__lib=lib
Asst._Asst__set_lib_properties()
assert lib.AsstSetUserDir(str(work).encode())
assert lib.AsstLoadResource(str(host).encode())
events=[]
@Asst.CallBackType
def collect(code,payload,arg):
    msg=json.loads(payload)
    what=msg.get('what','')
    if what.startswith("MaterialSynthesis"):
        events.append((what,msg.get("details",{})))
        print(events[-1],flush=True)
a=Asst(collect)
assert a.set_instance_option(InstanceOptionType.touch_type,'adb')
prefix="MiniGame@MaterialSynthesis@"
def marker(name,x,y):
    shutil.copyfile(work/(name+".png"),resource/"template"/("QA"+name+".png"))
    return dict(template="QA"+name+".png",roi=[0,0,1280,720],templThreshold=0.999,
                action="ClickRect",specificRect=[x,y,2,2],postDelay=30)
enter=marker("parent",700,270)
back=marker("satisfied",285,172)
missing_child=marker("child",700,270)
def test(blocked):
    nodes={"RequiredCount":dict(roi=[1080,340,62,64]),
           "Ingredient1Available":back if blocked=="root" else enter,
           "Ingredient1Unavailable":dict(missing_child if blocked=="child" else enter,action="DoNothing"),
           "HasParent":back,"Start":dict(next=[],postDelay=40)}
    (resource/"tasks/probe.json").write_text(json.dumps({prefix+k:v for k,v in nodes.items()}))
    assert lib.AsstLoadResource(str(work).encode())
    Path("frame").write_text('parent')
    Path("events").write_text("")
    assert a.connect(sys.executable,'fixture','Fixture')
    events.clear()
    assert a.append_task("Custom",dict(task_names=[prefix+"Begin"]))
    assert a.start()
    deadline=time.monotonic()+90
    time.sleep(.2)
    while a.running() and time.monotonic()<deadline: time.sleep(.08)
    a.stop()
    time.sleep(.25)
    print(Path("events").read_text(),flush=True)
    def values(label): return [d for key,d in events if key=="MaterialSynthesis"+label]
    if blocked:
        assert not values("Craft") and values("Failed")[0]["result"]=="insufficient_resources"
        clicks=Path("events").read_text().splitlines()
        assert len(clicks) == (1 if blocked=="child" else 0)
        assert [d["depth"] for d in values("Material")]==([0,1] if blocked=="child" else [0])
        assert not values("Completed")
    else:
        assert [d["depth"] for d in values("Material")]==[0,1]
        assert [(d["material_id"],d["count"]) for d in values("Craft")]==[("30014",1),("30115",1)]
        assert len(values("Return"))==len(values("Completed"))==1 and not values("Failed")
        assert Path("frame").read_text()=="satisfied"
    print("OK","blocked "+blocked if blocked else "recursive",flush=True)
test(None)
test("child")
test("root")
