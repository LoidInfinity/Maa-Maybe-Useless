"""Read the four-column strategy grid on standard 16:9 clients."""
import numpy as np


def find_bonus(vision, image, bank, cols):
    # The row with 二重奏 can have only two cards. Its border is diluted
    # when estimating row centres across all four columns. Locate the
    # portrait vertically, then require a clear win over every other ID.
    import cv2
    sid="band_bonus"
    if sid not in vision.strategies_meta or sid not in bank["ids"]:
        return None
    ref=bank["bgr32"][bank["ids"].index(sid),7:25,7:25]
    best=None
    for x in cols:
        col=cv2.resize(image[90:720,x-60:x+60],(32,168),interpolation=cv2.INTER_AREA)
        scores=cv2.matchTemplate(col[:,7:25].astype(np.float32),ref,cv2.TM_CCOEFF_NORMED)
        peak=int(scores.argmax())
        if scores[peak,0]<.53:
            continue
        center=round(90+(peak+9)*120/32)
        for y in range(max(155,center-4),min(662,center+5)):
            match,score,gap=vision._match_strategy_portrait_circle(image,x,y,60,bank)
            if match==sid and score>.84 and gap>.15 and (not best or score>best[0]):
                best=(score,x,y)
    if best:
        from agent.vision import StrategyCandidateReading
        score,x,y=best
        return StrategyCandidateReading(sid,*vision.strategies_meta[sid],(x,y),score,"portrait")
    return None


def grid_entries(vision, bgr, layouts):
    # A full-colour badge interrupts the portrait outline. Use the long straight
    # upper/lower card edges, without the badge column, to estimate row centres.
    from agent.vision import StrategyCandidateReading
    bank=vision._load_strategy_portrait_bank()
    if bank is None or bgr is None or bgr.shape[:2]!=(720,1280):
        return []
    best=[]
    for left in layouts:
        cols=tuple(range(left,left+421,140))
        levels=np.mean([bgr[:,x-58:x+26,:].mean((1,2)) for x in cols],axis=0)
        rises=levels[2:]-levels[:-2]
        peaks=[]
        for y in range(112,699):
            if rises[y-1]>17:
                peaks.append((rises[y-1],y+65))
            if rises[y-1]<-14:
                peaks.append((-rises[y-1],y-64))
        rows=[]
        for strength,y in sorted(peaks,reverse=True):
            if 151<=y<=667 and all(abs(y-other)>98 for other in rows):
                rows.append(y)
        found={}
        for y in sorted(rows):
            for x in cols:
                top=None
                for dy in (0,2,-2,4,-4):
                    sid,score,gap=vision._match_strategy_portrait_circle(bgr,x,y+dy,60,bank)
                    if sid in vision.strategies_meta and score>.69 and gap>.08:
                        name,initiator,hp=vision.strategies_meta[sid]
                        if top is None or top.score<score:
                            top=StrategyCandidateReading(sid,name,initiator,hp,(x,y+dy),score,"portrait")
                        if score>.88:
                            break
                if top and (top.strategy_id not in found or found[top.strategy_id].score<top.score):
                    found[top.strategy_id]=top
        if len(found)>=3 and "band_bonus" not in found:
            bonus=find_bonus(vision,bgr,bank,cols)
            if bonus:
                found[bonus.strategy_id]=bonus
                print(f"[MMU] 单列补查找到复奏，位置 {bonus.tap_point}，相似度 {bonus.score:.2f}",flush=True)
        if "band_bonus" in found:
            return list(found.values())
        if len(found)>len(best):
            best=list(found.values())
        if len(best)>=11: break
    return best


def bounty_confirm(image):
    # The bright strip and thin outline move with the enlarged card. Its
    # checkbox often merges with the first glyph into a single OCR token.
    if image is None or image.shape != (720,1280,3):
        return None
    found=[]
    for x in (317,659,1001):
        strip=image[465:506,x-138:x+138].min(axis=2)
        if min((strip[:,:54]>184).mean(),(strip[:,-54:]>184).mean())<.90:
            continue
        ink=(strip[5:-5,65:212]<96).mean()
        if not .08<ink<.48:
            continue
        edge=image[217:227,x-136:x+136].min(axis=2)
        if (edge>180).mean(axis=1).max()>.94:
            found.append((x,486))
    return found[0] if len(found)==1 else None


def normalize_bounty(option):
    # OCR sometimes substitutes a common homograph for an uncommon glyph.
    # Only correct a known solo card with matching family, duration and payout.
    from dataclasses import replace
    import re
    text = option.raw_text or option.label
    compact = re.sub(r"\s+", "", text)
    for family, wrong, right, payout in (("飞行","暴鸽","暴鸰",2),("频次","磨袭","磨砻",1)):
        if (family in compact and "两场" in compact and "1只"+wrong in compact and
                f"获得{payout}资金" in compact and wrong in text):
            return replace(option, raw_text=text.replace(wrong,right))
    return option


class ReadyPace:
    """Allow the initial three verified attempts, then one per eight seconds."""
    def __init__(self):
        self.round = self.last = None
        self.count = 0

    def allow(self, token, now):
        if not token:
            return False
        if self.round != token:
            self.round, self.count = token, 0
        if self.count >= 3 and now-self.last < 8:
            return False
        self.last = now
        self.count += 1
        return True


def configure():
    from agent.vision import StrongholdVision
    from maa.controller import Controller
    original=StrongholdVision.scan_strategy_grid_portraits
    def scan(self,image,*,detail_expanded=False,auto_layout=False,detect_taken=False):
        if not detect_taken:
            xs=(454,718) if detail_expanded else (718,454)
            found=grid_entries(self,image,xs if auto_layout else xs[:1])
            if len(found)>=3: return found
        return original(self,image,detail_expanded=detail_expanded,auto_layout=auto_layout,detect_taken=detect_taken)
    StrongholdVision.scan_strategy_grid_portraits=scan
    from dataclasses import replace
    from agent.actions import NativeMaaActions
    from agent.alphaark_policy import AlphaArkBrain
    choose=AlphaArkBrain.predict_opening_strategy
    def strategy(self,candidate_ids,*,preferred_ids=()):
        ids=list(candidate_ids or ())
        choice,value=choose(self,ids,preferred_ids=preferred_ids)
        print(f"[MMU] 开局候选 {len(ids)} 项，复奏{'在列' if 'band_bonus' in ids else '未检出'}，选取 {choice}",flush=True)
        return choice,value
    AlphaArkBrain.predict_opening_strategy=strategy

    # A short, slower gesture keeps adjacent pages overlapping on ADB.
    drag=NativeMaaActions.drag_with_hold
    def scroll(self,p0,p1,**kwargs):
        if (kwargs.get("label","").startswith("策略栏") and (self.w,self.h)==(1280,720)
                and p0.x==p1.x and {p0.y,p1.y}=={202,562}):
            p1=type(p1)(p1.x,282 if p1.y==202 else 482)
            kwargs["move_ms"]=480
        return drag(self,p0,p1,**kwargs)
    NativeMaaActions.drag_with_hold=scroll
    read_reward=StrongholdVision.read_reward_decision_screen
    def reward(self,context,image,*,coop_mode=False):
        result=read_reward(self,context,image,coop_mode=coop_mode)
        if result and not coop_mode and result.kind=="bounty" and result.layout=="solo_3":
            if result.options:
                result=replace(result,options=[normalize_bounty(o) for o in result.options])
            point=bounty_confirm(image)
            if point is not None:
                return replace(result,confirm_point=point)
        return result
    StrongholdVision.read_reward_decision_screen=reward

    import time
    from agent.main import StrongholdAgentController
    submit=StrongholdAgentController._submit_ready
    def paced(self,context,controller,actor,round_num,**kwargs):
        if not hasattr(self,"_mmu_ready_pace"):
            self._mmu_ready_pace=ReadyPace()
        actor._mmu_ready=(self._mmu_ready_pace,round_num)
        try:
            return submit(self,context,controller,actor,round_num,**kwargs)
        finally:
            actor._mmu_ready=None
    StrongholdAgentController._submit_ready=paced

    click=NativeMaaActions.click
    last_confirmation={}
    def checked_click(self,pt,label=""):
        # Keep taking fresh frames and processing modal confirmations even if
        # the game takes a minute to acknowledge Ready. Never queue stale taps.
        ready=getattr(self,"_mmu_ready",None)
        if ready and label in ("点击准备就绪","补点准备就绪中心"):
            pace,token=ready
            if not pace.allow(token,time.monotonic()):
                return
        if label.startswith("选中奖励:"):
            self._mmu_reward_x=pt.x
            self._mmu_already_selected=False
            ctrl=getattr(self,"ctrl",None)
            if ctrl is not None and not self.dry_run and (self.w,self.h)==(1280,720):
                # On a delayed receipt the first tap toggles the chosen
                # bounty off. Recheck the live highlight before selecting.
                point=bounty_confirm(ctrl.post_screencap().wait().get())
                if point and abs(point[0]-pt.x)<155:
                    self._mmu_already_selected=True
                    return
        if label=="二次点击确认奖励" and getattr(self,"_mmu_already_selected",False):
            return
        if (label=="确认选择奖励" and (self.w,self.h)==(1280,720)
                and pt.y==486 and pt.x in (317,659,1001)):
            selected=getattr(self,"_mmu_reward_x",None)
            if selected is not None and abs(selected-pt.x)>155:
                print("[MMU] 选中奖励与预期不符，重新识别。",flush=True)
                return
            ctrl=getattr(self,"ctrl",None)
            if ctrl is not None and not self.dry_run:
                # The prompt can persist for a minute while the server is
                # processing the pick. Never send a delayed tap to the board.
                if time.monotonic()-last_confirmation.get(pt.x,float("-inf"))<9:
                    return
                if bounty_confirm(ctrl.post_screencap().wait().get())!=(pt.x,pt.y):
                    return
                last_confirmation[pt.x]=time.monotonic()
        return click(self,pt,label)
    NativeMaaActions.click=checked_click
    # ADB tap can press and release within the same game frame on MuMu. Retain
    # the controller's checks. Use a short press like the purchase controls.
    # Longer presses for the verified Ready and last shop retries.
    def press(self,x,y,*args,**kw):
        duration={(1200,115):120,(1214,460):145}.get((x,y),80)
        return self.post_swipe(x,y,x,y,duration)
    Controller.post_click=press
