"""Offline command-change replay using the packaged MaaCore and a file-only device.

Usage: python -B tools/TestFollowers.py HOST_DIR CATALOG_DIR RECORDINGS VERSION [PYTHON_BINDINGS]
Recordings are 1280x720 PNGs from the game. No real device is connected.
"""
from pathlib import Path
import sys

if len(sys.argv)>1 and sys.argv[1]=="--fixture":
    work=Path(sys.argv[2])
    cmd=sys.argv[3]
    if cmd=="frame":
        sys.stdout.buffer.write(Path((work/"frame").read_text("utf8")).read_bytes())
    elif cmd=="click":
        x,y=map(int,sys.argv[4:6])
        with (work/"clicks").open("a",encoding="utf8") as f:
            print(x,y,file=f)
        current=Path((work/"frame").read_text("utf8"))
        transitions={"supply":"supply-confirm","supply-confirm":"supply-command","supply-command":"supply-command-confirm",
                     "supply-command-confirm":"supply-shop","tactics":"tactics-confirm"}
        if current.stem in transitions:
            (work/"frame").write_text(str(current.with_name(transitions[current.stem]+".png")),"utf8")
        elif 338<=x<=978 and 221<=y<=451:
            side="left" if x<650 else "right"
            (work/"frame").write_text((work/side).read_text("utf8"),"utf8")
    else:
        print({"devices":"fixture\tdevice","uuid":"feedbeef","size":"1280 720",
               "version":"13","orientation":"0"}[cmd])
    sys.exit(0)

import ctypes as ct
import os
import json
import time
from tempfile import mkdtemp

from TestCorePackage import core_package

host, catalog, frames=map(lambda s:Path(s).resolve(),sys.argv[1:4])
v=sys.argv[4]
work=Path(mkdtemp(prefix="followers-"))
_,core,_=core_package(catalog,"stronghold",version=v,assets=work/"assets")
(work/"MaaCore.dll").write_bytes(core)
script=Path(__file__).resolve()
sys.path.insert(0,str(Path(sys.argv[5]).resolve() if len(sys.argv)>5 else host/"Python"))
from asst.asst import Asst
from asst.utils import InstanceOptionType

os.chdir(work)
resource=work/"resource"
(resource/"tasks").mkdir(parents=True)
cfg=json.loads((host/"resource/config.json").read_text("utf-8-sig"))
cfg["options"]["taskDelay"]=20
command=f'[Adb] -S "{script}" --fixture "{work}" '
cfg["connection"]=[dict(configName="Fixture",devices=command+"devices",addressRegex="(.+)\tdevice",
    uuid=command+"uuid",version=command+"version",display=command+"size",displayFormat="%d%d",
    orientation=command+"orientation",screencapEncode=command+"frame",
    click=command+"click [x] [y]",swipe=command+"orientation")]
(resource/"config.json").write_text(json.dumps(cfg,ensure_ascii=False),"utf8")

prefix="StrongholdProtocol@"
nodes={
    "TestDispatch":{"algorithm":"JustReturn","next":[prefix+"BountyTitle","NoPopup"]},
    "TestCommandOnly":{"algorithm":"JustReturn","next":[prefix+"FollowersTitle","NoPopup"]},
    "NoPopup":{"algorithm":"JustReturn"}
}
tasks=json.loads((work/"assets/Independent/resource/tasks/StrongholdProtocolNavigation.json").read_bytes())
for case in ["Tactics","Supply","FollowersTitle","Promote","IndependentPacts"]:
    k=prefix+case
    nodes["Test"+case]={**tasks[k],"action":"DoNothing","next":[],"postDelay":0,"cache":False}
(resource/"tasks/probe.json").write_text(json.dumps(nodes,ensure_ascii=False),"utf8")
for s in ("left","right"):
    (work/s).write_text(str(frames/(s+"1.png")),"utf8")
(work/"frame").write_text(str(frames/"choice1.png"),"utf8")

with os.add_dll_directory(str(host)):
    lib=ct.WinDLL(str(work/"MaaCore.dll"))
Asst._Asst__lib=lib
Asst._Asst__set_lib_properties()
assert lib.AsstSetUserDir(str(work).encode())
for res in (host,work/"assets/Independent",work):
    assert lib.AsstLoadResource(str(res).encode()), (v,res,work)
events=[]
@Asst.CallBackType
def capture(code,payload,_):
    msg=json.loads(payload)
    details=msg.get("details",{})
    if isinstance(details,dict) and "result" in details and code==20001:
        events.append(details["task"].split("@")[-1])

a=Asst(capture)
assert a.set_instance_option(InstanceOptionType.touch_type,"adb")
assert a.connect(sys.executable,"fixture","Fixture"),work

def replay(name,entry,expected,side=None):
    frame=frames/(name+".png")
    assert frame.is_file(),frame
    (work/"frame").write_text(str(frame),"utf8")
    taps=work/"clicks"
    taps.write_text("","utf8")
    events.clear()
    assert a.append_task("Custom",dict(task_names=[entry]))
    assert a.start()
    limit=time.monotonic()+22
    while a.running() and time.monotonic()<limit:
        time.sleep(.03)
    a.stop()
    clicks=[tuple(map(int,row.split())) for row in taps.read_text().splitlines()]
    print(v,name,events,clicks,flush=True)
    sequence=iter(events)
    assert all(k in sequence for k in expected),(expected,work)
    if name=="supply" and entry=="TestDispatch":
        assert len(clicks)==4 and 172<=clicks[0][0]<=460
        clicks=clicks[1:]
        assert len(clicks)==3 and 458<=clicks[0][1]<=515
        assert 344<=clicks[1][0]<=633 and 240<=clicks[1][1]<=450
        assert 344<=clicks[2][0]<=633 and 458<=clicks[2][1]<=515
    elif name=="tactics" and entry=="TestDispatch":
        assert len(clicks)==2 and not any(x.startswith("Followers") for x in events)
        assert all(855<=x<=1146 for x,_ in clicks)
    elif side:
        low=344 if side=="left" else 686
        assert len(clicks)==(1 if name in ("left1","right1") else 2),work
        assert all(low<=x<=low+289 for x,y in clicks),work
        assert 458<=clicks[-1][1]<=515,work
        if len(clicks)==2: assert 240<=clicks[0][1]<=450
    else:
        assert not clicks,work

try:
    for name,side in [("passive-left","left"),("choice1","right"),("passive-left","left")]:
        replay(name,"TestDispatch",["BountyTitle","FollowersTitle","FollowersPassive","FollowersConfirm"],side)
    for side in ("left","right"):
        replay(side+"1","TestDispatch",["BountyTitle","SupplyConfirm"],side)
    replay("active-only","TestDispatch",["FollowersFallback","FollowersConfirm"],"left")
    for name in ("tactics","supply","shop"):
        replay(name,"TestCommandOnly",["NoPopup"])
    replay("shop","TestDispatch",["NoPopup"])
    for name,key in [("tactics","Tactics"),("tactics","Promote"),("supply","Supply"),("shop","IndependentPacts")]:
        replay(name,"Test"+key,["Test"+key])
    replay("tactics","TestDispatch",["Tactics","Promote","SupplyConfirm"])
    replay("supply","TestDispatch",["Supply","RewardIII","ConfirmEquipment","FollowersAfterSupply",
        "FollowersTitle","FollowersPassive","FollowersConfirm","EquipmentShop","Equip"])
    # Reuse the same Asst instance to catch stale OCR caches and profile leaks.
    for profile in ("Original","Independent"):
        assert lib.AsstLoadResource(str(work/"assets"/profile).encode())
        if profile=="Original":
            replay("choice1","TestDispatch",["NoPopup"])
        else:
            replay("choice1","TestDispatch",["FollowersPassive","FollowersConfirm"],"right")
    print("PASS",v,"replay logs",work)
finally:
    a.stop()
    del a
