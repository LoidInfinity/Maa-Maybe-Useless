"""Replay refresh receipts, with no emulator or controller input."""
from copy import deepcopy
from pathlib import Path
import sys
from types import SimpleNamespace as Fields
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from agent.alphaark_live import AlphaArkTurn, _UnconfirmedShopAction
import Shop


def state():
    cards = {i: Fields(kind="operator",name=name,bought=False,uncertain=False)
             for i,name in enumerate(("定期存折","罗比菈塔","锡人","莎草","斯卡蒂","赫德雷"))}
    return Fields(round_num=10, is_rest_phase=True, is_ready=False, is_battle=False,
                  in_promo_pick=False, raw_ready="准备就绪", shop_expanded=True,
                  money=12, hand_full=False, level=4, refresh_cost=1, free_refreshes=0, upgrade_pending=False,
                  uncertain_shop_slots=set(), sold_shop_slots=set(), shop_capacity=6, shop_cards=cards)


def settle(change, free=0):
    s = state()
    turn = object.__new__(AlphaArkTurn)
    s.free_refreshes = free
    s.refresh_cost = 0 if free else 1
    turn._pending_refresh = (s.money, free, turn._shop_sig(s))
    turn._pending_freeze = False
    turn.st = s
    fresh = deepcopy(s)
    change(fresh)
    frames = iter([1,2,3])
    turn.frame = lambda: next(frames)
    turn.context = None
    turn.k = 1.0
    o = turn.owner = Fields(_check_auto_input=lambda:None, _state_round_token=lambda s:s.round_num,
        read_live_state=lambda *a, **k:fresh, vision=Fields(has_detail_panel=lambda f:False))
    turn._remember_shop_action()
    with patch("time.sleep"):
        try:
            _, frame = turn.verify_shop_action(object(), s, 0)
        except _UnconfirmedShopAction:
            return "ambiguous"
    if getattr(o, "_alpha_skip_refresh_round", None) == 10:
        assert frame==3 and o._alpha_pending_shop is None
        return "hold"
    return "paid"


def check_delayed():
    import numpy as np
    frame=np.zeros((720,1280,3), dtype="uint8")
    frame[438:480,1125:1260]=(2,175,219)
    frame[97:132,1110:1253]=(186,225,12)
    assert Shop.controls_visible(frame)
    def retry(*,old=False,prior=False,shift=False,late=False,blur=False,credit=12,free=0,handoff=False):
        s=state()
        s.money=credit
        s.free_refreshes=free
        if free:s.refresh_cost=0
        turn=object.__new__(AlphaArkTurn)
        turn.st=s
        turn.context=None
        turn.k=1
        turn._pending_refresh=(credit,free,turn._shop_sig(s))
        turn._pending_freeze=False
        fresh=deepcopy(s)
        if shift:fresh.shop_cards[0].name="星极"
        if late:fresh.money-=1
        readings=iter([s,s,s,fresh])
        pics=iter([frame,frame,frame,frame*0 if blur else frame])
        turn.frame=lambda:next(pics)
        owner=turn.owner=Fields(_check_auto_input=lambda:None,_state_round_token=lambda value:value.round_num,
            vision=Fields(has_detail_panel=lambda image:False),
            read_live_state=lambda *args, **kw:next(readings))
        if old:owner._mmu_replanned=10
        turn._remember_shop_action()
        if prior:
            owner._mmu_replanned=10
            owner._mmu_retry_basis=(owner._alpha_pending_shop,s.level,s.shop_capacity,())
            if prior=="different":
                owner._mmu_retry_basis=(owner._alpha_pending_shop,s.level-1,s.shop_capacity,())
        if handoff:owner._alpha_refresh_handoff=owner._alpha_pending_shop
        with patch("time.sleep"):
            try:
                actor=Fields()
                turn.verify_shop_action(actor,s,frame)
                if prior and getattr(actor,"_mmu_retry_refresh",0):
                    assert actor._mmu_retry_refresh==2 and owner._mmu_retry_basis is None
                assert bool(getattr(actor,"_mmu_retry_refresh",False))==(owner._alpha_skip_refresh_round is None)
            except _UnconfirmedShopAction:
                return "ambiguous"
        return "hold" if owner._alpha_skip_refresh_round==10 else "replan"

    assert retry()=="replan"
    assert retry(old=True)=="hold"
    assert retry(prior=True,credit=8)=="replan"
    assert retry(prior=True,credit=5)=="hold"
    assert retry(prior=True,free=1)=="hold"
    assert retry(prior=True,late=True)=="hold"
    assert retry(prior=True,shift=True)=="hold"
    assert retry(prior="different")=="hold"
    assert retry(prior=True,handoff=True)=="hold"
    assert retry(prior=True,blur=True)=="ambiguous"
    assert retry(credit=1)=="hold"
    assert retry(credit=0,free=2)=="replan"
    assert retry(shift=True)=="hold"
    assert retry(late=True)=="hold"
    assert retry(blur=True)=="ambiguous"
    assert retry(handoff=True)=="hold"


def main():
    from agent.alphaark_policy import AlphaArkBrain
    end=Fields(kind="end")
    def original(self, seat, st, **kw):
        self.last_decision={}
        return end
    with patch.object(AlphaArkBrain,"decide",original):
        with patch.object(AlphaArkBrain,"_candidate",lambda *a,**kw:Fields(
                kind="field",label="逻各斯",placement={"cell":[3,2]})):
            Shop.configure()
            brain=object.__new__(AlphaArkBrain)
            brain.env=Fields(catalog=Fields(operators={"逻各斯":Fields(tier=6)}))
            brain.runner=Fields(request=lambda *_:{"ranked":[dict(kind="field",uid=1,logit=.1)]})
            seat=Fields(state=dict(round=10,board=list(range(7)),cap=8,bench=[1],
                promo=False,unknown_bench=[]),unknown_board=[],identity=lambda _:{"name":"逻各斯"})
            frame=Fields(remaining_deploy=0)
            assert brain.decide(seat,frame)==end
            frame.remaining_deploy=1
            assert brain.decide(seat,frame,locked={"board"})==end
            assert brain.decide(seat,frame).kind=="field"
            assert brain.decide(seat,frame)==end
    # A fresh process is used for these tests. The shop receipt guard is
    # independent of the ranking stubs above.
    Shop.configure()
    assert settle(lambda s:None) == "hold"
    assert settle(lambda s:None,2) == "hold"
    assert settle(lambda s:setattr(s,"free_refreshes",1),2) == "paid"
    assert settle(lambda s:setattr(s,"money",11),2) == "ambiguous"
    assert settle(lambda s:s.shop_cards.pop(1),2) == "ambiguous"
    assert settle(lambda s:s.uncertain_shop_slots.add(0)) == "ambiguous"
    assert settle(lambda s:s.shop_cards.pop(1)) == "ambiguous"
    assert settle(lambda s:setattr(s,"round_num",11)) == "ambiguous"
    assert settle(lambda s:setattr(s,"is_ready",True)) == "ambiguous"
    assert settle(lambda s:setattr(s,"money",11)) == "ambiguous"
    assert settle(lambda s:setattr(s.shop_cards[1],"name","星极")) == "ambiguous"
    def refreshed(s):
        s.money=11
        s.shop_cards[1].name="星极"
    assert settle(refreshed) == "paid"
    from agent.alphaark_policy import ACT_REFRESH, AlphaArkBrain
    brain = object.__new__(AlphaArkBrain)
    seat = Fields(state={"money":9,"promo":False}, identity=lambda uid:{"cell":(1,2)})
    for kind in ("sell","bench"):
        refusal = brain._candidate({"kind":kind,"uid":1},seat,state(),set(),{ACT_REFRESH},True)
        assert refusal.startswith("未确认刷新")
    seat.identity=lambda uid:{"slot":7}
    refusal = brain._candidate({"kind":"sell","uid":1},seat,state(),set(),{ACT_REFRESH},True)
    assert refusal.startswith("未确认刷新")
    seat.identity=lambda uid:{"name":"伊桑","slot":7}
    seat.state["round"]=11
    state0=state()
    state0.hand_full=True
    assert brain._candidate({"kind":"sell","uid":1},seat,state0,set(),{ACT_REFRESH},True).startswith("未确认刷新")
    frame=state()
    proof=(10,4,12,9)
    assert not Shop.confirmed_upgrade(frame,proof,10)
    frame.level=5
    assert not Shop.confirmed_upgrade(frame,proof,10)
    frame.money=3
    assert Shop.confirmed_upgrade(frame,proof,10)
    assert not Shop.confirmed_upgrade(frame,proof,11)
    frame.upgrade_pending=True
    assert not Shop.confirmed_upgrade(frame,proof,10)
    check_delayed()
    if len(sys.argv)>1:
        import cv2
        from agent.vision import StrongholdVision
        from agent.geometry import StrongholdGeometry
        root=Path(sys.argv[1])
        data=root/"Vision/stronghold_rl_ai/data"
        vision=StrongholdVision(StrongholdGeometry(data),data)
        image=cv2.imread(str(root/"U15rbreak.png"))
        slots=vision.detect_occupied_bench_slots(image)
        assert vision.is_hand_full(image) and len(slots)==8
        assert Shop.non_bench_warning(image,slots)
        assert not Shop.non_bench_warning(image,range(10))
        with patch("Layers.read_text",return_value="整备区已满，无法继续购买干员"):
            assert not Shop.non_bench_warning(image,slots)
        assert not Shop.non_bench_warning(image*0,slots)
        overflow=cv2.imread(str(root/"U17checkR15.png"))
        assert Shop.non_bench_warning(overflow,vision.detect_occupied_bench_slots(overflow))=="存在无法放置的单位"
        assert not Shop.non_bench_warning(overflow,range(9))
        with patch("Layers.read_text",return_value="当前存在无法放置的单位"):
            assert not Shop.non_bench_warning(overflow,range(5))
        print("OK: equipment, overflow, full bench, ambiguous and blank promotion warnings")
    print("OK: 12 refresh, 16 delayed receipt, 4 field, 4 sale and 5 upgrade cases")


if __name__ == "__main__":
    main()
