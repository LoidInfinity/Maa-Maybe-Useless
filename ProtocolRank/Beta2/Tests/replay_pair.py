from paired_report import *
import subprocess
lines=[];ids=[];cases=[];targets=[]
folder=sh/'holdout';folder.mkdir(exist_ok=True)
for j,path in enumerate(sorted([z for z in lab.glob('Paired20*')if z.is_dir() and (z/'pilot/paired.jsonl').exists()])):
 labid=chr(65+j);p=path/'pilot'
 events=jl(p/'paired.jsonl')
 bb={z['id']:z for z in events if z['kind']=='before'}
 it=iter([z for z in events if z['kind']=='pair'])
 history={}
 for e in jl(p/'audit.jsonl'):
  if e['kind']=='step':st=e
  if e['kind']=='query'and e['request']['op']=='rank':state=e['request']['state']
  if e['kind']!='choice':continue
  old=next(it);z=bb[old['id']]
  assert old['old']==e['raw']
  inp=dict(z['inputs'])
  if labid=='A':inp['boss']='boss_2'
  assert inp==state
  ctx=dict(z['context']);ix=len(ids)+1
  cases.append(dict(ix=ix,i=1,kind='rank',op='rank',context=dict(ctx),remaining=st['remaining_deploy'],q=inp))
  ctx.pop('full',None)
  lines.append(dict(game=1,index=ix,before=inp,history=history,context=ctx,briefingMap='m05',source=str((p/'frames'/f"{st['index']}.bgr").relative_to(lab))))
  history=dict(inp['layers'])
  ids.append(labid+str(z['id']));targets.append(old)
def dump(path,data):path.write_text(''.join(pack(row)+'\n' for row in data),'utf8')
dump(folder/'input.jsonl',lines)
dump(folder/'state.jsonl',cases)
if not (folder/'output.jsonl').exists():
 subprocess.run(['dotnet',str(sh/'Frame/ProtocolRank.Tests.dll'),str(folder/'input.jsonl'),str(folder/'output.jsonl')],check=True)
with subprocess.Popen(['dotnet',str(sh/'Pipe/ProtocolRank.Tests.dll'),'--pipe'],stdin=subprocess.PIPE,stdout=subprocess.PIPE,encoding='utf8')as pr:
 assert pr.stdout.readline().strip()=='READY'
 replies=[]
 for case in cases:
  pr.stdin.write(pack(case)+'\n');pr.stdin.flush()
  out=json.loads(pr.stdout.readline());assert out['index']==case['ix'];replies.append(out)
 pr.stdin.close()
dump(folder/'picked.jsonl',replies)
rr=[]
for key,original,d,x,y in zip(ids,targets,lines,jl(folder/'output.jsonl'),replies,strict=True):
 assert d['index']==x['index']
 row=diag(x);expected=original['old'];k=expected['kind']
 same='' if k=='link' else int(clean(row)==clean(expected))
 plan=None
 if k=='field':
  plan=int(any(t['q']['op']=='layout' and original['placement']in t['rows']for t in x['trace']))
 rr.append([key,d['before']['round'],original['label'],int(clean(y['pick'],True)==clean(expected,True)),same,plan,x['action'],pack(x['extra']),pack(clean(row)),d['source']])
write('实机结束后补齐首领离线复测','编号 波次 beta1选择 结构选择一致 读图候选一致 读图上场计划一致 复查后指令 需先检查 复查后候选 实测帧',rr)
print(len(rr),sum(x[3]for x in rr),Counter(x[4] for x in rr),Counter(x[5] for x in rr),[x[0]for x in rr if x[4]==0])
