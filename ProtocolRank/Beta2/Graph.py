"""Build-time compiler for the MaaCore Custom tasks. No scripting runtime on the client."""
import json
import shutil
from pathlib import Path

HERE = Path(__file__).resolve().parent
P = "MMURankPlay"
BASE = "MMURank"
REGION = json.loads((HERE / "Regions.json").read_bytes())


def ocr(roi, *words, line=False):
    return dict(algorithm="OcrDetect", text=list(words), cache=False, roi=roi, withoutDet=line)


def match(key, roi=None, threshold=.84):
    return dict(template=P + key + ".png", roi=roi or REGION[key], cache=False, templThreshold=threshold)


def swipe(x, y, tx=None, ty=None, ms=18):
    return dict(action="Swipe", specificRect=[x, y, 2, 2],
                rectMove=[tx if tx is not None else x, ty if ty is not None else y, 2, 2],
                specialParams=[ms, 0, 1, 1])


def graph(operator_names=()):
    tasks = json.loads((HERE.parent / "Tasks/Rank.json").read_bytes())
    # In combat the reconnect banner is centred. Other screens show it on
    # the right. A partial suffix such as 接中 is never enough to restart.
    for kind in ("Waiting","Sync","Transit","Settling","Collect"):
        tasks[BASE+kind]["roi"]=[460,594,627,124]
    tasks[BASE+"Network"]["text"]+=["战斗将重新进行","当前网络连接中断"]
    # A 32 ms fling can leave MiniTouch on the original selection twice.
    # Keep the effective drag at 320 ms on both controller families.
    seek=BASE+"Seek"
    tasks[seek+"_Adb"]=dict(tasks[seek])
    tasks[seek]["specialParams"]=[320,0,10,10]
    for key in ("Enter","Independent","SyncPoll"):
        node=tasks[BASE+key]
        tasks[BASE+key+"_Adb"]=dict(node,next=[
            name+"_Adb" if name in (seek,BASE+"Independent") else name for name in node["next"]])
    def add(key, recognize=None, delay=650, then=(), **kw):
        name = P + key
        if name in tasks:
            raise ValueError(name)
        node = dict(recognize or {"algorithm": "JustReturn"}, postDelay=delay, **kw)
        if then:
            node["next"] = [k if k.startswith(BASE) else P+k for k in then]
        tasks[name] = node
    def scan(keys, end):
        add(end, delay=1300)
        targets = [end]
        for key, spec in reversed(keys):
            add(key, spec, 0, targets)
            add(key+"Miss", None, 0, targets)
            targets = [key, key+"Miss"]
        return targets
    # One callback after each completed scan. A missed field never inherits a
    # value from an earlier screen. Recognition-only chains have no input.
    cells = [("Round", [479,20,35,26]), ("Gold",[1187,515,26,26]),
             ("Slots",[1248,377,29,28]), ("Life",[789,20,57,26]), ("Roll",[1180,420,31,26])]
    cells += [("FreeRoll",[1154,414,81,35]),("ZeroSlots",[1256,378,23,28])]
    cells += [("LockText",[1004,440,97,42]),("FullText",[475,482,330,35])]
    for i,x in enumerate((63,225,387)):
        cells += [("Lv"+str(i), [x-44,582,88,48]), ("Up"+str(i), [x-17,519,34,28])]
    for i in range(6):
        x = 203+162*i
        cells += [("Name"+str(i),[x-50,671,127,26]), ("Cost"+str(i),[x-11,523,22,20])]
    readings = scan([("Empty",match("Empty",threshold=.943))]+[(k,ocr(r,line=True)) for k,r in cells],"Decide")
    add("Collapsed",ocr([1112,636,158,77],"展开"))
    # Do not press either destructive button. Require both labels on the
    # overlay before closing it at the distinct top-right X.
    # The host OCR can read 并 as 井 on the red buttons. Still require
    # both complete captions before touching the close icon.
    replacement=("销毁并替换","销毁井替换")
    add("ReplaceLeft",ocr([735,561,245,66],*replacement),0,["ReplaceClose","Idle"])
    add("ReplaceClose",ocr([1002,561,248,66],*replacement),740,**swipe(1231,187))
    add("Expand",ocr([1112,636,158,77],"展开"),1050,**swipe(1190,674))
    add("Quick",match("Shop",threshold=.80),900)
    add("QuickText",ocr([1103,78,177,71],"准备就绪"),900)
    # Read-only queue extension for slow recognizer / decision callbacks.
    add("Hold",delay=2300)
    add("Shop", match("Shop",threshold=.8),0,readings)
    add("ReadyText",ocr([1103,78,177,71],"准备就绪"),0,readings)
    rewards = scan([("Card"+str(i),ocr([x-70,235,226,95])) for i,x in enumerate([331,673,1015])],"Pick")
    add("Reward",ocr([124,11,318,93],"悬赏决策","战术决策","机密商店"),0,rewards)
    for i,x in enumerate((317,659,1000)):
        add("CardOK"+str(i),ocr([x-139,417,278,113],"确认选择"),1250,action="ClickSelf")
        add("CardAt"+str(i),ocr([124,11,318,93],"悬赏决策","战术决策","机密商店"),600,
            ["CardOK"+str(i),"Again"],**swipe(x,320))
    add("Question",ocr([236,198,841,198],"未部署","未上场","空余","可上场","可放置",
                     "确认准备","剩余资金将在离开休整期时清空","未使用","继续作战","确认开始","是否直接开始","未装备","还有空位"),
        0,["Warning","Idle"])
    add("Warning",dict(template="MiniGame@SPA@ConfirmHint.png",roi=[806,409,245,135],cache=False),360)
    add("Allow",dict(template="MiniGame@SPA@ConfirmHint.png",roi=[806,409,245,135],cache=False),
        1100,action="ClickSelf")
    add("Open",ocr([402,5,434,77],"确认本局信息"),1200,**swipe(1087,655))
    add("Strategy",match("strategy",threshold=.78),0,["Selected","DefaultText","Bonus","Page"])
    add("Selected",ocr([974,308,306,168],"复奏","二重奏"),800)
    add("Bonus",match("Bonus",[573,139,683,573],.71),850,action="ClickSelf")
    add("Page")
    add("Scroll",ocr([506,5,301,72],"选择策略"),1000,**swipe(1033,602,1033,288,375))
    add("ToTop",ocr([506,5,301,72],"选择策略"),1100,**swipe(1020,211,1020,636,80))
    add("Default",match("Amiya",[625,140,247,207],.88),900,action="ClickSelf")
    add("DefaultText",ocr([973,300,307,174],"阿米娅"))
    add("Choose",ocr([965,602,315,116],"确认选择"),1100,action="ClickSelf")
    add("Squad",match("squad",threshold=.78),0,["NeedPair","NeedOne","TeamOK","Again"])
    positions=(849,984,1111)
    bans=scan([("Ban"+str(i),ocr([x-59,291,118,50],"本局禁用","禁用")) for i,x in enumerate(positions)],"Form")
    add("NeedPair",ocr([1178,204,100,56],"0/2",line=True),0,bans)
    add("NeedOne",ocr([1178,204,100,56],"1/2",line=True),0,bans)
    for k,x in enumerate(positions):
        add("Pair"+str(k),match("squad",threshold=.78),650,**swipe(x,192))
    add("TeamOK",ocr([964,600,316,120],"准备就绪"),1600,action="ClickSelf")
    add("Again",delay=260)
    add("Idle",delay=1100)
    for i in range(10):
        add("Sell"+str(i),match("Shop",threshold=.80),1000,**swipe(193+81*i,474,1190,601,630))
        add("InspectUnit"+str(i),match("Shop",threshold=.8),350,["UnitName","NoUnit"],**swipe(193+81*i,474))
    # Ignore the small emblem above the title (sometimes recognised as 风).
    add("UnitName",dict(ocr([4,164,241,72],*operator_names),fullMatch=True),300)
    add("NoUnit",delay=300)
    add("BoardName",dict(ocr([4,164,241,72],*operator_names),fullMatch=True),600)
    add("NoBoard",delay=600)
    for slot,cx in enumerate((526,604,681,758,836)):
        add("InspectGear"+str(slot),match("Shop",threshold=.8),140,["GearName","NoGear"],**swipe(cx,404))
        for dst in range(10):
            add(f"EquipReserve{slot}{dst}",match("Shop",threshold=.8),540,
                **swipe(cx,404,round(137+dst*99.66),604,560))
    add("GearName",ocr([4,164,241,72]),380)
    add("NoGear",delay=300)
    add("CloseDetail", match("Shop",threshold=.8),320,**swipe(1043,335))
    for i in range(6):
        x=203+162*i
        add("Buy"+str(i), match("Shop",threshold=.8),120,["Pay"+str(i),"Again"],**swipe(x,600))
        add("Pay"+str(i),ocr([x-77,648,155,68],"确认购买","免费领取","确认领取","确认选择","免费获取"),
            360,**swipe(x,684))
    for i,x in enumerate((63,225,387)):
        add("Raise"+str(i),ocr([x-55,635,110,60],"升级"),140,["UpgradeOK"+str(i),"Again"],**swipe(x,658))
        add("UpgradeOK"+str(i),ocr([x-59,627,118,92],"确认","确定"),350,**swipe(x,679))
    for k,x,y in [("RollNow",1195,460),("Lock",1043,460),("Start",1181,111)]:
        add(k,match("Shop",threshold=.8),750 if k=="RollNow" else 450,**swipe(x,y))
    for y,(cy,spacing) in enumerate([(234,77),(298,79),(367,83),(441,86.3)]):
        for x in range(7):
            cx=round(640+(x-2)*spacing)
            # Source coordinates use the open shop. Dropping a unit uses
            # the collapsed camera after the game hides the shop.
            sx=round(640+(x-2.5)*[65.6,67.6,69.6,72.2][y])
            sy=[177,231,288,348][y]
            add(f"InspectCell{x}{y}",match("Shop",threshold=.80),470,
                ["BoardName","NoBoard"],**swipe(sx,sy))
            for ty,(py,pitch) in enumerate([(234,77),(298,79),(367,83),(441,86.3)]):
                for tx in range(7):
                    if (tx,ty)!=(x,y):
                        add(f"Position{x}{y}{tx}{ty}",match("Shop",threshold=.8),70,
                            **swipe(sx,sy,round(640+(tx-2)*pitch),py,570))
            for slot in range(10):
                add(f"Recall{x}{y}{slot}",match("Shop",threshold=.8),470,
                    **swipe(sx,sy,round(137+slot*99.66),604,560))
            add(f"Retire{x}{y}",match("Shop",threshold=.8),980,**swipe(sx,sy,1190,601,590))
            for slot in range(10):
                add(f"Move{slot}{x}{y}",match("Shop",threshold=.80),70,
                    **swipe(193+slot*81,474,cx,cy,570))
            for slot,src in enumerate((526,604,681,758,836)):
                add(f"Equip{slot}{x}{y}",match("Shop",threshold=.8),540,
                    **swipe(src,404,cx,cy,560))
            for direction,dx,dy in (("right",205,0),("left",-205,0),("up",0,-195),("down",0,195)):
                add(f"Face{x}{y}{direction}",None,270,**swipe(cx,cy,cx+dx,cy+dy,280))
    # Recovery only visits verified sites and never attempts account switching.
    add("Prompt",match("okay",threshold=.84),1200,**swipe(640,489))
    for kind,phrase in [("RetryWave","战斗将重新进行"),("LostMatch","当前网络连接中断")]:
        add(kind,ocr([356,275,574,108],phrase),0,[kind+"OK","Idle"])
        add(kind+"OK",ocr([548,444,188,80],"确认"),1300,**swipe(631,484))
    for name,keys,x,y in [
        ("Title",["title","manager","player"],640,513), ("Calendar",["calendar","checked","close"],1215,68),
        ("Terminal",["terminal","base"],982,157), ("Event",["event","event_icon"],1095,246),
        ("Resume",["regular","resume","solo"],1107,651)]:
        for i,key in enumerate(keys):
            end=i==len(keys)-1
            signal=match(key,threshold=.83)
            if key=="event":
                signal=ocr([1010,96,234,425],"卫戍协议")
            if key=="event_icon":
                signal=ocr([1010,96,234,425],"规程")
            if key=="manager":
                signal=ocr([648,641,223,74],"账号管理","帐号管理")
            if key=="player":
                signal=ocr([531,538,225,57],"玩家")
            if key=="resume":
                signal=ocr([1106,645,160,65],"断线重连")
            if key=="solo":
                signal=ocr([904,532,165,64],"个人模拟")
            add(name+str(i),signal,850 if end else 0,
                [] if end else [name+str(i+1),"Idle"])
        confirm=ocr([507,452,263,107],"开始唤醒") if name=="Title" else match(keys[-1],threshold=.83)
        if name=="Resume":
            confirm=ocr([1106,645,160,65],"断线重连")
        if name=="Event":
            add("GoEvent",ocr([1010,96,234,425],"卫戍协议"),1650,action="ClickSelf")
        else:
            add("Go"+name,confirm,1650,**swipe(x,y))
    # Paid/monthly reward layouts can show the signed label on a yellow
    # footer. Keep the original grey template, calendar icon and close check.
    add("CalendarSigned",ocr([942,584,183,76],"已签到"),0,["Calendar2","Idle"])
    tasks[P+"Calendar0"]["next"].insert(1,P+"CalendarSigned")
    add("ResumeText",ocr([1106,645,160,65],"断线重连"),0,["Resume2","Idle"])
    add("CheckInBanner",ocr([267,172,194,108],"限时签到活动"),0,["CheckInDate","Idle"])
    add("CheckInDate",ocr([21,584,413,84],"结束时间"),500)
    add("GoCheckInDate",ocr([267,172,194,108],"限时签到活动"),1200,**swipe(1245,100))
    for k,roi,words,x,y in [("Supply",[460,100,360,110],["今日配给"],640,640),
                            ("Notice",[300,75,580,90],["活动公告","系统公告"],1200,66)]:
        add(k,ocr(roi,*words))
        add("Go"+k,ocr(roi,*words),1200,**swipe(x,y))
    add("Lobby",dict(template="MMURankIndependent.png",roi=[972,586,308,134],cache=False))
    add("Difficulty",dict(template="MMURankStart.png",roi=[967,580,313,140],cache=False))
    add("Briefing",ocr([402,5,434,77],"确认本局信息"))
    watch=[BASE+"Network",BASE+"Transit",BASE+"Victory",BASE+"Defeat",
           "Strategy","Squad","Reward","Question","Collapsed","Shop","ReadyText"]
    # Keep the post-refresh scan in this process task. A delayed click
    # callback cannot drain the queue or repeat the refresh.
    add("RollFast",match("Shop",threshold=.8),750,
        watch[:-2]+["Quick","QuickText","Idle"],**swipe(1195,460))
    add("Look",None,160,watch+["Idle"])
    add("Recover",None,650,watch+["Title0","Calendar0","Terminal0","Event0","Lobby","Resume0",
                                 "ResumeText","CheckInBanner","Notice","Supply","Difficulty","Briefing","Idle"])
    tasks[BASE+"TransitPoll"]["next"]=[BASE+"Network",BASE+"Transit",P+"Again"]
    for key in ("Observe","Watch","Recover"):
        del tasks[BASE+key]
    # Boss camera positions the board and hand half a tile to the right.
    # The shop and the drop target for sales stay anchored to the HUD.
    for name,node in list(tasks.items()):
        if not name.startswith(tuple(P+a for a in ("Move","Position","Equip","InspectGear","InspectUnit","InspectCell","Sell","Retire","Recall"))):
            continue
        def right(rect):
            return [rect[0]+40,*rect[1:]]
        tasks[name+"_Right"]=dict(node,specificRect=right(node["specificRect"]),
            rectMove=right(node["rectMove"]) if name.startswith(P+"Inspect") else node["rectMove"])
    # ClickRect uses the host's normal tap handler. The classic ADB backend
    # multiplies drag times by ten in the supported stock configurations.
    for name,node in list(tasks.items()):
        if node.get("action")!="Swipe":
            continue
        if node["specificRect"]==node["rectMove"]:
            node["action"]="ClickRect"
            del node["rectMove"], node["specialParams"]
        elif name.startswith(P):
            ms,*other=node["specialParams"]
            tasks[name+"_Adb"]=dict(node,specialParams=[max(1,round(ms/10)),*other])
    for k,node in tasks.items():
        for target in node.get("next",[]):
            assert target in tasks, (k,target)
    return tasks


def build(path,operator_names=()):
    resource=Path(path)/"resource"
    (resource/"tasks").mkdir(exist_ok=True,parents=True)
    (resource/"tasks/Rank.json").write_text(json.dumps(graph(operator_names),ensure_ascii=False,separators=(",",":")),encoding="utf8")
    shutil.copytree(HERE/"Templates",resource/"template",dirs_exist_ok=True)


if __name__=="__main__":
    import sys
    build(sys.argv[1])
