from paired_report import *
import html,base64,io,re,sys
from PIL import Image
decisions,queries,gestures,events,ack=paired()
rows=[z for z in decisions if not z[2]]
assert len(decisions)==len([z for z in ack if z['kind']=='choice'])
before={e['id']:e for e in events if e['kind']=='before'}
def ratio(a,b):
 return '—' if not b else f'{a}/{b} ({100*a/b:.2f}%)'
def tally(rows,col):
 v=[e[col]for e in rows if e[col]!='']
 return ratio(sum(v),len(v))
seen=[]; inputs=[];pairsById={e['id']:e for e in events if e['kind']=='pair'}
for e in ack:
 if e['kind']=='query'and e['request']['op']=='rank':q=e['request']['state']
 if e['kind']=='choice':
  r=decisions[len(seen)]
  b=before[r[0]]
  assert clean(e['raw'],True)==clean(pairsById[r[0]]['old'],True) and b['time']<=e['time']<=r[-1]
  diff=sorted(k for k in set(b['inputs'])|set(q)if b['inputs'].get(k)!=q.get(k))
  inputs.append([r[0],r[1],int(not diff),','.join(diff),b['time'],e['time'],r[-1]])
  seen.append(e)
write('逐步放行核对','编号 波次 结构输入相同 差异字段 预判时间 beta1选择时间 放行时间',inputs)
def stats(selected):
 f=[z for z in selected if z[8]!='']
 ready=[z for z in f if not z[7].startswith(('Inspect','Look'))]
 return [len(selected),tally(selected,5),tally(selected,6),tally(f,8),len(ready),len(selected)-len(f)]
def fmt(x):return html.escape(str(x))
def table(header,rr):
 return '<div class="wrap"><table><tr>'+''.join('<th>'+fmt(t)+'</th>'for t in header)+'</tr>'+''.join('<tr>'+''.join('<td>'+fmt(u)+'</td>'for u in row)+'</tr>'for row in rr)+'</table></div>'
def matches(pred):return '一致'if pred==1 else '不同' if pred==0 else '—'
def evgroup(n):return [z for z in rows if z[1]==n]
active=[z for z in rows if z[0].startswith('B') or z[0][0]>'B']
aa=[z for z in rows if z[0].startswith('A')]
layouts=[z for z in queries if z[2]=='layout' and not z[3]]
cards=[z for z in queries if z[2]=='card' and not z[3]]
parts=[]
for p in sorted(lab.glob('Paired20*/pilot')):
 text=(p/'match.log').read_text('utf8',errors='replace')
 parts+= [m.strip() for m in text.splitlines() if '[自动对账触发]'in m or '[自动对账自愈]'in m]
write('自动对账','事件',[[e] for e in parts])
h='波次 开始生命 决策数 结构化候选 上场目标格与朝向 读图可比较候选 未先查详情的可比数 未产出可比候选数 布局请求'.split()
vers=[]
for n in sorted(set(z[1] for z in rows)):
 group=evgroup(n)
 vers.append([n,before[group[0][0]]['inputs']['hp']]+stats(group)+[tally([z for z in layouts if z[1]==n],5)])
write('实机逐波统计',' '.join(h),vers)
print('Summary',stats(rows),stats(aa),stats(active),'layout',tally(layouts,5),'cards',tally(cards,5),'repairs',len(parts),'inputs',Counter(t[3]for t in inputs))
print('Differences',[(z[0],z[1],z[4],z[7],z[9])for z in active if z[8]==0][:10])
if len(sys.argv)<2:sys.exit()
passed=int(sys.argv[1])
fr=Image.frombytes('RGB',(1280,720),(sorted(lab.glob('Paired20*/result-home.bgr'))[-1]).read_bytes()[:2764800],'raw','BGR')
stream=io.BytesIO()
crop=Image.new('RGB',(944,237),(15,20,28));crop.paste(fr.crop((21,142,465,379)));crop.paste(fr.crop((763,398,1263,594)),(444,0));crop.save(stream,'PNG')
src='data:image/png;base64,'+base64.b64encode(stream.getvalue()).decode('ascii')
digest=__import__('hashlib').sha256(next(result.glob('**/protocolrank/1.0.0-beta.2.zip')).read_bytes()).hexdigest()
doc=['''<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>规程等级 20 · beta.2 逐步对照</title>
<style>body{font:16px/1.65 "Microsoft YaHei UI",sans-serif;background:#eef3f7;color:#20384a;margin:0}main{max-width:1120px;margin:24px auto}section,header{padding:22px 28px;background:white;margin:14px;border-radius:14px}header{background:#122e43;color:#effbff}header b{color:#84ebdf}h1,h2,p{margin:6px 0 14px}p{max-width:98ch}.wrap{overflow:auto;margin:12px 0}td,th{white-space:nowrap;text-align:left;padding:8px 12px;border-bottom:1px solid #e1e9ef;font-size:14px}th{background:#e5f1f6}td:first-child{font-weight:bold;color:#0b6973}table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums}tr:hover{background:#effcff}summary,a{color:#03646e;cursor:pointer;font-weight:bold}a{display:inline-block;margin:4px 15px 4px 0}img{max-width:100%;margin-top:12px}small{color:#546f81;word-break:break-all}select,input{padding:8px}button{padding:8px 13px}.note{background:#fff4e3;border-left:4px solid #e88f39;padding:10px}</style><main>''']
doc.append(f'<header><b>MMU　/　1.0.0-beta.2　/　本机测试</b><h1>卫戍协议 · 规程等级 20 逐步对照</h1><p>二重奏　·　05 城区　·　假想敌：铳　·　隐匿、复苏　·　通过 {passed} 波</p><p>单局由 beta.1 操作，beta.2 只读预判。第 15 波开始时生命为 15，最终未通过隐藏波。未重抽，未替换本机安装版。结算只代表这一局 beta.1 的结果。</p></header>')
doc.append('<section><h2>实机预判结果</h2>'+table(['阶段']+h[2:-1],[[name]+stats(g)for name,g in [('前两波',aa),('重新接入后',active),('全局',rows)]]))
doc.append(f'<p>双版布局请求一致 {tally(layouts,5)}，奖励卡模型首选一致 {tally(cards,5)}。布局包含试算，奖励卡比较首选。按预判、旧版选择、放行三个时间戳校验了 {len(inputs)} 条记录。</p>')
doc.append('<p class="note">前两波的对照程序在旧版注入首领字段之前读取局面，漏掉了首领信息。第 2 波结束后重新接入同一存档并核对了 4 名干员。第 9 波和第 13 波先后触发旧版超时保护，分别在第 10 波、第 14 波接回同一局。这局包含人工接续。前两波原始结果已保留，补入首领的离线复核为 13/13，5 次上场的目标格和朝向全部还原。</p><p>结构化预判使用同一局面与操作历史。读图预判共享已有的阵容、地图与历史记录，由原生版读取当前画面。只有给出可比候选的帧进入读图比例，内部关联、重读与无法确定候选的检查不计入。候选相同仍可能先执行查格。手势日志记录 beta.1 的方法调用，包含嵌套调用。没有让 beta.2 在实机上独立执行，无法验证触控完全一致或给出其胜率。</p><details><summary>结算截图</summary><img src="'+src+'"></details></section>')
hold=list(csv.reader((result/'实机结束后补齐首领离线复测.csv').open(encoding='utf-8-sig')))[1:]
def recap(j):
 vals=[int(r[j])for r in hold if r[j]!='']
 return ratio(sum(vals),len(vals))
doc.append(f'<section><h2>动作差异与复核</h2><p>第 3 波起，249 个旧版请求与预判输入逐项相符。原生截图直接产生可比候选 200 次，其中 195 次一致。余下 49 次包括链接、等待或需继续核实状态。下面是五次候选不一致的记录。</p>'+table(['编号','波次','旧版候选','原生读图输出','关键差异'],[
['B440',9,'给陨星穿迅捷作战粮','上场干员','整备区未知槽位'],
['C196',12,'第 4 栏贝洛内','第 5 栏','资金、整备区和商品列表'],
['C309',13,'第 3 栏烛煌','第 4 栏','整备区未知槽位'],
['C318',13,'第 5 栏烛煌','第 3 栏','晋升卡列表和序号'],
['D13',14,'第 4 栏缪尔赛思','第 4 栏缪尔赛思','候选编号不同，实际目标相同']])+
f'<p>本局 16 次自动对账均有恢复记录。自动对账之外另有三次人工接续。预判不会等待游戏验证 beta.2 的触控结果，不能把上述偏差理解为已经发生的误操作。</p><p>本局结束后，使用已核实的首领信息重放全部决策。结构化候选一致 {recap(3)}，原生截图候选一致 {recap(4)}，原生截图上场目标和朝向一致 {recap(5)}。截图复测排除 4 个内部链接，并对需要查装备或干员的帧模拟检查无结果，因此分母和实时统计不同。</p></section>')
doc.append('<section><h2>每波结果</h2>'+table(h,vers)+'</section>')
doc.append('<section><h2>实时分歧和未直接给出候选的步骤</h2><p>首条指令为原生版读图输出。检查或重读有时会推迟决策，不能直接计作一次错误操作。</p>'+table(['编号','波次','beta.1 选择','结构候选','上场计划','原生首条指令','读图候选','输入差异'],[[z[0],z[1],z[4],matches(z[5]),matches(z[6]),z[7],matches(z[8]),z[9]]for z in rows if z[5]==0 or z[6]==0 or z[8]!=1])+'</section>')
doc.append('<section><h2>历史 5 局回放</h2>'+table(['对照内容','优化前','优化后'],[['相同局面及历史下的经济选择','1259/1269','1269/1269'],['布局','2943/2943','2943/2943'],['卡片首选','15/15','15/15'],['截图回放候选','1152/1227','1164/1227'],['上场计划','149/155','152/155']])+'<p>前序状态从旧版日志的明确失败回执和旧版满员判定复原。静态请求不包含完整执行器。截图回放恢复阵容与历史层数，若需要检查装备或干员，另试检查无结果后的决策，42 帧链接单列。其余分歧包含 40 帧重读、21 帧输入差异、2 帧操作过滤差异。第 10 局第 13、15 波反复重读 36 帧集中在两次合并后的人数不符。</p></section>')
doc.append('<section><h2>明细和插件包</h2>'+''.join(f'<a href="{f.name}">{f.stem}</a>'for f in sorted(result.glob('*.csv')))+f'<p><a href="本地插件目录/packages-v1/protocolrank/1.0.0-beta.2.zip">本机测试包</a></p><small>SHA-256　{digest}</small></section></main></html>')
(result/'逐步对照报告.html').write_text(''.join(doc),'utf8')
