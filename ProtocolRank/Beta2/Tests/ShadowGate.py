"""Dual forecast gate for the frozen beta.1 driver. Workers never receive a device handle."""
from pathlib import Path
import atexit,os,json,subprocess,threading,queue,time
from functools import wraps
ROOT=Path(__file__).resolve().parent.parent
LAB=ROOT.parent
SOURCE=LAB.parents[2]
class Worker:
    def __init__(self,key,folder):
        self.out=queue.Queue()
        self.errors=(folder/(key+'.stderr')).open('ab')
        self.proc=subprocess.Popen(['dotnet',str(ROOT/key/'ProtocolRank.Tests.dll'),'--pipe'],cwd=SOURCE,
            stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=self.errors,creationflags=subprocess.CREATE_NO_WINDOW)
        def read():
            for line in self.proc.stdout:self.out.put(line.decode('utf8').strip())
            self.out.put('EOF')
        threading.Thread(target=read,daemon=True).start()
        atexit.register(self.close)
        if self.out.get(timeout=50)!='READY':raise RuntimeError('shadow unavailable '+key)
    def ask(self,**msg):
        self.proc.stdin.write((json.dumps(msg,ensure_ascii=False)+'\n').encode('utf8'))
        self.proc.stdin.flush()
        reply=json.loads(self.out.get(timeout=60))
        if 'error' in reply:raise RuntimeError(str(reply['error']))
        if reply['index']!=msg.get('index',msg.get('ix')):raise RuntimeError('mismatched shadow response')
        return reply
    def close(self):
        try:
            self.proc.stdin.close()
            self.proc.wait(5)
        except Exception:
            if self.proc.poll() is None:self.proc.terminate()
def configure():
    from agent.alphaark_live import AlphaArkTurn as Turn
    from agent.alphaark_runtime import AlphaArkRuntime as Runtime
    from agent.alphaark_policy import AlphaArkBrain as Brain,ACT_BUY_START,ACT_REFRESH,ACT_FREEZE,ACT_UPGRADE
    parent=Path(os.environ['MMU_MATCH_LOG']).resolve().parent
    log=(parent/'paired.jsonl').open('a',encoding='utf8',buffering=1)
    def record(**d):
        log.write(json.dumps(dict(time=time.time(),**d),ensure_ascii=False,default=str)+'\n')
    exact=Worker('Exact',parent);native=Worker('Frame',parent)
    snap=parent/'predecision';snap.mkdir(exist_ok=True)
    history={}; latest=None; preview=False; serial=0; active=None
    # The beta.1 supervisor may restart the pilot in the same directory.
    # Continue numbering without overwriting evidence. After a process
    # restart both pilots begin with a fresh tracker, including counters.
    recorded_opening=False
    for line in (parent/'paired.jsonl').open(encoding='utf8'):
        if not line.endswith(chr(10)):continue
        prior=json.loads(line)
        serial=max(serial,prior.get('id',0))
        if prior['kind']=='opening':recorded_opening=True
    def nextid():
        nonlocal serial
        serial+=1
        return serial
    from agent.actions import NativeMaaActions
    lastpair=None
    def record_gesture(method):
        old=getattr(NativeMaaActions,method)
        @wraps(old)
        def observed(self,*a,**kw):
            record(kind='gesture',method=method,args=[str(v)[:90]for v in a],label=kw.get('label',''),
                priorPair=lastpair,inShopStep=latest is not None)
            return old(self,*a,**kw)
        setattr(NativeMaaActions,method,observed)
    for method in ('click','swipe','drag_with_hold','deploy_and_aim_on_tile','aim_on_tile'):
        record_gesture(method)
    oldstep=Turn.step
    @wraps(oldstep)
    def step(self,actor,st,img,*args,**kw):
        nonlocal latest,preview
        latest=img
        preview=bool(kw.get('preview',False))
        try:return oldstep(self,actor,st,img,*args,**kw)
        finally:latest=None;preview=False
    Turn.step=step
    request=Runtime.request
    @wraps(request)
    def query(self,op,state=None):
        if op not in ('layout','card'):return request(self,op,state)
        ix=nextid()
        pred=exact.ask(i=1,ix=ix,op=op,kind=op,q=state)
        record(kind='forecast',id=ix,op=op,new=pred.get('plan',pred.get('pick')))
        result=request(self,op,state)
        expected=result['plan'] if op=='layout' else (result['ranked']or[None])[0]
        record(kind=op,id=ix,decision=active,preview=preview,round=state.get('round'),old=expected,new=pred.get('plan',pred.get('pick')))
        return result
    Runtime.request=query
    cancelled=None
    decide=Brain.decide
    @wraps(decide)
    def paired(self,seat,st,*args,**kw):
        nonlocal history,active,lastpair,recorded_opening,cancelled
        if not recorded_opening:
            logfile=Path(os.environ['MMU_MATCH_LOG'])
            if logfile.is_file() and '选择「二重奏」(band_bonus' in logfile.read_text('utf8',errors='replace'):
                record(kind='opening',strategy='band_bonus',verified=True)
                recorded_opening=True
        q=dict(seat.state)
        boss=getattr(self.runner,"_mmu_boss",None)
        if boss and not q.get("boss") and 1<=q.get("round",0)<=14:q["boss"]=boss
        ix=nextid()
        blocked=set(kw.get('blocked',()))
        ctx=dict(full=bool(st.hand_full),locked=sorted(kw.get('locked',())),
            blocked=[name for name,num in [('refresh',ACT_REFRESH),('level',ACT_UPGRADE),('freeze',ACT_FREEZE)]if num in blocked],
            blockedShop=[idx for idx,pos in seat.slots.items() if ACT_BUY_START+pos in blocked],
            rejected=list(kw.get('rejected_equips',())),filled=getattr(self,'_mmu_filled_round',None)==q['round'],
            unknownBoard=bool(seat.unknown_board),refreshCost=getattr(st,'refresh_cost',None))
        if getattr(self,'upgrade_blocked_round',None)==q['round']:ctx['blocked'].append('level')
        pred=exact.ask(i=1,ix=ix,op='rank',kind='rank',remaining=st.remaining_deploy,q=q,context=ctx)
        if latest is None:raise RuntimeError('no pre-action shop frame')
        path=snap/('%06d.bgr'%ix)
        path.write_bytes(latest[:,:,:3].tobytes())
        # Share tracker and receipts. Native screenshot path must read its own full banner.
        own=dict(ctx)
        own.pop('full',None)
        own.pop('refreshCost',None)
        # Only restore the common tracker, counters and briefing. No old
        # shop, current economy OCR, layers, candidate, scoring or result.
        tracker={k:q[k] for k in ('round','map','boss','bans','board','bench','bag','unknown_bench',
            'buys','sells','refreshes','level','fielded','benched','steps','cap','hp','froze','links') if k in q}
        raw=dict(game=1,index=ix,before=tracker,context=own,history=dict(history),
            source=str(path.relative_to(LAB)),briefingMap=q.get('map') or os.environ.get('MMU_SIM_MAP',''))
        sight=native.ask(**raw)
        if sight['action'].startswith('Error'):raise RuntimeError(sight['action'])
        history.update({k:v for k,v in (sight.get('step') or {}).get('activeLayers',{}).items() if v>0})
        plan=None
        if (pred['pick']or{}).get('kind')=='field':
            request=dict(q,field_uid=pred['pick']['uid'])
            plan=exact.ask(i=1,ix=ix,op='layout',kind='layout',q=request)['plan']
        active=ix
        record(kind='before',id=ix,round=q.get('round'),preview=preview,context=ctx,
            prediction=pred['pick'],plan=plan,vision=sight,inputs=q,raw=raw)
        try:
            decision=decide(self,seat,st,*args,**kw)
            record(kind='pair',id=ix,round=q.get('round'),preview=preview,
                slot=decision.slot,old=decision.raw,label=decision.label,placement=decision.placement,new=pred['pick'])
            lastpair=ix
            return decision
        except Exception as exc:
            cancelled=ix
            record(kind='cancel',id=ix,detail=str(exc))
            raise
        finally:active=None
    Brain.decide=paired
    # beta.1 handles a full promotion outside its normal Choice return.
    # Capture the proposed reserve and subsequent free pick before control
    # goes back to the caller that checks the unit and sells it.
    if hasattr(Brain,'promo_bench_sale'):
        sale=Brain.promo_bench_sale
        @wraps(sale)
        def gated_sale(self,seat,st,*args,**kw):
            nonlocal lastpair
            result=sale(self,seat,st,*args,**kw)
            proposed=None
            if result:
                unit,offer=result
                proposed=dict(slot=unit['slot'],name=unit['name'],column=offer.slot,
                    card=st.shop_cards[offer.slot].name)
            record(kind='reservePlan',id=cancelled,old=proposed)
            if proposed:lastpair=cancelled
            return result
        Brain.promo_bench_sale=gated_sale
    record(kind='ready')
