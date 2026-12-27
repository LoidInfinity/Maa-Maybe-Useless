"""Exercise the solo bounty confirmation without connecting to a device."""
from pathlib import Path
import sys
from unittest.mock import patch

import cv2
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from maa.controller import Controller
from agent.actions import NativeMaaActions
from agent.geometry import PixelPoint
from agent.vision import RewardDecisionReading, RewardOptionReading, StrongholdVision
import Grid
import Shop


def panel(center):
    img = np.zeros((720, 1280, 3), np.uint8)
    img[220:224,center-142:center+142] = 229
    img[459:513,center-144:center+144] = 229
    img[473:499,center-68:center+68:3] = 10
    return img


def test():
    for msg,correct in [
            ("悬赏·飞行Ⅱ 为自身接下来两场作战添加1只暴鸽 将其击倒者获得2资金 可放置","暴鸰"),
            ("悬赏·频次I 为自身接下来两场作战添加1只磨袭 将其击倒者获得1资金","磨砻")]:
        row=RewardOptionReading(2, msg[:6], (1000,360), 0., msg)
        fixed=Grid.normalize_bounty(row)
        assert correct in fixed.raw_text and fixed.col_idx == row.col_idx and row.tap_point == fixed.tap_point
        for partial in (msg.replace("两场","下场"), msg.replace("资金","生命"), msg.replace("1只","3只")):
            ambiguous=RewardOptionReading(2, msg[:6], (1000,360), 0., partial)
            assert Grid.normalize_bounty(ambiguous) is ambiguous
    pace=Grid.ReadyPace()
    assert [pace.allow(3,t) for t in (0,2,4,6,10,12,17,20)]==[True]*3+[False,False,True,False,True]
    assert not pace.allow(None,22)
    assert pace.allow(4,22)
    first = panel(317)
    for center in (317, 659, 1001):
        assert Grid.bounty_confirm(panel(center)) == (center, 486)
    assert Grid.bounty_confirm(first | panel(659)) is None
    assert Grid.bounty_confirm(first[:700]) is None
    for region in (slice(217,231), slice(452,516)):
        broken = first.copy()
        broken[region] = 0
        assert Grid.bounty_confirm(broken) is None

    # Do not infer a confirmation outside of the verified solo bounty screen.
    result = RewardDecisionReading("bounty", "悬赏决策", [])
    with patch.object(StrongholdVision, "read_reward_decision_screen", return_value=result) as read, \
         patch.object(NativeMaaActions, "click") as click:
        Grid.configure()
        with patch.object(Controller, "post_swipe") as press:
            from types import SimpleNamespace
            ctrl=SimpleNamespace(post_swipe=press)
            for x,y,ms in ((1150,459,80),(1214,460,145),(1146,114,80),(1200,115,120),(317,486,80)):
                Controller.post_click(ctrl,x,y)
                press.assert_called_with(x,y,x,y,ms)
        vision = object.__new__(StrongholdVision)
        detect = vision.read_reward_decision_screen
        assert detect(None, first).confirm_point == (317,486)
        assert not detect(None, first, coop_mode=True).confirm_point
        read.return_value = RewardDecisionReading("tactical_reward", "战术决策", [])
        assert not detect(None, first).confirm_point
        read.return_value = None
        assert detect(None, first) is None
        actor = object.__new__(NativeMaaActions)
        actor.w, actor.h = 1280,720
        actor.click(PixelPoint(310,313), "选中奖励:悬赏")
        actor.click(PixelPoint(659,486), "确认选择奖励")
        assert click.call_count == 1
        actor.click(PixelPoint(317,486), "确认选择奖励")
        assert click.call_count == 2
        from unittest.mock import Mock
        actor.ctrl,actor.dry_run=Mock(),False
        actor.ctrl.post_screencap().wait().get.return_value=first
        actor.click(PixelPoint(310,313), "选中奖励:悬赏")
        actor.click(PixelPoint(310,313), "二次点击确认奖励")
        assert click.call_count == 2
        actor.click(PixelPoint(317,486), "确认选择奖励")
        assert click.call_count == 3
        actor.click(PixelPoint(317,486), "确认选择奖励")
        assert click.call_count == 3
        actor.click(PixelPoint(659,313), "选中奖励:悬赏")
        assert click.call_count == 4
        actor.ctrl.post_screencap().wait().get.return_value=np.zeros_like(first)
        actor.click(PixelPoint(659,486), "确认选择奖励")
        assert click.call_count == 4
        actor.ctrl.post_screencap().wait().get.return_value=panel(659)
        actor.click(PixelPoint(659,486), "确认选择奖励")
        assert click.call_count == 5
    if len(sys.argv)>1:
        root = Path(sys.argv[1])
        for name, expected in (("ireward",(317,486)), ("bounty",None), ("level19",None), ("eend",None)):
            image=cv2.imread(str(root / (name+".png")))
            assert Grid.bounty_confirm(image) == expected
            assert bool(Shop.controls_visible(image)) == (name=="bounty")
        for t,expected in (("175818",None),("175819",(659,486)),("175834",(659,486)),("175918",None)):
            frame=cv2.imread(str(root/"U15r"/"popup"/(t+"_8.png")))
            assert Grid.bounty_confirm(cv2.resize(frame,(1280,720)))==expected
        vision=object.__new__(StrongholdVision)
        vision.data_dir=root/"Vision/stronghold_rl_ai/data"
        bank=vision._load_strategy_portrait_bank()
        vision.strategies_meta={s:(s,"",18) for s in bank["ids"]}
        cols=(718,858,998,1138)
        page=cv2.imread(str(root/"strat1.png"))
        assert not Grid.find_bonus(vision,page,bank,cols)
        assert len(Grid.grid_entries(vision,page,[718]))>=12
        # Isolate the portrait, without a card border or neighbouring cards.
        target=bank["bgr32"][bank["ids"].index("band_bonus")].astype(np.uint8)
        for x,y in ((858,514),(858,525),(718,170),(998,410),(1138,613)):
            frame=page.copy()
            frame[y-60:y+60,x-60:x+60]=cv2.resize(target,(120,120))
            hit=Grid.find_bonus(vision,frame,bank,cols)
            assert hit and hit.tap_point[0]==x and abs(hit.tap_point[1]-y)<=4, (x,y,hit)
        print("OK: 5 isolated portraits, no false positive on first page")
    print("OK: solo reward confirmation, column mismatch and non-reward screens")


if __name__ == "__main__":
    test()
