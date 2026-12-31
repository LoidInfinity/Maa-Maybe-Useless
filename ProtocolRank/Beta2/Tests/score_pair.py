"""Score paired intent before execution. No driver or model is loaded here."""
import json,csv,sys,hashlib,re
from collections import Counter
from pathlib import Path
lab=Path('tools/local/protocol-rank')
ct=lab/'Concord'
reports=Path('../MMU-MaaEngine-Preview/双版本逐波实测/beta.2连续验证')
def read(p):return p.read_text('utf8',errors='replace')
def rows(p):return [json.loads(s) for s in read(p).splitlines() if s.endswith('}')]
def dump(s):return json.dumps(s,ensure_ascii=False,separators=(',',':'))
def norm(o):
 if isinstance(o,dict):return {k:v for k,v in o.items() if k not in ('logit','index')}
 return o
def write(file,header,arr):
 h=header.split()
 with file.open('w',encoding='utf-8-sig',newline='') as stream:
  w=csv.writer(stream);w.writerow(h)
  for r in arr:assert len(r)==len(h);w.writerow(r)
def ranked(x):
 return [z for z in x.get('trace',[]) if z['q']['op']=='rank']
def semantic(old,b):
 x=b['vision'];r=norm(old['old']);p=norm(x.get('pick'))
 if not p or not r or p.get('kind')!=r.get('kind'):return False
 if r['kind'] in ('offer','buy'):
  j=old.get('slot')
  if j is None:j=int(re.search(r'#(\d+)',old['label'])[1])
  def card(q,o):
   return next(((c.get('name'),c.get('kind'),o.get('price'))for c in q.get('shop',[]) if c['idx']==o.get('idx')),None)
  name=card(b['inputs'],r)
  return x['action'].startswith('Buy') and int(x['action'][3])==j and name and card(ranked(x)[0]['q'],p)==name
 if p!=r:return False
 if r['kind']=='field':return old.get('placement')is not None and norm(old['placement'])==norm(x.get('placement'))
 return True
def score(tag,final=False):
 blocks=sorted(z for z in lab.glob(tag+'*')if z.is_dir()and (z/'pilot/paired.jsonl').exists())
 out=reports/tag;out.mkdir(parents=True,exist_ok=True)
 record=[];calls=[];diff=[];audit=[];bad=[];reads=0;special=[]
 starts=[];nold=0;extra=Counter();cards=Counter()
 for base in blocks:
  dir=base/'pilot'
  data=rows(dir/'paired.jsonl');prev={};forecasts={}
  raw=rows(dir/'audit.jsonl');rank={};chosen=[]
  for e in raw:
   if e['kind']=='query' and e['request']['op']=='rank':rank=e['request']['state']
   if e['kind']=='choice':chosen.append((e,rank))
   if e['kind']=='start':starts.append(15 if e['is_question_round']else e['round_num'])
  nold+=len(chosen);j=0
  reserves={e['id']:e for e in data if e['kind']=='reservePlan'}
  for z in data:
   k=z['kind']
   if k=='before':prev[z['id']]=z
   if k=='forecast':forecasts[z['id']]=z
   if k=='cancel':
    extra['cancel']+=1
    b=prev[z['id']];x=b['vision'];native=(x.get('step')or{}).get('promotionPreview')
    plan=reserves.get(z['id']);old=plan['old']if plan else None
    ok=bool(b['time']<=z['time'] and not b['prediction'] and not x.get('pick') and
          ((old and native==old and z['time']<=plan['time']) or
           (not old and not native and x['action'] in ('Look',''))))
    special.append([base.name,z['id'],b['round'],z['detail'],dump(old),dump(native),x['action'],int(ok)])
    if not ok:bad.append([base.name,z['id'],'exceptional action'])
    continue
   if k=='gesture':extra['gesture']+=1
   if k in ('layout','card'):
    p=forecasts.get(z['id'])
    equal=norm(z['old'])==norm(z['new'])
    ok=p and p['time']<=z['time']and p['new']==z['new']and z['old'] is not None
    calls.append([base.name,z['id'],z['round'],k,int(equal),int(bool(ok)),dump(z['old']),dump(z['new'])])
    if not ok or not equal:bad.append([base.name,z['id'],k])
   if k!='pair':continue
   b=prev[z['id']];x=b['vision'];old,inputs=chosen[j];j+=1
   seq=base.name+'-'+str(z['id'])
   qa=norm(old['raw'])==norm(z['old']) and inputs==b['inputs']and b['time']<=old['time']<=z['time'] and b['prediction']==z['new'] and x['index']==z['id']
   if not qa:bad.append([seq,'control',list(k for k in set(inputs)|set(b['inputs'])if inputs.get(k)!=b['inputs'].get(k))])
   if not (lab/b['raw']['source']).is_file():bad.append([seq,'missing image'])
   if z['preview']:extra['preview']+=1;continue
   eq=norm(z['old'])==norm(z['new'])
   if z['old']['kind']=='field':
    eq=bool(eq and b.get('plan') and norm(b['plan'][0])==norm(z.get('placement')))
   vis=bool(semantic(z,b))
   first=ranked(x);q=first[0]['q'] if first else {}
   fields=sorted(k for k in set(q)|set(inputs)if k not in ('op','api')and q.get(k)!=inputs.get(k))
   if x['extra']or x['action'].startswith(('Look','Inspect')):reads+=1
   if z['old']['kind']in ('buy','offer') and vis and norm(z['old'])!=norm(x['pick']):cards['renumber']+=1
   record.append([seq,z['round'],z['label'],int(qa),int(eq),int(vis),x['action'],dump(x['extra']),dump(norm(z['old'])),dump(norm(z['new'])),dump(norm(x.get('pick'))),dump(z.get('placement')),dump(x.get('placement')),','.join(fields),b['time'],old['time'],z['time'],b['raw']['source']])
   if not eq or not vis:
    diff.append(dict(seq=seq,round=z['round'],old=z['label'],exact=eq,vision=vis,fields=fields,op=x['action'],raw=x.get('pick'),plan=x.get('placement'),fromImage=b['raw']['source']))
  if j!=len(chosen):bad.append([base.name,j,len(chosen)])
  if final and len(prev)!=j+sum(z['kind']=='cancel' for z in data):bad.append([base.name,'unpaired'])
  audit.extend([s for s in read(dir/'match.log').splitlines()if '自动对账自愈'in s])
 write(out/'例外流程.csv','日志段 编号 波次 原因 beta1腾位预演 原生腾位预演 原生指令 一致',special)
 write(out/'经济决策.csv','步骤 波次 beta1操作 审核通过 结构预判相符 原生预判相符 原生指令 查验或等待 beta1目标 结构目标 原生目标 beta1落点朝向 原生落点朝向 输入差异 原生预判时间 beta1预判时间 放行时间 源画面',record)
 write(out/'布局与奖励.csv','日志段 编号 波次 类型 结果相同 先于放行 beta1结果 beta2结果',calls)
 (out/'差异.json').write_text(json.dumps(diff,ensure_ascii=False,indent=1),'utf8')
 entry=read(lab/(tag+'.log'))
 finished=bool(blocks and (blocks[-1]/'result-home.bgr').is_file() and 'Summary final=True battle=True' in read(blocks[-1].with_suffix('.log')))
 opening=bool(blocks and ('选择「二重奏」(band_bonus' in read(blocks[0]/'pilot/match.log') or
      any(e.get('kind')=='opening' and e.get('strategy')=='band_bonus' and e.get('verified') for e in rows(blocks[0]/'pilot/paired.jsonl'))) and 'Confirmed QA trial level 20'in entry)
 summary=dict(tag=tag,segments=len(blocks),finished=finished,opening=opening,choices=len(record),verified=sum(e[3]for e in record),exact=sum(e[4]for e in record),vision=sum(e[5]for e in record),reads=reads,placements=sum(e[11]!='null'for e in record),renumber=cards['renumber'],missing=sum(e[10]=='null'for e in record),layout=sum(e[3]=='layout'for e in calls),cards=sum(e[3]=='card'for e in calls),queryOK=sum(e[4]and e[5]for e in calls),rebuild=len(audit),other=extra,bad=bad,waves=starts)
 if final:
  assert finished and opening and len(record)>0 and not bad and starts and max(starts)==max(r[1]for r in record),summary
  assert all(e[3] for e in record)
 (out/'结果.json').write_text(json.dumps(summary,ensure_ascii=False,indent=1),'utf8')
 print(dump(summary)[:560]);print([(s['seq'],s['old'],s['op'],s['fields'][:6]) for s in diff][:6])
 return summary
if __name__=='__main__':score(sys.argv[1],'--final'in sys.argv)
