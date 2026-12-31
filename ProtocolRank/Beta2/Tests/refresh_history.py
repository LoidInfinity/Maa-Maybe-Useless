from history_replay import *
from time import sleep
import shutil
def parse(p):return list(map(json.loads,read(p).splitlines()))
def emit(p,xs):p.write_text(''.join(json.dumps(e,ensure_ascii=False)+'\n' for e in xs),'utf8')
def ready(src,f):
 try:
  return (src/f).exists() and len(parse(src/f))==len(parse(src/'fixtures.jsonl'))
 except Exception:return False
for num in sys.argv[1:]:
 i=int(num);src=root/f'G{i:02}';out=root/f'final/G{i:02}'
 while not ready(src,'results.jsonl'):sleep(8)
 out.mkdir(parents=True,exist_ok=True)
 ctx=dict(histories(i))
 frames=parse(src/'frames.jsonl');result=parse(src/'dispatched.jsonl');fx=parse(src/'fixtures.jsonl');xx=parse(src/'results.jsonl')
 assert len(ctx)==len(frames)==len(result)and len(fx)==len(xx)
 def update(k,typ,inps,outs,indices):
  print(i,typ,len(indices),flush=True)
  if not indices:return
  emit(out/(k+'.in'),[inps[j]for j in indices])
  subprocess.run(['dotnet',str(root/typ/'ProtocolRank.Tests.dll'),str(out/(k+'.in')),str(out/(k+'.out'))],check=True)
  for j,z in zip(indices,parse(out/(k+'.out')),strict=True):
   assert outs[j]['index']==z['index']
   outs[j]=z
 ids=[j for j,d in enumerate(frames) if d.get('context')!=ctx[d['index']]]
 for d in frames:d['context']=dict(ctx[d['index']])
 update('screen','Frame',frames,result,ids)
 emit(out/'frames.jsonl',frames);emit(out/'dispatched.jsonl',result)
 for x in result:
  msg=(x.get('step')or{}).get('ocr',{}).get('FullText','')
  ctx[x['index']]['full']=any(t in msg for t in ('干员已满','整备区已满','无法放置的单位','无法从调度中心购买'))
 ids=[j for j,f in enumerate(fx)if f['op']=='rank' and f['context']!=ctx[f['ix']]]
 for f in fx:
  if f['op']=='rank':f['context']=ctx[f['ix']]
 update('state','Exact',fx,xx,ids)
 emit(out/'fixtures.jsonl',fx);emit(out/'results.jsonl',xx)
 print('done',i,len(xx),len(result),flush=True)
