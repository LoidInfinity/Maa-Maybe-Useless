"""Recover beta.1 hand-full signal only for structured historical replays.
Not included in the plugin. Never pass this derived value to the native frame test."""
from pathlib import Path
import sys,json,subprocess
import numpy as np
import run_live
from agent.vision import StrongholdVision,StrongholdGeometry
sh=Path('tools/local/protocol-rank/Shadow')
v=object.__new__(StrongholdVision);v.geo=StrongholdGeometry(sh/'BetaPilot/stronghold_rl_ai/data')
def read(p):return [json.loads(s)for s in p.read_text('utf8').splitlines()]
def dump(p,items):p.write_text(''.join(json.dumps(x,ensure_ascii=False)+'\n'for x in items),'utf8')
for arg in sys.argv[1:]:
 w=sh/'final'/('G%02d'%int(arg))
 rows=read(w/'fixtures.jsonl');prev=read(w/'results.jsonl')
 flags={}
 for frame in read(w/'frames.jsonl'):
  img=np.fromfile(sh.parent/frame['source'],dtype=np.uint8).reshape(720,1280,3)
  flags[frame['index']]=bool(v.is_hand_full(img))
 part=[]
 for j,e in enumerate(rows):
  if e['op']=='rank' and flags[e['ix']]!=e['context']['full']:
   part.append(j);e['context']['full']=flags[e['ix']]
 if part:
  dump(w/'hud-input.jsonl',[rows[j]for j in part])
  subprocess.run(['dotnet',str(sh/'Exact/ProtocolRank.Tests.dll'),str(w/'hud-input.jsonl'),str(w/'hud-output.jsonl')],check=True)
  for j,x in zip(part,read(w/'hud-output.jsonl'),strict=True):
   assert x['index']==rows[j]['ix'];prev[j]=x
 dump(w/'context-input.jsonl',rows);dump(w/'context-output.jsonl',prev)
 print(arg,len(part),len(prev),sum(not e['ok']for e in prev))
