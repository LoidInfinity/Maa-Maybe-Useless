"""Compare previous recorded games. Derive receipts from earlier steps only."""
from compare import *
root=lab/'Shadow'
def histories(i):
 events=list(be(i));prev=None;rd=None
 # Missing record can also mean a cancelled preflight. Only explicit negative
 # receipts between two decisions are evidence that a slot was blocked.
 lines=beta(i).splitlines()
 spans=[j for j,line in enumerate(lines) if '[AlphaArk] R'in line]
 aligned=len(spans)==sum(e['kind']=='choice' for e in events)
 if not aligned and any('[无法购买]' in s or '[穿装拒收]' in s for s in lines):
  raise ValueError('Cannot align explicit receipts')
 ix=0
 for j,e in enumerate(events):
  if e['kind']=='step':
   st=e
   if prev:
    k,last,after=prev
    evidence='\n'.join(lines[spans[ix-1]+1:spans[ix]]) if aligned and ix<len(spans) else ''
    if k['kind']=='buy' and '[无法购买]' in evidence and last['money']==st['money'] and last['shop']==st['shop']:
     blocked.add(k['idx'])
    elif k['kind']=='equip' and '[穿装拒收]' in evidence:
     item=next((u for u in after['bag'] if u['uid']==k['item']),None)
     if item:denied.add((item['slot'],k['target']))
    prev=None
  if e['kind']=='record':
   if e['action']=='refresh':blocked.clear()
   if e['action']=='equip' and prev:denied={p for p in denied if p[0]!=prev[0]['item']-300}
   prev=None
  if e['kind']=='query' and e['request']['op']=='rank':
   q=e['request']['state']
   token=e['name'],q['round']
   if token!=rd:
    rd=token;blocked=set();denied=set()
  if e['kind']=='choice':
   yield j,dict(blockedShop=sorted(blocked),rejected=sorted(denied))
   prev=(e['raw'],st,q);ix+=1
def run(i):
 folder=root/f'G{i:02}'
 folder.mkdir(exist_ok=True)
 ctx=dict(histories(i))
 frames=list(reconstruct(i));fx=list(samples(i))
 assert len(ctx)==len(frames)
 for d in frames:d['context']=ctx[d['index']]
 def dispatch(op,rows,src,dst):
  (folder/src).write_text(''.join(json.dumps(e,ensure_ascii=False)+'\n'for e in rows),'utf8')
  subprocess.run(['dotnet',str(root/op/'ProtocolRank.Tests.dll'),str(folder/src),str(folder/dst)],check=True)
  result=[json.loads(s)for s in read(folder/dst).splitlines()]
  assert len(rows)==len(result)
  print(i,op,len(rows),sum(t.get('ok',False)for t in result),flush=True)
  return result
 native=dispatch('Frame',frames,'frames.jsonl','dispatched.jsonl')
 for x in native:
  msg=(x.get('step')or{}).get('ocr',{}).get('FullText','')
  ctx[x['index']]['full']=any(t in msg for t in ('干员已满','整备区已满','无法放置的单位','无法从调度中心购买'))
 for f in fx:
  if f['op']=='rank':f['context']=ctx[f['ix']]
 dispatch('Exact',fx,'fixtures.jsonl','results.jsonl')
if __name__=='__main__':
 for i in sys.argv[1:]:run(int(i))
