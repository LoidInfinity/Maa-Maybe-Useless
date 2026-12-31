from paired_report import *
import subprocess
p=lab/'Paired20'/'pilot'
before={t['id']:t for t in jl(p/'paired.jsonl')if t['kind']=='before'}
pairs=[z for z in jl(p/'paired.jsonl')if z['kind']=='pair']
stream=jl(p/'audit.jsonl')
bosses=set(q['request']['state']['boss']for q in stream if q['kind']=='query'and q['request']['state'].get('boss'))
assert len(bosses)==1
boss=next(iter(bosses)); ix=0; rows=[]
with subprocess.Popen(['dotnet',str(sh/'Pipe/ProtocolRank.Tests.dll'),'--pipe'],stdin=subprocess.PIPE,stdout=subprocess.PIPE,encoding='utf8')as proc:
 def predict(d,q,op):
  item=dict(ix=d['id'],i=1,q=q,op=op,kind=op,context=d['context'],remaining=left)
  proc.stdin.write(pack(item)+'\n');proc.stdin.flush()
  return json.loads(proc.stdout.readline())
 assert proc.stdout.readline().strip()=='READY'
 for e in stream:
  if e['kind']=='step':left=e['remaining_deploy']
  if e['kind']=='query'and e['request']['op']=='rank':actual=e['request']['state']
  if e['kind']!='choice':continue
  pair=pairs[ix];d=before[pair['id']];ix+=1
  q=dict(d['inputs'],boss=boss)
  assert q==actual
  new=predict(d,q,'rank')['pick']
  pos=None
  if new['kind']=='field':pos=predict(d,dict(q,field_uid=new['uid']),'layout')['plan'][0]
  rows.append([d['id'],d['round'],pair['label'],int(clean(pair['new'],True)==clean(pair['old'],True)),int(clean(new,True)==clean(pair['old'],True)),int(pair['placement']==pos)if pos else '',pack(pos),pack(pair['placement'])])
 proc.stdin.close()
write('前两波首领字段复核','编号 波次 beta1操作 实时一致 补入首领后离线一致 上场计划一致 回放落点和朝向 beta1计划',rows)
print(len(rows),sum(r[3]for r in rows),sum(r[4]for r in rows),Counter(r[5]for r in rows))
