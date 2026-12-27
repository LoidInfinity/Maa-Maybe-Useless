"""Screen replay and pure route tests. This test never starts ADB."""
import sys
from pathlib import Path
import cv2
import numpy as np
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from Recovery import Route, classify, popup, HOME, PLAY, BRIEF, REPORT, STOP, ACTIONS


def run():
    from Recovery import Deadline, restart_client, pending
    for inherited in (False,True):
        timer=Deadline(inherited)
        assert not timer.due(True,0)
        assert timer.due(True,1)==inherited
        assert not timer.due(False,2)
        for tick in range(3,63):
            assert not timer.due(True,tick)
        assert timer.due(True,63)
        assert not timer.due(True,90)
    package="com.hypergryph.arknights"
    for before,after,launcher,expected in (
        (package,package,package,True),("different",package,package,False),
        (package,"different",package,False),(package,package,"different",False)):
        focus=iter((before,after))
        issued=[]
        def fake(command,**kwargs):
            if "window" in command:
                return ("mCurrentFocus=Window{0123 u0 "+next(focus)+"/com.u8.sdk.U8UnityContext}").encode()
            if "resolve-activity" in command:
                return (launcher+"/com.u8.sdk.U8UnityContext").encode()
            issued.append(command)
            return b"Starting: Intent { ... }"
        assert restart_client(["test","-s","emulator-5554"],fake)==expected
        assert len(issued)==int(expected)
        if issued:
            assert issued[0][3:]==["shell","am","start","-S","-n",package+"/com.u8.sdk.U8UnityContext"]
    print("OK 60s continuous reconnect timer, resets, app identity and launcher")
    orphan=Route()
    for unsafe in ("title","calendar","terminal","event","resume",None):
        assert orphan.step(unsafe) is None and orphan.step(unsafe) is None
    assert not orphan.count
    assert classify(np.zeros((720,1280,3),dtype=np.uint8)) is None
    assert classify(np.zeros((1280,720,3),dtype=np.uint8)) is None
    for start,steps,final,result in (
        ("net",["title","terminal","event","resume"],"play",PLAY),
        ("net",["version","service","title","terminal","event"],"home",HOME),
        ("daily",["calendar","terminal","event","resume"],"report",REPORT),
        ("daily",["supply","calendar","notice","terminal","event"],"brief",BRIEF),
    ):
        route=Route()
        for stage in [start,*steps,final]:
            assert route.step(stage) is None
            assert route.step(None) is None
            assert route.step(stage) is None
            assert route.step(stage)==(result if stage==final else ACTIONS[stage])
    route=Route()
    for n in range(4):
        assert route.step("net") is None
        assert route.step("net")== (STOP if n==3 else ACTIONS["net"])
    test=np.zeros((720,1280,3),np.uint8)
    cv2.rectangle(test,(560,132),(719,170),(255,255,255),-1)
    assert popup(test,lambda c:"今日配给")=="supply"
    assert popup(test,lambda c:"今日配给购买") is None
    cv2.rectangle(test,(560,132),(719,170),(0,0,0),-1)
    cv2.rectangle(test,(460,96),(609,130),(255,255,255),-1)
    assert popup(test,lambda c:"系统公告")=="notice"
    assert popup(test,lambda c:"系统更新") is None
    if len(sys.argv)>1:
        root=Path(sys.argv[1])
        from Layers import read_text
        import Recovery
        from unittest.mock import patch
        def replay(frames, inherited):
            # Actual screenshot inputs, mocked ADB and timer. One operation
            # yields one new frame, even when passing the same image twice.
            calls=[]
            images=iter([(root/(n+".png")).read_bytes() for n in frames for i in range(2)])
            with patch.object(Recovery.subprocess,"check_output",side_effect=lambda *a,**k:next(images)), \
                 patch.object(Recovery.subprocess,"run",side_effect=lambda *a,**k:calls.append(a[0])), \
                 patch.object(Recovery,"restart_client",return_value=True) as launch, \
                 patch.object(Recovery.time,"sleep"):
                result=Recovery.recover(sys.executable,"emulator-5554",inherited)
                return result,launch.call_count,len(calls)
        assert replay(["jlag","llog12","llog13","llterm","lheld","U15break"],True)==(PLAY,1,4)
        assert replay(["U15break"],True)==(PLAY,0,0)
        assert replay(["jlag2","U15break"],False)==(PLAY,0,0)
        assert replay(["l15b","lsynced","llog13","llterm","lheld","lrejoin"],False)==(REPORT,0,5)
        print("OK: stalled ribbon to relaunch, cleared ribbon, short wait and daily report")
        for name in ("jlag","jlag2","h2sync2","llog2","shop1","l15b","h2net","h2sync4","t02waiting"):
            frame=cv2.resize(cv2.imread(str(root/(name+".png"))),(1280,720))
            assert pending(frame,read_text)==(name in ("jlag","jlag2","h2sync2","llog2")),name
        expected={"config_error":"t04re3","net":"h2net llentry3 gnet","service":"lloady","version":"llog11",
                  "title":"llog12 h2sync3","terminal":"llog13 krestore3","daily":"l15b",
                  "calendar":"lsynced","event":"llterm kterm h2terminal","resume":"lheld",
                  "home":"jhome level19 lvl20","brief":"T01bcheck","play":"shop1 prep1 l14battle strat1 squad1 U15break T05/receipts/131300",
                  "report":"lrejoin i14res",None:"lsync h2sync4 sync4 l15stage h2map t01r1check testday1"}
        for label,images in expected.items():
            for name in images.split():
                screen=cv2.imread(str(root/(name+".png")))
                if screen is not None and screen.shape[:2]==(540,960):
                    screen=cv2.resize(screen,(1280,720),interpolation=cv2.INTER_AREA)
                assert screen is not None and classify(screen)==label, (name, label, classify(screen))
        for img,roi in (("h2net",(460,518,578,683)), ("llog12",(552,584,552,625)),
                        ("lsynced",(590,660,950,1098)), ("lheld",(649,697,1120,1250))):
            screen=cv2.imread(str(root/(img+".png")))
            y,ye,x,xe=roi
            screen[y:ye,x:xe]=0
            assert classify(screen) is None,img
        print("OK",sum(len(names.split()) for names in expected.values()),"captures and four incomplete prompts")
    print("OK recovery routing, retry limits, ambiguous images and daily overlays")


if __name__=="__main__":
    run()
