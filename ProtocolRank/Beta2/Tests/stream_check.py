import subprocess,json
from pathlib import Path
root=Path('tools/local/protocol-rank/Shadow')
def norm(o):return {k:v for k,v in (o or {}).items() if k!='logit'}
with subprocess.Popen(['dotnet',str(root/'Pipe/ProtocolRank.Tests.dll'),'--pipe'],stdin=subprocess.PIPE,stdout=subprocess.PIPE,encoding='utf8')as proc:
 assert proc.stdout.readline().strip()=='READY'
 for i in [2,4,6,8,10]:
  file=root/f'final/G{i:02}/context-input.jsonl'
  if not file.exists():continue
  n=0;fails=[]
  for line in file.read_text('utf8').splitlines():
   item=json.loads(line)
   expected=item.pop('decision',item.pop('plan',None))
   proc.stdin.write(json.dumps(item,ensure_ascii=False)+'\n');proc.stdin.flush()
   res=json.loads(proc.stdout.readline())
   ok=expected==res.get('plan') if item['op']=='layout' else norm(expected)==norm(res.get('pick'))
   if not ok:fails.append(item['ix'])
   n+=1
  print(i,n,len(fails),fails[:8],flush=True)
 proc.stdin.close()