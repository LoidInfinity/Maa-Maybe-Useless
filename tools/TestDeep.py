"""Replay OperBox against local 1280x720 recordings. Never launch ADB or connect to a device.

Usage: python -B tools/TestDeep.py HOST_DIR CATALOG_DIR FRAMES VERSION [PYTHON_BINDINGS]
FRAMES contains seek4.png (Mechanist at column 6), mechanic.png, top.png,
ines.png, chen.png, chenmod.png, chentop.png and chenbottom.png. Optionally supply
casterlist.png, caster.png and castermod.png for Amiya (Caster). Use
seek1.png and skadi/fiammetta/zumama{,top,bottom}.png for reverse-order and missed swipes.
"""
from pathlib import Path
import sys

start_frames={"maxstar":"top","zumama":"seek1","drift":"seek4","mechanic":"seek4","caster":"casterlist","pair":"top","skadi":"seek1","fiammetta":"seek1"}

if len(sys.argv)>1 and sys.argv[1]=='--fixture':
    work=Path(sys.argv[2])
    op=sys.argv[3]
    frames=Path((work/'frames').read_text(encoding='utf-8'))
    state=work/'frame'
    current=state.read_text(encoding='utf-8')
    case=(work/'case').read_text(encoding='utf-8')
    if op=="frame":
        if case=="drift" and (work/"post_swipe").is_file():
            # Two matching frames settle the list. Then move it before the first tap.
            path=work/"post_swipe"
            n=int(path.read_text())
            path.write_text(str(n+1))
            if n==2:
                current='casterlist'
                state.write_text(current,encoding="utf8")
        if current=="zumama" and not (work/"first_frame").exists():
            # Transient valid but different skill dots must not win.
            (work/"first_frame").touch()
            current="ines"
        sys.stdout.buffer.write((frames/(current+".png")).read_bytes())
    elif op in ('click','swipe'):
        args=[int(float(n)) for n in sys.argv[4:]]
        with (work/'events').open('a',encoding='utf-8') as log:
            print(current,op,*args,file=log)
        if case=='drift' and op=='swipe' and args[0]<args[2]:
            (work/'post_swipe').write_text("0")
        if op=='click':
            x,y=args[:2]
            if x<110 and y<65:
                if case in ('skadi','fiammetta','zumama') and current in (case+'top',case+'bottom'): current=case
                elif current=='castermod': current='caster'
                elif current.startswith('chen') and current!='chen': current='chen'
                elif case=='drift': current='casterlist'
                else: current=start_frames[case]
            elif case=='zumama' and current=='seek1' and 688<=x<=830 and 465<=y<=656:
                current=case
            elif current=='seek1' and 130<=y<=315 and (
                    (case=='skadi' and 535<=x<665) or (case=='fiammetta' and 1010<=x<1140)):
                current=case
            elif x>1030 and 515<y<605 and current in ('skadi','fiammetta','zumama'):
                current=case+'bottom'
            elif current=='casterlist' and 892<=x<=990 and 130<=y<=315:
                current='caster'
            elif x>1030 and 515<y<605 and current=='caster':
                current='castermod'
            elif x>1030 and 515<y<605 and current=='chen':
                current='chenmod'
            elif current=='seek4' and 790<=x<=940 and 130<=y<=315:
                current='mechanic'
            elif current=='top' and 15<=x<=160 and 120<=y<=628:
                current='ines' if y<380 else ('mechanic' if case=='maxstar' else 'chen')
            else:
                (work/'invalid').write_text(str(args),encoding='utf-8')
        elif case in ('skadi','fiammetta','zumama') and current in (case+'top',case+'bottom'):
            if case=='zumama' and not (work/"missed").exists():
                (work/"missed").touch()
            else:
                current=case+('top' if args[3]>args[1] else 'bottom')
        elif current.startswith('chen'):
            current='chentop' if args[3]>args[1] else 'chenbottom'
        state.write_text(current,encoding='utf-8')
    else:
        print(dict(devices="fixture\tdevice",uuid="feedbeef",size="1280 720",version="13",orientation="0")[op])
    sys.exit(0)

import os,json,time,ctypes as ct
from tempfile import mkdtemp

host,catalog,frames=[Path(v).resolve() for v in sys.argv[1:4]]
version=sys.argv[4]
work=Path(mkdtemp(prefix='deep-operbox-'))
script=Path(__file__).resolve()
sys.path.insert(0,str(Path(sys.argv[5]).resolve() if len(sys.argv)>5 else host/'Python'))
from asst.asst import Asst
from asst.utils import InstanceOptionType
os.chdir(work)
print('work',work,flush=True)
resource=work/'resource'
(resource/'tasks').mkdir(parents=True)
cfg=json.loads((host/'resource/config.json').read_bytes())
cfg['options']['taskDelay']=20
cmd=f'[Adb] -S "{script}" --fixture "{work}" '
cfg["connection"]=[dict(configName="Fixture",devices=cmd+"devices",addressRegex="(.+)\tdevice",
    uuid=cmd+"uuid",version=cmd+"version",display=cmd+"size",displayFormat="%d%d",
    orientation=cmd+"orientation",screencapEncode=cmd+"frame",click=cmd+"click [x] [y]",
    swipe=cmd+"swipe [x1] [y1] [x2] [y2]")]
(resource/'config.json').write_text(json.dumps(cfg,ensure_ascii=False),encoding='utf-8')
def put(name,text):
    (work/name).write_text(text,encoding='utf-8')
put('frames',str(frames))
put('case','mechanic')
put('frame','seek4')
from TestCorePackage import core_package
_,payload,_=core_package(catalog,"deeprecognition",version=version)
(work/'MaaCore.dll').write_bytes(payload)
with os.add_dll_directory(str(host)):
    lib=ct.WinDLL(str(work/'MaaCore.dll'))
Asst._Asst__lib=lib
Asst._Asst__set_lib_properties()
assert lib.AsstSetUserDir(str(work).encode())
assert lib.AsstLoadResource(str(host).encode())
received=[]
@Asst.CallBackType
def collect(code,payload,arg):
    msg=json.loads(payload)
    details=msg.get('details',{})
    if isinstance(details,dict) and details.get('done') and 'own_opers' in details:
        received.append(details['own_opers'])
a=Asst(collect)
assert a.set_instance_option(InstanceOptionType.touch_type,'adb')
def replay(case,mask):
    put('frame',start_frames[case])
    put('case',case)
    put('events','')
    nodes={
        'OperBoxBegin':{'algorithm':'JustReturn','action':'DoNothing','next':[]},
        'OperBoxFlagRoleTopROI':{'roi':[5,153,45,42] if case=='zumama' else [dict(mechanic=794,caster=840,pair=18,maxstar=18,skadi=520,fiammetta=1000,drift=794)[case],
                                                 78,115 if case=='drift' else 75,50]},
        'OperBoxFlagRoleBottomROI':{'roi':[680,395,75,50] if case=='zumama' else [18,395,75,50] if case in ('pair','maxstar') else [5,153,45,42]}
    }
    (resource/'tasks/probe.json').write_text(json.dumps(nodes),encoding='utf8')
    assert lib.AsstLoadResource(str(work).encode())
    if not hasattr(a,"fixture_ready"):
        a.fixture_ready=True
        assert a.connect(sys.executable,'fixture','Fixture')
    received.clear()
    assert a.append_task("OperBox",dict(maybe_deep=mask) if mask else {})
    assert a.start()
    deadline=time.monotonic()+55
    time.sleep(.1)
    while a.running() and time.monotonic()<deadline: time.sleep(.05)
    a.stop()
    time.sleep(.2)
    events=Path('events').read_text().splitlines()
    print(version,case,mask,events,received,flush=True)
    assert not Path('invalid').exists() and len(received)==1
    result={r['name']:r for r in received[0]}
    if case=='mechanic':
        m=result['机械师']
        assert len(result)==1 and (m['elite'],m['level'],m['potential'])==(2,73,6)
        assert m.get('deepFields',0)==mask
        assert ('mainSkillLevel' in m)==bool(mask&8)
        assert ('equips' in m)==bool(mask&16)
        if mask&8:
            assert m['mainSkillLevel']==7 and [r['level'] for r in m['skills']]==[2,2,2]
        if mask&16: assert [(e['type'],e['level']) for e in m['equips']]==[('A',1)]
        assert sum(' click ' in e for e in events)==(2 if mask&24 else 0)
    elif case=='maxstar':
        # Inject a full-star panel after a four-potential list reading.
        # The first row remains a negative control, with one gray star arm.
        assert (result['伊内丝']['potential'],result['陈']['potential'])==(1,6)
    elif case=='zumama':
        m=result['森蚺']
        assert len(result)==1 and m['potential']==1
        assert [e['level'] for e in m['skills']]==[3,0,3]
        assert [(e['type'],e['level']) for e in m['equips']]==[('X',0),('Y',1),('A',3)]
        assert sum('swipe 1030 109' in e for e in events)==2 and not m.get('deepEquipUnknown')
    elif case in ('skadi','fiammetta'):
        name,expected=('斯卡蒂',[('X',0),('Y',3)]) if case=='skadi' else ('菲亚梅塔',[('X',0),('Y',1),('A',0)])
        m=result[name]
        assert len(result)==1 and m['potential']==1
        assert [(e['type'],e['level']) for e in m['equips']]==expected
        assert m['equips'][0]['id'].startswith("uniequip_003_")
        assert not m.get('deepEquipUnknown')
    elif case in ('drift','caster'):
        m=result['阿米娅']
        assert len(result)==1 and m['id']=='char_002_amiya'
        assert (m['elite'],m['level'],m['potential'])==(2,50,6)
        assert m['mainSkillLevel']==7 and [r['level'] for r in m['skills']]==[0,0,0]
        assert [(e['type'],e['level']) for e in m['equips']]==[('Y',0)]
        assert sum(' click ' in e for e in events)==4
    else:
        assert len(result)==2
        assert (result['伊内丝']['potential'],result['陈']['potential'])==(1,4)
        assert [r['level'] for r in result['伊内丝']['skills']]==[0,3,0]
        assert [r['level'] for r in result['陈']['skills']]==[3,3,2]
        assert [(e['type'],e['level']) for e in result['陈']['equips']]==[('X',3),('Y',0)]
replay('maxstar',9)
for case in ('zumama','skadi','fiammetta'):
    if (frames/(case+'top.png')).is_file(): replay(case,31)
if (frames/'casterlist.png').is_file():
    replay('drift',31)
    replay('caster',31)
for mask in (31,7,8,16,0):
    replay('mechanic',mask)
if (frames/'chentop.png').is_file(): replay('pair',31)
print('PASS',version)
