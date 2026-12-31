using Newtonsoft.Json.Linq;
using System.Text;
namespace ProtocolRank;

// Only registered MaaCore tasks can be scheduled here. Never forward gestures,
// paths or commands supplied by the decision engine.
internal sealed partial class MaaPlayer(Advisor ai,Action<string> log,ShopReader? reader=null) : IDisposable
{
    readonly Dictionary<string,string> values=new();
    readonly Dictionary<string,int> retries=new();
    Plan? plan;
    int pages,back,quiet,round,level,steps,turn,serial,team;
    bool amiya;
    readonly HashSet<int> triedSquad=[];
    string band="band_bonus";
    JObject? state;
    internal bool SeenRound=>round>0;
    internal bool Ready()
    {
        if(ai.Ready()) return true;
        log("未找到完整的 AlphaArk 决策文件。");
        return false;
    }
    internal void Begin(Plan chosen)
    {
        plan=chosen;
        ai.Connect();
        pages=back=quiet=round=steps=turn=team=0;
        level=1; serial=1; amiya=false; band="band_bonus";
        capacity=8;inspectingUnit=-1;
        lastGear.Clear();returned.Clear();merged=null;returnCheck=null;
        summons.Clear();
        ClearSurvey();
        handOffset=missedRolls=0;rolled=null;
        ResetTurn();lastCost=-1;lastCostLevel=lastCostRound=0;layers.Clear();uncertain.Clear(); previousHp=0;
        triedSquad.Clear();
        state=null;
        inspecting=-1;worn=null;
        bench.Clear(); board.Clear(); bag.Clear(); block.Clear();
        retries.Clear(); values.Clear(); pending=null;lastFace=null;faceRetries=0;
        log("MaaCore 已接管识别与操作，AlphaArk 决策已就绪。");
    }
    internal void Recover()
    {
        quiet=0;
        values.Clear();
        pending=null;
        inspecting=-1;worn=null;
        inspectingUnit=-1;
        bag.Clear();returned.Clear();returnCheck=null;NewGearTurn();block.RemoveWhere(k=>k.StartsWith("inspect"));
        promoProbe=promoVerified=null;
        ResetGrid();queryCell=null;checkedCells.Clear();
    }
    internal bool Fast=>reader?.Active==true;
    internal int Difficulty(byte[] frame)=>reader?.Level(frame)??Levels.Read(frame);
    internal void Observe(Briefing briefing,byte[] frame)=>briefing.ObserveMap(frame,reader?.Pacts(frame));
    int faceRetries;
    Place? lastFace;
    internal string Quick(byte[] frame)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        values.Clear();
        quiet=0;
        if(reader?.Scan(frame,(name,value)=>OnScreen(name,value,false))!=true)
        {
            if(lastFace is {} target && pending is {Piece:{},Cell:{} actual} &&
                Same(target,actual) && reader?.DirectionPrompt(frame)==true)
            {
                if(++faceRetries>2){log("朝向未确认，已保留本局。");return "";}
                log($"仍在选择朝向，按原目标 ({target.X},{target.Y}) {target.Dir} 重试。");
                return "Face"+target.X+target.Y+target.Dir;
            }
            if(Limit("等待等级栏"+round,1))return "Look";
            log("等级栏未确认，改用逐项识别复核。");
            return "Slow";
        }
        lastFace=null;faceRetries=0;
        retries.Remove("等待等级栏"+round);
        var elapsed=watch.ElapsedMilliseconds;
        var next=Decide(frame);
        System.Diagnostics.Trace.WriteLine($"MMU Shop {elapsed}ms, total {watch.ElapsedMilliseconds}ms, {next}");
        return next;
    }
    public void Dispose(){reader?.Dispose();ai.Dispose();}
    bool Limit(string key,int max)
    {
        retries[key]=retries.GetValueOrDefault(key)+1;
        if(retries[key]<=max)return true;
        log("多次未能确认界面变化，停止操作。"+key);
        return false;
    }
    string Text(string key)=>values.GetValueOrDefault(key,"");
    int Number(string key,int max=99)
        =>int.TryParse(Text(key),out int n) && n>=0 && n<=max ? n : -1;

    internal string? OnScreen(string key,JObject? data,bool recovery,byte[]? frame=null)
    {
        if(key.EndsWith("Miss",StringComparison.Ordinal))return null;
        if(frame!=null && key is "BoardName" or "NoBoard" or "UnitName" or "NoUnit" &&
           FieldName(data,ai.Names)==null && reader?.Detail(frame,ai.Names) is {} titleData)
        {
            data=titleData;
            key=key is "BoardName" or "NoBoard"?"BoardName":"UnitName";
        }
        if(key is "Shop" or "ReadyText" or "Reward") {values.Clear();quiet=0;}
        if(key=="Empty")values["Gold"]="0";
        if(ObserveStep!=null && data?.Value<string>("text")!=null)observations[key]=data;
        if(data?.Value<string>("text") is {} text)
        {
            text=text.Trim();
            double score=data.Value<double?>("score")??0;
            if(key=="ZeroOutline" && board.Count==capacity && pending?.Piece==null)
                values.TryAdd("Slots","0");
            else if(key=="ZeroSlots")
            {
                // The wide crop sometimes includes the label's colon and reads A/M
                // over the single stroke of 1. Never override a valid wide reading.
                if(score>=.98 && text=="1" && Number("Slots",12)<0)values["Slots"]="1";
                if(score>=.55 && text is "0" or "o" or "O" or "０" && Text("MaybeZero")=="0")
                    values.TryAdd("Slots","0");
            }
            else if(key=="Slots" || key.StartsWith("Cost"))
            {
                if(text is "o" or "O" or "０")text="0";
                if(key=="Slots" && text=="0" && score>=.35)values["MaybeZero"]="0";
                if(score>=(key=="Slots"?.50:.58))values[key]=text;
            }
            else if(score>=.70 || key.StartsWith("Lv") && score>=.56)values[key]=text;
        }
        if(key is "Calendar2" or "Title2" or "Terminal1" or "Event1" or "Resume2" or "Supply" or "Notice" or "CheckInDate")
        {
            if(!recovery) return "";
            string site=key.TrimEnd('1','2');
            return Limit(site,3) ? "Go"+site : "";
        }
        if(key is "GoTitle" or "GoCalendar" or "GoTerminal" or "GoEvent" or "GoResume" or "GoSupply" or "GoNotice" or "GoCheckInDate")return "Recover";
        if(key=="Idle")return ++quiet>(recovery?105:200) ? "" : recovery?"Recover":"Look";
        if(plan==null)return null;
        switch(key)
        {
            case "Page":
                if(amiya)return "";
                if(++pages<=5)return "Scroll";
                if(++back<=2)return "ToTop";
                amiya=true;
                log("翻页未能确认复奏，返回顶部查找阿米娅。");
                return "Default";
            case "Selected":
                log("已核对复奏策略名称。");
                return Limit("确认复奏",2) ? "Choose":"";
            case "DefaultText":
                if(!amiya) return "";
                band="band_amiya";return Limit("确认阿米娅",2) ? "Choose":"";
            case "NeedPair":case "NeedOne":
                values.Clear();return null;
            case "Form":
                for(int i=0;i<3;i++)
                {
                    if(!string.IsNullOrEmpty(Text("Ban"+i)) || !triedSquad.Add(i))continue;
                    return "Pair"+i;
                }
                if(++team==1)
                {
                    log("已检查自选编队，跳过本局禁用的干员。");
                    return "TeamOK";
                }
                return team<=10?"Look":"";
            case "TeamOK":
                return Limit(key,3)?"Look":"";
            case "BoardName":case "NoBoard":
                return ReadFieldTitle(key=="BoardName"?data:null);
            case "UnitName":case "NoUnit":
                if(exchange is {WaitingReserve:true} receipt)
                {
                    exchange=receipt with {WaitingReserve=false,BenchTitle=FieldName(data,ai.Names)??""};
                    return "CloseDetail";
                }
                if(inspectingUnit<0)return "";
                string title=CleanTitle(Text("UnitName"));
                if(promoProbe is {} asked)
                {
                    promoVerified=key=="UnitName" && title==asked.Name &&
                        inspectingUnit==asked.Slot ? asked : null;
                    promoProbe=null;inspectingUnit=-1;
                    return "CloseDetail";
                }
                if(key=="UnitName" && ai.Names.Contains(title) && !bench.Any(u=>u.Slot==inspectingUnit))
                {
                    bench.Add(new Unit(serial++,title,inspectingUnit));
                    log($"详情确认整备位 {inspectingUnit+1}，{title}。");
                }
                inspectingUnit=-1;
                return "CloseDetail";
            case "GearName":case "NoGear":
                if(inspecting<0)return "";
                string gear=CleanTitle(Text("GearName"));
                bool? grade=ai.Upgradeable.Contains(gear)?GearGrade(frame):false;
                if(key=="GearName" && ai.Gear.Contains(gear) && gear!="投机骰子" && grade.HasValue)
                    RecordGear(inspecting,gear,grade.Value);
                else if(gear!="投机骰子" && detailAttempts.TryAdd(inspecting,1))
                    block.Remove("inspect"+inspecting);
                inspecting=-1;
                return "CloseDetail";
            case "Collapsed":
                if(worn!=null)return Limit("装备弹窗"+round,5)?"CheckReplace":"";
                return Limit("展开"+round,3)?"Expand":"";
            case "ReplaceClose":
                if(worn is {} refusedGear)
                {
                    worn=null;
                    unconfirmedGear.Add(refusedGear.Gear.Id);
                    block.Add("equip"+refusedGear.Gear.Id);
                    block.Add("gearFull"+refusedGear.Owner.Id);
                    log($"已取消装备替换，保留 {refusedGear.Owner.Name} 的原装备，本回合不再向其穿戴。");
                }
                return "Look";
            case "Expand":return "Look";
            case "Warning":
                return SeenRound && Limit("警告"+round,3)?"Allow":"";
            case "Pick":
                if(!Enumerable.Range(0,3).Any(i=>Text("Card"+i).Length>0))
                    return Limit("等待卡片"+round,4)?"Look":"";
                return Limit("奖励"+round,4) ? "CardAt"+PickReward(frame):"";
            case "Open":case "Choose":case "Default":case "Scroll":case "ToTop":
            case "Pair0":case "Pair1":case "Pair2":case "CardOK0":case "CardOK1":case "CardOK2":case "Allow":
            case "CloseDetail":case "Start":case "Lock":case "RollNow":
                return "Look";
            case "Bonus":
                return Limit("点击复奏",2)?"Look":"";
        }
        if((key.StartsWith("Move") || key.StartsWith("Position")) && pending is {Piece:{},Cell:{} cell})
        {
            lastFace=cell;faceRetries=0;
            return "Face"+cell.X+cell.Y+cell.Dir;
        }
        if(key.StartsWith("Recall") || key.StartsWith("Retire")) return "Look";
        if(key.StartsWith("Equip") || key.StartsWith("Sell") || key.StartsWith("Face") || key.StartsWith("Pay") || key.StartsWith("UpgradeOK"))return "Look";
        return null;
    }

    int PickReward(byte[]? frame)
    {
        string Normalize(string s)=>string.Concat(s.Normalize(NormalizationForm.FormKC)
            .Where(char.IsLetterOrDigit)).Replace("悬赏","").Replace("·","");
        var names=Enumerable.Range(0,3).Select(i=>Normalize(Text("Card"+i))).ToArray();
        var descriptions=frame==null?null:reader?.Descriptions(frame);
        int choice=0;
        var cards=new JArray();
        for(int index=0;index<3;index++)
        {
            var name=names[index];
            if(name.Length<2 && !(name=="W" && Text("Card"+index).Contains("悬赏")))break;
            var matches=ai.Cards.Where(c=>Normalize(c.Value<string>("name")??"")==name).ToList();
            if(descriptions!=null && Text("Reward").Contains("悬赏"))
            {
                var detail=Normalize(descriptions[index]);
                var category=name.TrimEnd('I','V');
                // Tier glyphs are ambiguous. Resolve duplicates from the full
                // enemy description only when one catalog entry matches.
                var exact=ai.Cards.Where(c=>{
                    string desc=Normalize(c.Value<string>("desc")??"");
                    return desc.Length>=12 && detail.Contains(desc) &&
                        Normalize(c.Value<string>("name")??"").TrimEnd('I','V')==category;
                }).ToList();
                if(exact.Count==1)matches=exact;
            }
            if(matches.Count!=1)break;
            names[index]=Normalize(matches[0].Value<string>("name")??"");
            cards.Add(matches[0].DeepClone());
        }
        if(cards.Count==3 && state!=null)
        {
            var q=(JObject)state.DeepClone();
            q["shop"]=new JArray();q["cards"]=cards;q["promo"]=false;
            var first=ai.Query("card",q)["ranked"]?.First;
            if(first?.Value<string>("kind")=="card" && first.Value<int?>("idx") is int i && i is >=0 and <3)
            {
                choice=i;
                log("已匹配三张卡片，采用 AlphaArk 决策。");
            }
        }
        else
        {
            // Prefer a clearly identified non-flight, non-concealment bounty.
            int preferred=Array.FindIndex(names,n=>n.Length>1 && !n.Contains("飞行") && !n.Contains("隐匿") && !n.Contains("致命"));
            if(preferred>=0)choice=preferred;
        }
        log($"{Text("Reward")}，选择第 {choice+1} 项 {names[choice]}。");
        return choice;
    }
}
