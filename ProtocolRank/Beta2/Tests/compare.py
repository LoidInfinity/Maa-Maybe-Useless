import json,re,sys,subprocess,os
from pathlib import Path
lab=Path('tools/local/protocol-rank')
v=lab/'visionNext'
out=Path('../MMU-MaaEngine-Preview/原生引擎纠错与二重奏复测')
import csv,collections,hashlib
from collections import defaultdict,Counter
def read(p):return p.read_text('utf8',errors='replace')
def h(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def prefix(i):return 'Twin'+('N' if i%2 else 'B')+f'{i:02}'
def native(i):
 for f in sorted(lab.glob(prefix(i)+'*/actions.jsonl')):
  for l in read(f).splitlines():
   x=json.loads(l)
   yield x|{'name':f.parent.name}
def beta(i):
 return '\n'.join(read(f)for f in sorted(lab.glob(prefix(i)+'*/pilot/match.log')))
def mainlog(i):
 return '\n'.join(read(f) for f in sorted(lab.glob(prefix(i)+'*.log')))
def queries(i,kind=None):
 return [(e['data']['request'],e['data']['response'],e)for e in native(i)if e['kind']=='query' and (not kind or e['data']['request']['op']==kind)]
def steps(i):
 return [e['data']|dict(frame=e['index'],name=e['name']) for e in native(i)if e['kind']=='step']
def key(q):return (q['name'],q.get('elite'),tuple(a['name'] for a in q.get('items',[])))
def fmt(q):return f"{q['uid']}{q['name']}"+('*'if q['elite'] else '')+'('+''.join(str(v)for v in q['cell'])+q.get("dir","?")[0]+')'+','.join(a['name']for a in q['items'])
def showboard(b):return ' '.join(fmt(u)for u in b)

a=lab/'ParitySeries';driver=lab/'runnerParity';older=lab/'runnerParityOld';inst=Path('../maamaybeuseless/protocolrank')
dest=out.parent/'双版本逐波实测';dest.mkdir(exist_ok=True)
def be(i):
 for f in sorted(lab.glob(prefix(i)+'*/pilot/audit.jsonl')):
  for l in read(f).splitlines():yield json.loads(l)|dict(name=f.parent.parent.name)

root=lab/'ExactBeta'
def reconstruct(i):
 ev=list(be(i));mp=next((e['request']['state']['map'] for e in ev if e['kind']=='query' and e['request']['state'].get('map')),'');st=None;last=None;lay={};hist={}
 for j,e in enumerate(ev):
  if e['kind']=='step':st=e;last=None
  if e['kind']=='query':
   req=e['request'];op=req['op'];q=req['state']
   if op=='rank':last=e
   if op=='layout' and 'field_uid'in q and st:lay=e['response'].get('plan')
  if e['kind']=='choice':
   q=last['request']['state'];op=e['action']
   yield dict(game=i,index=j,briefingMap=mp,source=f"{st['name']}/pilot/frames/{st['index']}.bgr",before=q,history=hist,expected=e['raw'],plan=lay if op=='field' else [],observed=st['covenant_layers'],remaining=st['remaining_deploy'])
   hist=q.get('layers',{})
   lay=[]
def writeframes(games):
 with (work/'frames.jsonl').open('w',encoding='utf8')as fp:
  for i in games:
   for x in reconstruct(i):
    print(json.dumps(x,ensure_ascii=False),file=fp)

def samples(i):
 ev=list(be(i));last=None;st=None
 for j,e in enumerate(ev):
  if e['kind']=='step':st=e;last=None
  if e['kind']=='query':
   req=e['request'];op=req['op'];q=req['state'];rsp=e['response']
   if op=='rank':
    last=e
   if op=='layout':
    yield dict(i=i,op=op,ix=j,q=q,plan=rsp['plan'],kind='field' if 'field_uid' in q else 'team')
   if op=='card':
    yield dict(i=i,op=op,ix=j,q=q,decision=rsp['ranked'][0],kind='card')
  if e['kind']=='choice':
   assert last and st,(i,j)
   yield dict(i=i,op='rank',ix=j,q=last['request']['state'],decision=e['raw'],kind=e['action'],remaining=st['remaining_deploy'])
def writefixtures(games):
 with (work/'fixtures.jsonl').open('w',encoding='utf8') as file:
  for i in games:
   for x in samples(i):
    print(json.dumps(x,ensure_ascii=False),file=file)

def check(i):
 global work
 work=root/('G%02d'%i)
 work.mkdir(exist_ok=True)
 writefixtures([i]);writeframes([i])
 for dr,f,g in [('Test','fixtures','results'),('Frame','frames','dispatched')]:
  src=work/(f+'.jsonl');dst=work/(g+'.jsonl')
  subprocess.run(['dotnet',str(root/dr/'ProtocolRank.Tests.dll'),str(src),str(dst)],check=True)
  if len(read(src).splitlines())!=len(read(dst).splitlines()):raise ValueError('truncated test')
  print(i,f,len(read(dst).splitlines()),flush=True)
if __name__=='__main__':
 for n in sys.argv[1:]:check(int(n))
