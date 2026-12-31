using Newtonsoft.Json.Linq;

namespace ProtocolRank;

internal sealed partial class MaaPlayer
{
    int buys,sells,refreshes,confirmed,previousHp,raising,itemColumn=-1;
    bool froze,freezePending;
    readonly HashSet<int> fielded=[],benched=[],uncertain=[];
    readonly Dictionary<string,int> layers=[];
    internal Action<JObject,byte[]>? ObserveStep {get;set;}
    readonly Dictionary<string,JObject> observations=[];
    int rankIndex;
    int saleBadge,laggingSlots=-1,effectiveSlots;
    string? selected;
    readonly List<string> skipped=[];
    void ResetTurn()
    {
        promoVerified=promoProbe=null;
        ResetSurvey();NewGearTurn();
        filledThisRound=false;rejectedPairs.Clear();DecisionContext=null;
        receiptRetries=0;
        laggingSlots=-1;
        planned=false;moves=0;goals.Clear();buffered.Clear();links.Clear();shopRetry=null;missingCards.Clear();
        activeLayers.Clear();visibleIcons=missedCounters=0;
        buys=sells=refreshes=confirmed=raising=0;
        froze=freezePending=false;
        fielded.Clear();benched.Clear();
        itemColumn=-1;
    }
    internal string Decide(byte[] frame)
    {
        rankIndex=0;selected=null;skipped.Clear();refused.Clear();repairs.Clear();grid=null;
        effectiveSlots=-1;
        PromotionPreview=null;
        string action=Choose(frame);
        if(action.StartsWith("Retire") && pending?.Piece?.At is {} from)
        {
            saleBadge=Badge(frame,from,handOffset);
            salePixels=Sample(frame,from,handOffset);
        }
        if(action.StartsWith("Sell") && pending?.Piece is {At:null} reserve)
            reserveBefore=ReserveSample(frame,reserve.Slot,handOffset);
        ObserveStep?.Invoke(new JObject {
            ["promotionPreview"]=PromotionPreview,
            ["activeLayers"]=JObject.FromObject(activeLayers),["lastSeenLayers"]=JObject.FromObject(layers),
            ["litIcons"]=visibleIcons,["missingCounters"]=missedCounters,["missingCards"]=new JArray(missingCards.Order()),
            ["round"]=round,["turn"]=turn,["action"]=action,["remaining"]=Number("Slots",12),
            ["effectiveSlots"]=effectiveSlots,["candidate"]=selected,["rank"]=rankIndex,["skipped"]=new JArray(skipped),
            ["offset"]=handOffset,["uncertain"]=new JArray(uncertain),["ocr"]=JObject.FromObject(values),
            ["board"]=new JArray(board.Select(u=>u.Json())),["bench"]=new JArray(bench.Select(u=>u.Json())),
            ["level"]=level,["hp"]=previousHp,["capacity"]=capacity,["gold"]=Number("Gold"),
            ["raw"]=JObject.FromObject(observations),["vision"]=VisionLog(),
            ["refused"]=new JArray(refused),["verified"]=new JArray(board.Where(Verified).Select(u=>u.Id))
        },frame);
        observations.Clear();
        return action;
    }
    // Stable identities survive hand/board transitions. Merged/sold pieces
    // must also leave the per-turn action masks.
    void Forget(Unit u)
    {
        Invalidate(u.Id);RemovePortrait(u.Id);ForgetLink(u.Id);
        if(enteredCell==u.Id)enteredCell=null;
        fielded.Remove(u.Id);benched.Remove(u.Id);uncertain.Remove(u.Id);
        board.Remove(u);bench.Remove(u);
    }
    // The transparent Roman numeral badge is drawn above each unit.
    // Require contrast on both edges and a dark interior. Elevated tiles
    // shift the badge upwards even though the drag target stays unchanged.
    internal static int BoardBadge(byte[] bgr,int x,int y,int offset)
    {
        int cx=(int)Math.Round(640+(x-2.5)*new[]{65.6,67.6,69.6,72.2}[y])-32+offset;
        int cy=new[]{104,156,213,273}[y];
        int best=0;
        int Bright(int col,int row)
        {
            int p=(1280*row+col)*3;
            return Math.Max(bgr[p],Math.Max(bgr[p+1],bgr[p+2]));
        }
        for(int c=cy-22;c<=cy+5;c++)
        {
            int top=0,bottom=0,dark=0;
            for(int i=cx-8;i<=cx+8;i++)
            {
                top+=3*Math.Max(Bright(i,c-14),Bright(i,c-13))
                      -Bright(i,c-11)-Bright(i,c-10)-Bright(i,c-9);
                bottom+=3*Math.Max(Bright(i,c+12),Math.Max(Bright(i,c+13),Bright(i,c+14)))
                      -Bright(i,c+8)-Bright(i,c+9)-Bright(i,c+10);
                for(int v=c-10;v<=c+10;v++)if(Bright(i,v)<90)dark++;
            }
            best=Math.Max(best,Math.Min(top,bottom)/51+80*dark/357);
        }
        return best;
    }
    static int Badge(byte[] bgr,Place at,int offset)=>BoardBadge(bgr,at.X,at.Y,offset);
    void Merge(Unit[] pair,Unit kept,bool clear)
    {
        foreach(var p in pair)Forget(p);
        Unit upgraded=kept with {Elite=true};
        foreach(var p in pair.Where(p=>p.Id!=kept.Id))
            upgraded.Items.AddRange(p.Items.Take(Math.Max(0,EquipmentLimit-upgraded.Items.Count)));
        (kept.At==null?bench:board).Add(upgraded);
        merged=upgraded;
        if(clear && upgraded.At!=null)trusted.Add(upgraded.Id);
        if(!clear)uncertain.Add(upgraded.Id);
        log($"确认精锐升级，{kept.Name}"+(clear?"。":"，保留一名，落点待复核。"));
    }
    void UpdateCounters(byte[] frame,int hp,bool first)
    {
        if(first || activeLayers.Count==0 && turn==2 || pending!=null || worn!=null || missedCounters>0 && turn<=3)
        {
            if(first && round==1)layers.Clear();
            ReadCounters(frame);
        }
        if(raising>0)
        {
            if(level>raising){confirmed++;itemColumn=-1;}
            else log("升级未确认，沿用画面等级。");
            raising=0;
        }
        if(freezePending)
        {
            froze=Text("LockText").Contains("解冻") || Text("LockText").Contains("取消");
            if(froze)confirmed++;
            freezePending=false;
        }
        if(hp>0)previousHp=hp;
    }
    JObject ShopEntry(Stock s,bool free)
    {
        JObject value=new(){["idx"]=s.Index,["kind"]=s.IsGear?"equipment":"operator",["name"]=s.Name};
        // The bridge computes the displayed price from base price plus effects.
        if(!free && ai.VisionDiscount.Contains(s.Name) && ai.Prices.TryGetValue(s.Name,out int price))
        {
            var n=activeLayers.GetValueOrDefault("远见");
            if(n>=80)value["price"]=Math.Max(0,price-(n>=150?2:1));
        }
        return value;
    }
    void AddContext(JObject q,HashSet<int> hand,HashSet<int> gear,int[][] tiles)
    {
        q["layers"]=JObject.FromObject(layers.Where(p=>p.Value>0).ToDictionary());
        q["tiles"]=new JArray(tiles.Select(t=>new JArray(t[0],t[1],t[2]==1)));
        q["unknown_bench"]=new JArray(hand.Except(bench.Select(u=>u.Slot)).Order());
        q["unknown_bag"]=new JArray(gear.Except(bag.Where(u=>!unconfirmedGear.Contains(u.Id)).Select(u=>u.Slot)).Order());
        q["buys"]=buys;q["sells"]=sells;q["refreshes"]=refreshes;q["steps"]=confirmed;
        q["fielded"]=new JArray(fielded.Order());q["benched"]=new JArray(benched.Order());
        q["froze"]=froze;WriteLinks(q,links);
        if(round!=15 && ai.Bosses.TryGetValue(plan!.Boss,out string? boss))q["boss"]=boss;
    }
    string? RemovePiece(JObject row,string kind,HashSet<int> occupied,int gold,int remaining,bool full,byte[] frame)
    {
        var unit=board.Concat(bench).SingleOrDefault(p=>p.Id==row.Value<int?>("uid"));
        string? Refuse(string reason){refused.Add(kind+" "+row.Value<int?>("uid")+" "+reason);return null;}
        if(unit==null || uncertain.Contains(unit.Id) || block.Contains(kind+unit.Id))return Refuse("身份存疑或已暂停");
        if(recoveredUids.Contains(unit.Id))return Refuse("重建身份，装备未知");
        if(unit.At!=null && (unsure || grid!=null && !grid.Has(Address(unit.At))))return Refuse("局面待复核");
        if(kind=="sell" && unit.Items.Count>0)
        {
            // A full bag blocks purchases, not sales. The game can return
            // equipment to an overflow position. Invalidate IDs and wait
            // for stable badges in SaleConfirmed/WaitForReturns before reuse.
            var occupiedGear=GearSlots(frame,handOffset);
            if(!occupiedGear.SetEquals(lastGear))return Refuse("装备位正在变化");
            if(!CanReturnGear(unit.Items.Count,occupiedGear))
                log($"出售 {unit.Name} 后装备可能溢出，等待回执并重新核对。");
        }
        string action;
        if(unit.At is {} at)
        {
            if(board.Count<=1 || board.Count+remaining!=capacity)return Refuse("人数保护");
            int slot=Enumerable.Range(0,10).LastOrDefault(i=>!occupied.Contains(i),-1);
            if(kind=="bench" && (full || slot<0))return Refuse("整备区满");
            if(Badge(frame,at,handOffset)<145 || shield.Contains(unit.Id))
            {
                // Recall targets a concrete cell. Confirm the name at that cell
                // even when a second copy has different gear. A sale cannot be
                // undone, so name alone is insufficient for divergent copies.
                if(kind=="sell" && board.Any(u=>u.Id!=unit.Id && u.Name==unit.Name &&
                   (u.Elite!=unit.Elite || !u.Items.SequenceEqual(unit.Items))))return Refuse("场上同名副本属性不同");
                if(!Verified(unit))return ProbeCell(unit,at)??Refuse("原格未核名");
            }
            action=kind=="bench"?$"Recall{at.X}{at.Y}{slot}":$"Retire{at.X}{at.Y}";
        }
        else
        {
            if(kind!="sell" || !occupied.Contains(unit.Slot))return null;
            action="Sell"+unit.Slot;
        }
        pending=new(kind+unit.Id,gold,remaining,occupied,null,unit);
        log($"AlphaArk 建议{(kind=="bench"?"撤回":"出售")} {unit.Name}，{action}。");
        return PointTask(action);
    }
}
