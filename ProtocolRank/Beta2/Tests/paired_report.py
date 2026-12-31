from pathlib import Path
from collections import Counter
import json,csv
lab=Path('tools/local/protocol-rank')
sh=lab/'Shadow'
prior=lab/'ExactBeta'
result=Path('../MMU-MaaEngine-Preview/双版本逐波实测/beta.2逐步对照')
result.mkdir(exist_ok=True,parents=True)
def jl(path):return [json.loads(s) for s in path.read_text('utf8').splitlines() if s.endswith('}')]
def pack(o):return json.dumps(o,ensure_ascii=False,separators=(',',':')) if o is not None else ''
def clean(o,strict=False):return {k:v for k,v in (o or {}).items() if k!='logit' and (strict or k!='index')}
def write(fn,h,rows):
 with (result/(fn+'.csv')).open('w',encoding='utf-8-sig',newline='')as file:
  w=csv.writer(file);w.writerow(h.split())
  for row in rows:assert len(row)==len(h.split());w.writerow(row)
def diag(x):
 tr=[w for w in x.get('trace',[]) if w['q']['op']=='rank']
 k=(x.get('step')or{}).get('rank',0)or 0
 return tr[-1]['rows'][k-1]if tr and 1<=k<=len(tr[-1]['rows']) else None
def offline():
 logs=[];frames=[];stats=[]
 for i in [2,4,6,8,10]:
  g=sh/'final'/f'G{i:02}';base=prior/g.name
  exact=jl(g/'context-output.jsonl');old=jl(base/'results.jsonl')
  inp=jl(g/'context-input.jsonl')
  assert len(exact)==len(old)==len(inp)
  for d,x,y in zip(inp,old,exact):
   assert x['index']==y['index']==d['ix']
   logs.append([i,x['index'],x['round'],d['op'],x['kind'],int(x['ok']),int(y['ok']),pack(d.get('decision',d.get('plan'))),pack(y.get('got')),pack(d.get('context'))])
  rows=[]
  for d,x,y in zip(jl(g/'frames.jsonl'),jl(base/'dispatched.jsonl'),jl(g/'dispatched.jsonl'),strict=True):
   assert x['index']==y['index']==d['index']
   a=clean(d['expected']);b=clean(diag(x));c=clean(diag(y))
   if a['kind']=='link':continue
   q=next((u['q']for u in y['trace']if u['q']['op']=='rank'),None)
   delta=[k for k,v in d['before'].items()if q and q.get(k)!=v]
   extra=(y['extra']or[y['action']])[0]
   why='候选一致' if c==a else '重读' if not c else '输入变化'if delta else '执行过滤不同'
   plans=[u['rows']for u in y['trace']if u['q']['op']=='layout']
   rows.append([i,d['index'],d['before']['round'],a['kind'],int(a==b),int(a==c),int(a==c and not extra.startswith('Inspect')),extra,y['action'],pack(a),pack(c),','.join(delta),why,int(d['plan'] in plans)if a['kind']=='field'and d['plan']else '',d['source']])
  frames.extend(rows)
  stats.append([i]+[sum(x['ok']for x in t)for t in [old,exact]]+[len(exact)]+[sum(e[k] for e in rows)for k in [4,5,6]]+[len(rows)])
 write('离线结构化请求','局 请求 波次 操作 子类 修复前一致 修复后一致 旧版决策 新版差异 前序状态',logs)
 write('离线逐帧对照','局 请求 波次 动作 修复前一致 修复后一致 无额外检查且一致 首条指令 检查无结果后的指令 旧版目标 新版目标 输入变化 现象 上场布局一致 截图路径',frames)
 write('离线逐局汇总','局 旧版结构对齐 新版结构对齐 结构请求数 旧版读图对齐 新版读图对齐 无额外检查且一致 读图帧数',stats)
 print(stats)
 print('total',list(map(sum,zip(*stats))),Counter((s[3],s[6]) for s in logs),Counter((z[12])for z in frames),Counter(z[13]for z in frames))
def paired():
 events=[];ack=[]
 for j,path in enumerate(sorted([z for z in lab.glob('Paired20*')if z.is_dir() and (z/'pilot/paired.jsonl').exists()])):
  label,tag=chr(65+j),path.name
  p=lab/tag/'pilot'
  for e in jl(p/'paired.jsonl'):
   for key in ('id','decision','priorPair'):
    if e.get(key) is not None:e[key]=label+str(e[key])
   events.append(e)
  ack.extend(jl(p/'audit.jsonl'))
 last={};decisions=[];queries=[];gestures=[]
 for ev in events:
  if ev['kind']=='before':
   last[ev['id']]=ev
  elif ev['kind']=='gesture':
   gestures.append([ev['time'],ev['method'],ev['priorPair'],ev['inShopStep'],ev['label'],pack(ev['args'])])
  elif ev['kind'] in ('card','layout'):
   ok=ev['old']==ev['new']if ev['kind']=='layout'else clean(ev['old'],True)==clean(ev['new'],True)
   queries.append([ev['id'],ev['round'],ev['kind'],ev['preview'],ev.get('decision'),int(ok),pack(ev['old']),pack(ev['new'])])
  elif ev['kind']=='pair':
   before=last[ev['id']];x=before['vision'];old=ev['old'];q=before['inputs']
   assert before['time']<=ev['time'] and ev['new']==before['prediction']
   action=x['action'];row=diag(x)
   if old['kind']=='link':row=None
   tr=next((t['q']for t in x['trace']if t['q']['op']=='rank'),None)
   delta=[k for k,v in q.items() if tr and tr.get(k)!=v]
   same=int(clean(old,True)==clean(ev['new'],True))
   agree=''if row is None else int(clean(old)==clean(row))
   place=ev['placement'];plan=before.get('plan') or []
   plan_ok=''
   if old['kind']=='field':
    plan_ok=int(bool(plan)and bool(place)and all(plan[0].get(k)==place.get(k)for k in ('cell','dir'))and same)
   decisions.append([ev['id'],ev['round'],int(ev['preview']),old['kind'],ev['label'],same,plan_ok,action,agree,','.join(delta),pack(clean(old)),pack(clean(ev['new'])),pack(clean(row)),pack(place),pack(plan),before['time'],ev['time']])
 write('实机双版预判','序号 波次 预览 类型 beta1选择 实时候选一致 实时上场位置朝向一致 原生读图首条指令 可直接比对的原生候选一致 输入差异 beta1目标 beta2结构化目标 beta2读图目标 beta1上场计划 beta2上场计划 预判记录时间 放行前记录时间',decisions)
 write('实机布局及卡片请求','序号 波次 类型 预览 相关序号 一致 beta1 beta2',queries)
 write('实机操作方法调用','时间 操作 上一预判编号 商店阶段 标签 参数',gestures)
 print(Counter(z['kind']for z in events))
 print(Counter((z[2],z[5])for z in decisions),Counter((z[2],z[3],z[5]) for z in queries))
 print(Counter((z[6])for z in decisions if not z[2]),Counter((z[8])for z in decisions if not z[2]))
 print('probe',Counter(z[7][:7]for z in decisions if z[8]==''and not z[2]))
 print('differences',[(z[0],z[1],z[4],z[11])for z in decisions if not z[5]][:8])
 print('confirmed',len([z for z in ack if z['kind']=='choice']))
 return decisions,queries,gestures,events,ack
if __name__=='__main__':
 import sys
 for name in sys.argv[1:]:{'paired':paired,'offline':offline}[name]()
