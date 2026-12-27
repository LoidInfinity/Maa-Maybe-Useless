"""A lost refresh tap must not turn into a forced Ready with unspent money."""


def confirmed_upgrade(st, recorded, token):
    if not recorded or recorded[0]!=token:
        return False
    _,old_level,old_balance,cost=recorded
    return (st.is_rest_phase and not st.is_ready and not st.is_battle and not st.in_promo_pick
            and st.shop_expanded and not st.upgrade_pending and not st.uncertain_shop_slots
            and st.level==old_level+1 and st.money==old_balance-cost)


def controls_visible(frame):
    if getattr(frame, "shape", None) != (720,1280,3):
        return False
    b,g,r = frame[438:480,1125:1260].astype("int16").transpose(2,0,1)
    yellow = ((r>180) & (g>115) & (r-b>115)).mean()
    b,g,r = frame[97:132,1110:1253].astype("int16").transpose(2,0,1)
    ready = ((g>150) & (b>120) & (g-r>90)).mean()
    return yellow > .52 and ready > .42


def untouched(st, token, pending, signature):
    expected, roll, freeze = pending
    if not roll or freeze or expected is None or token != expected:
        return False
    money, free, old = roll
    return (money is not None and (money>=3 or free) and st.money==money and
            st.free_refreshes==free and st.refresh_cost==(0 if free else 1) and
            st.shop_expanded and st.is_rest_phase and not st.in_promo_pick and
            not st.is_ready and not st.is_battle and not st.uncertain_shop_slots and
            not st.upgrade_pending and not getattr(st, "frozen", False) and
            "准备就绪" in (st.raw_ready or "") and signature==old)


def non_bench_warning(frame, occupied):
    # Several unrelated banners share the same area. A three-into-one promotion
    # can free bench slots while every equipment slot is occupied.
    if (getattr(frame,"shape",None)!=(720,1280,3) or
            len(set(occupied))>=10 or not set(occupied).issubset(range(10))):
        return False
    from Layers import read_text
    import re
    for x,y,w,h in ((542,488,243,28),(553,490,231,22)):
        text=read_text(frame[y:y+h,x:x+w])
        if re.sub(r"[，,。\s]","",text)=="装备已满无法继续购买装备":
            return "装备已满"
    # A red overflow warning can remain visible after a chained merge.
    # Only ignore it during a free choice with at least two spare slots.
    if len(set(occupied))<=8:
        text=read_text(frame[487:515,445:881])
        if re.sub(r"[，,。\s]","",text)=="当前存在无法放置的单位在休整期结束时将被清空":
            return "存在无法放置的单位"
    return False


def configure():
    from agent.alphaark_live import AlphaArkTurn, _NO_REFRESH_DEBIT
    from agent.actions import NativeMaaActions

    from agent.geometry import PixelPoint
    ready = NativeMaaActions.click_ready
    def click_ready(self):
        pt = self.geo.ready_btn(self.w,self.h,self.k)
        if (self.w,self.h)==(1280,720) and 1180<=pt.x<=1230 and 96<=pt.y<=123:
            self.click(PixelPoint(1146,114), "点击准备就绪")
            self._sleep(600)
            return
        return ready(self)
    NativeMaaActions.click_ready=click_ready

    refresh = NativeMaaActions.refresh_shop
    def roll(self, *, shop_expanded, button_center=None):
        # OCR locates the label on the far right of the yellow button.
        # The left icon is inside the button even with the FREE counter.
        if (self.w, self.h)==(1280,720) and button_center:
            x,y=button_center
            if 1200<=x<=1240 and 448<=y<=470:
                attempt=getattr(self,"_mmu_retry_refresh",0)
                button_center=((1150,459),(1181,460),(1214,460))[attempt]
                self._mmu_retry_refresh=0
        return refresh(self, shop_expanded=shop_expanded, button_center=button_center)
    NativeMaaActions.refresh_shop=roll
    receipt = AlphaArkTurn._shop_receipt_error
    def check(self,st,*,packet_mode):
        result = receipt(self,st,packet_mode=packet_mode)
        if result and not packet_mode and self._pending_refresh and not self._pending_freeze:
            balance,free,old=self._pending_refresh
            if (free and st.is_rest_phase and st.shop_expanded and not st.in_promo_pick
                    and st.free_refreshes==free and st.money==balance and self._shop_sig(st)==old):
                return _NO_REFRESH_DEBIT
        return result
    AlphaArkTurn._shop_receipt_error=check

    candidate = AlphaArkTurn._stable_refresh_candidate

    def stable(self, st, *, handed_back):
        if self._pending_refresh and self._pending_refresh[1]:
            balance,free,old=self._pending_refresh
            if (st.free_refreshes==free and st.money==balance and self._shop_sig(st)==old
                    and not st.upgrade_pending and not st.uncertain_shop_slots
                    and st.shop_capacity in (4,5,6) and st.level):
                slots={i for i,c in st.shop_cards.items() if c.bought or (c.name and not c.uncertain)}
                if slots | set(st.sold_shop_slots) == set(range(6-st.shop_capacity,6)):
                    return (balance,st.level,free,old)
            return None
        result = candidate(self, st, handed_back=handed_back)
        if result is not None or handed_back or not self._pending_refresh:
            return result
        # In solo OCR mode a missed tap can leave an identical, fully readable
        # shelf. Require the pinned solver's normal three fresh frames with
        # unchanged funds and no free refresh. Mark the action inconclusive,
        # block rerolls pending a delayed check, and keep purchases/placement.
        if self._shop_sig(st) != self._pending_refresh[2]:
            return None
        return candidate(self, st, handed_back=True)

    AlphaArkTurn._stable_refresh_candidate = stable

    # After three fully readable unchanged shop frames, take a delayed fourth
    # reading. Never send another tap here. The solver must choose again.
    verify = AlphaArkTurn.verify_shop_action
    def verify_once(self,actor,st,img):
        from agent.alphaark_live import _UnconfirmedShopAction
        import time
        owner=self.owner
        pending=getattr(owner,"_alpha_pending_shop",None)
        handed_back=getattr(owner,"_alpha_refresh_handoff",None) is pending
        st,img=verify(self,actor,st,img)
        if (not pending or handed_back or not actor or not controls_visible(img) or
                getattr(owner,"info_source","vision")!="vision"):
            return st,img
        token=owner._state_round_token(st)
        if (token is None or getattr(owner,"_alpha_skip_refresh_round",None)!=token or
                not untouched(st,token,pending,self._shop_sig(st))):
            return st,img
        # A second miss after levelling up can strand most of a round's
        # funds. One final replan only for the same paid roll, never for a
        # new shelf, changed level, free roll or a different balance.
        second=getattr(owner,"_mmu_replanned",None)==token
        basis=(pending,st.level,st.shop_capacity,tuple(sorted(st.sold_shop_slots)))
        if second and (st.money<6 or st.free_refreshes or
                       getattr(owner,"_mmu_retry_basis",None)!=basis):
            return st,img
        owner._mmu_replanned=token
        owner._mmu_retry_basis=None
        time.sleep(1.5 if second else .85)
        frame=self.frame()
        if not controls_visible(frame) or owner.vision.has_detail_panel(frame):
            raise _UnconfirmedShopAction("商店复核时按钮被遮挡，暂停决策")
        fresh=owner.read_live_state(self.context,frame,read_shop=True,k=self.k)
        if (fresh is None or owner._state_round_token(fresh)!=token or
                not fresh.is_rest_phase or fresh.is_ready or fresh.is_battle):
            raise _UnconfirmedShopAction("复核商店时回合或阶段变化")
        if (fresh.level==st.level and fresh.shop_capacity==st.shop_capacity and
                set(fresh.sold_shop_slots)==set(st.sold_shop_slots) and
                untouched(fresh,token,pending,self._shop_sig(fresh))):
            owner._alpha_skip_refresh_round=None
            if not second:
                owner._mmu_retry_basis=basis
            actor._mmu_retry_refresh=2 if second else 1
            print(f"[MMU] R{token} 延迟复核未扣款、货架未变，第 {actor._mmu_retry_refresh} 次重新决策",flush=True)
        return fresh,frame
    AlphaArkTurn.verify_shop_action=verify_once

    step = AlphaArkTurn.step
    def advance(self, actor, st, img, locked, blocked, map_id, same_rest, *, preview=False):
        owner=self.owner
        token=owner._state_round_token(st)
        if (not preview and st.in_promo_pick and st.hand_full and "bench" not in locked
                and st.is_rest_phase and not st.is_battle and not st.is_ready
                and (banner:=non_bench_warning(img,owner.vision.detect_occupied_bench_slots(img,k=self.k)))):
            st.hand_full=False
            print(f"[MMU] R{token} {banner}，整备区仍有空位，继续免费晋升",flush=True)
        held=token is not None and token==getattr(owner,"_alpha_skip_refresh_round",None)
        expected=getattr(owner,"_mmu_level_receipt",None)
        if held and not preview and confirmed_upgrade(st,expected,token):
            owner._alpha_skip_refresh_round=None
            owner._mmu_level_receipt=None
            held=False
            print(f"[MMU] R{token} 升本与余额均已确认，重新评估新商店",flush=True)
        cost=st.upgrade_cost
        previous=(token,st.level,st.money,cost)
        outcome=step(self,actor,st,img,locked,blocked,map_id,same_rest,preview=preview)
        if (held and not preview and getattr(outcome,"upgrade",None) and
                isinstance(cost,int) and cost>0 and isinstance(previous[1],int) and
                isinstance(previous[2],int) and previous[2]>=cost):
            owner._mmu_level_receipt=previous
        return outcome
    AlphaArkTurn.step=advance

    # With rerolls disabled, the raw economy policy may liquidate one unit
    # after another to fund a reroll that cannot happen. Preserve the field
    # until the next round, still allowing purchases, level-ups and deployment.
    from agent.alphaark_policy import AlphaArkBrain, ACT_REFRESH
    original = AlphaArkBrain._candidate
    def choose(self, row, seat, st, locked, blocked, auto_equip, rejected_equips=()):
        if ACT_REFRESH in blocked and not seat.state["promo"]:
            if row["kind"] == "bench":
                return "未确认刷新，保留已上场干员"
            if row["kind"] == "sell":
                unit = seat.identity(row["uid"])
                # 伊桑 grants a unit from the largest pact. 吉星 opens a
                # free recruit. The other two provide next-round income.
                replaces = unit.get("name") in {"伊桑","吉星"} and not st.hand_full
                future = (unit.get("name") in {"褐果","波登可"} and "cell" not in unit
                          and seat.state["round"]<14)
                if not replaces and not future and ("cell" in unit or seat.state["money"] >= 3):
                    return "未确认刷新，暂停变卖阵容"
        return original(self, row, seat, st, locked, blocked, auto_equip, rejected_equips)

    AlphaArkBrain._candidate = choose

    decide = AlphaArkBrain.decide
    def finish(self, seat, st, *, locked=(), blocked=(), auto_equip=True, rejected_equips=()):
        decision = decide(self, seat, st, locked=locked, blocked=blocked,
                          auto_equip=auto_equip, rejected_equips=rejected_equips)
        q = seat.state
        if (decision.kind != "end" or q["round"] < 8 or not q["bench"]
                or q["promo"] or st.remaining_deploy != 1 or seat.unknown_board
                or q["unknown_bench"] or len(q["board"])+1 != q["cap"]
                or getattr(self, "_mmu_filled_round", None)==q["round"]
                or {"board","bench"}.intersection(locked)):
            return decision
        # Consider only legal field actions returned by the policy. At most
        # one fill per round, even if the next inference withdraws the unit.
        result = self.runner.request("rank",q)
        for rank, row in enumerate(result["ranked"],1):
            if row["kind"] != "field":
                continue
            unit = seat.identity(row["uid"])
            spec = self.env.catalog.operators.get(unit["name"])
            if spec is None or spec.tier < 5 or "cell" in unit:
                continue
            place = self._candidate(row,seat,st,set(locked),blocked,auto_equip,rejected_equips)
            if not isinstance(place,str) and place.placement:
                self._mmu_filled_round = q["round"]
                self.last_decision.update(action=place.kind,label=place.label,rank=rank,
                                          logit=float(row["logit"]),reason="补足空位，部署高阶干员")
                return place
        return decision
    AlphaArkBrain.decide = finish
