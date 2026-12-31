using Newtonsoft.Json.Linq;

namespace ProtocolRank;

internal sealed partial class MaaPlayer
{
    internal sealed record Place(int X,int Y,string Dir);
    sealed record Unit(int Id,string Name,int Slot,bool Elite=false,Place? At=null)
    {
        internal List<Attachment> Items {get;}=[];
        internal JObject Json()
        {
            var obj=new JObject{["uid"]=Id,["name"]=Name,["items"]=new JArray(Items.Select(n=>new JObject{["name"]=n.Name,["elite"]=n.Elite})),["elite"]=Elite};
            if(At==null)obj["slot"]=Slot;
            else {obj["cell"]=new JArray(At.X,At.Y);obj["dir"]=At.Dir;}
            return obj;
        }
    }
    sealed record Stock(int Index,int Column,string Name,int Price,bool IsGear);
    sealed record ActionReceipt(string Key,int Gold,int Remaining,HashSet<int> Before,Stock? Card=null,Unit? Piece=null,Place? Cell=null);
    ActionReceipt? pending,tokenReceipt;
    int receiptRetries;
    int inspecting=-1;
    int inspectingUnit=-1,capacity=8;
    sealed record PromoCheck(int Id,int Slot,string Name,string Cards);
    PromoCheck? promoProbe,promoVerified;
    internal JObject? PromotionPreview {get;private set;}
    int handOffset;
    string PointTask(string name)=>handOffset==40?name+"_Right":name;
    string? rolled;
    int missedRolls;
    (Unit Gear,Unit Owner)? worn;
    HashSet<int> lastGear=[];
    Unit? merged;
    readonly Dictionary<int,int> priorBadge=[];
    readonly Dictionary<int,int> summons=[];
    byte[] landingBefore=[];
    byte[] reserveBefore=[];
    static byte[] ReserveSample(byte[] frame,int slot,int offset)
    {
        int left=170+81*slot+offset;
        byte[] pixels=new byte[46*75*3];
        for(int r=0;r<75;r++)
            Buffer.BlockCopy(frame,3*((412+r)*1280+left),pixels,r*138,138);
        return pixels;
    }
    internal static bool Replaced(byte[] before,byte[] after,int slot,int offset)
        =>Difference(ReserveSample(before,slot,offset),ReserveSample(after,slot,offset))>=40;
    int landingScore;
    internal static bool TokenArrival(byte[] previous,byte[] current,int x,int y,int offset)
    {
        var cell=new Place(x,y,"");
        return NewOccupant(Sample(previous,cell,offset),Badge(previous,cell,offset),current,cell,offset);
    }
    static bool NewOccupant(byte[] sample,int before,byte[] current,Place cell,int offset)
        =>before<140 && (Badge(current,cell,offset)>=145 || cell.Y==0) &&
          Difference(sample,Sample(current,cell,offset))>=30;
    readonly Dictionary<int,Unit> returned=[];
    // The five item slots have their own tier badges, above the bench.
    // A badge is a hint to inspect the name, never authority to equip.
    internal static HashSet<int> GearSlots(byte[] frame,int offset)
    {
        int[] centers=[497,573,650,727,803];
        HashSet<int> result=[];
        for(int i=0;i<centers.Length;i++)
        {
            int dark=0,rim=0;
            int cx=centers[i]+offset;
            for(int y=314;y<336;y++)
            for(int x=cx-11;x<cx+11;x++)
            {
                int p=(y*1280+x)*3;
                if(Math.Max(frame[p],Math.Max(frame[p+1],frame[p+2]))<85)dark++;
            }
            if(dark<215)continue;
            // The top and bottom edges of a badge are lit even if the
            // portrait behind it is dark. Ignore shadows from fielded units.
            for(int x=cx-7;x<=cx+7;x++)
            foreach(int y in new[]{311,338})
            {
                int p=(y*1280+x)*3;
                if(Math.Max(frame[p],Math.Max(frame[p+1],frame[p+2]))>=140)rim++;
            }
            int Bright(int x,int y)
            {
                int p=(y*1280+x)*3;
                return Math.Max(frame[p],Math.Max(frame[p+1],frame[p+2]));
            }
            bool Side(int start)
            {
                for(int x=cx+start;x<cx+start+8;x++)
                {
                    int lit=0;
                    for(int y=318;y<332;y++)if(Bright(x,y)>=140)lit++;
                    if(lit>=12)return true;
                }
                return false;
            }
            // Thin rims over dark scenery can fall below the normal threshold.
            // Require both edges, the dark inset on each side and a vertical edge.
            bool Edge(int outer,int inner)
            {
                int light=0,shadow=0;
                for(int x=cx-7;x<=cx+7;x++)
                {
                    if(Bright(x,outer)>=126)light++;
                    if(Bright(x,inner)<110)shadow++;
                }
                return light>=13 && shadow>=11;
            }
            if(rim<21 && (dark<290 || !Edge(311,313) || !Edge(338,336) ||
                !(Side(-20) || Side(5))))continue;
            // Wide numerals cover much of the dark centre.
            if(dark<290 && (rim<25 || !Side(-20) || !Side(5)))continue;
            result.Add(i);
        }
        return result;
    }
    readonly List<Unit> board=[],bench=[],bag=[];
    readonly HashSet<string> block=[];
    internal static HashSet<int> Occupied(byte[] bgr,int offset)
    {
        HashSet<int> result=[];
        // The dark square behind the Roman numeral is independent of the operator's appearance.
        for(int i=0;i<10;i++)
        {
            int n=0;
            for(int y=385;y<409;y++)
            for(int x=154+81*i+offset;x<176+81*i+offset;x++)
            {
                int k=(1280*y+x)*3;
                if(Math.Max(Math.Max(bgr[k],bgr[k+1]),bgr[k+2])<85)n++;
            }
            if(n<285)continue;
            // Dark scenery alone is not a slot. Require the two bright,
            // horizontal edges of the tier badge at its fixed height.
            int rim=0;
            for(int x=157+81*i+offset;x<173+81*i+offset;x++)
            for(int y=383;y<=410;y+=27)
            {
                int k=(1280*y+x)*3;
                if(Math.Max(Math.Max(bgr[k],bgr[k+1]),bgr[k+2])>108)rim++;
            }
            if(rim>=22)result.Add(i);
        }
        return result;
    }
    internal static int HandOffset(byte[] frame)
    {
        int normal=Occupied(frame,0).Count,right=Occupied(frame,40).Count;
        if(normal==right)
            return GearSlots(frame,40).Count>GearSlots(frame,0).Count ? 40 : 0;
        return right>normal ? 40 : 0;
    }
    bool filledThisRound;
    int lastCostLevel, lastCostRound, lastCost=-1;
    readonly HashSet<(int item,int target)> rejectedPairs=[];
    internal JObject? DecisionContext { get; set; }
    int UpgradeCost(int raw)
    {
        // The level I panel starts at 5 and discounts by one per wave.
        // Keep zero distinct from an unreadable number (999 on the wire).
        if(level>=6)return -1;
        if(raw is >=0 and <=20){
            lastCostLevel=level;lastCostRound=round;lastCost=raw;
            return raw;
        }
        if(level==lastCostLevel && round==lastCostRound)return lastCost;
        if(level==1 && round is >=1 and <=6)return 6-round;
        return -1;
    }
    void ReadLevel(byte[] frame)
    {
        for(int i=0;i<3;i++)
        {
            int value=Text("Lv"+i).Normalize(System.Text.NormalizationForm.FormKC) switch {
                "1" or "I" or "ı" or "l"=>1,"II" or "ll"=>2,"III"=>3,"IV"=>4,"V"=>5,"VI"=>6,_=>0};
            // In the lit upgrade panel, OCR often loses the first stroke of IV.
            // Confirm the vertical strokes in the MaaCore frame before advancing.
            int center=63+162*i;
            int Strokes(int left,int right)
            {
                int count=0;
                for(int x=center+left;x<center+right;x++)
                {
                    int bright=0;
                    for(int y=586;y<624;y++)
                    {
                        int k=(1280*y+x)*3;
                        if(Math.Max(frame[k],frame[k+1])>140)bright++;
                    }
                    if(bright>26)count++;
                }
                return count;
            }
            if(i==0 && value==5 && Strokes(-25,-14) is >=5 and <=10)value=4;
            if(i==1 && (value is 2 or 3 || Text("Label1").Equals("LEVEL",StringComparison.OrdinalIgnoreCase)))
            {
                int lines=Strokes(-23,23);
                if(lines is >=13 and <=18)value=2;
                if(lines is >=20 and <=27)value=3;
            }
            if(i==0 && Text("Label0").Equals("LEVEL",StringComparison.OrdinalIgnoreCase))
            {
                if(Strokes(-25,-14) is >=5 and <=10)value=4;
                else if(level<4)value=4;
            }
            if(value>=level && (value==1?2:value<=3?1:0)==i)level=value;
        }
    }
    internal static bool FreePrice(byte[] frame,int column)
    {
        // Free offers have a hollow cyan 0. A discounted positive price
        // or an empty shop slot is insufficient evidence on its own.
        int cx=203+162*column,lit=0,middle=0;
        for(int y=524;y<542;y++)
        for(int x=cx-8;x<cx+8;x++)
        {
            int p=(1280*y+x)*3;
            if(frame[p+1]<=148 || frame[p]-frame[p+2]<=65)continue;
            lit++;
            if(Math.Abs(cx-x)<3 && Math.Abs(533-y)<3)middle++;
        }
        return lit is >=42 and <=100 && middle<4;
    }
    int copyReads;
    // A consumed item may grant the third copy without any shop purchase.
    // Identify the survivor before Reconcile discards missing reserve slots.
    bool CheckCopyGrant(byte[] frame,int remaining,HashSet<int> hand,HashSet<int> gear)
    {
        if(worn is not {} used || used.Gear.Name is not ("拟态物质" or "紧急调度券" or "简易通讯机") ||
            gear.Contains(used.Gear.Slot) || !scanner.Ready)return false;
        bool targeted=used.Gear.Name=="拟态物质" && board.Concat(bench)
            .Count(p=>!p.Elite && p.Name==used.Owner.Name)==2;
        var groups=board.Concat(bench).Where(p=>!p.Elite && (!targeted || p.Name==used.Owner.Name))
            .GroupBy(p=>p.Name).Where(g=>g.Count()==2).ToArray();
        if(groups.Length==0)return false;
        var view=scanner.Measure(frame,handOffset,capacity-remaining);
        bool Seen(Unit p)=>p.At==null?hand.Contains(p.Slot):view.Has(Address(p.At));
        if(view.Reliable && view.Count+remaining==capacity)
        {
            var choices=groups.Where(g=>g.Count(Seen)==1).ToArray();
            if(choices.Length==1)
            {
                var pair=choices[0].ToArray();
                var kept=pair.Single(Seen);
                var gone=pair.Single(p=>!Seen(p));
                // Apart from the consumed copy every board cell must be unchanged.
                if(board.Count-(gone.At==null?0:1)==view.Count &&
                   board.Where(p=>p!=gone).All(Seen) && (gone.At==null ||
                   view.Cells.Any(c=>c.Key==Address(gone.At) && c.Score<380)))
                {
                    Merge(pair,kept,true);
                    Repaired($"{used.Gear.Name}触发合成，已核对 {kept.Name} 的精锐状态和剩余格位。");
                    return false;
                }
            }
        }
        // No copy is guaranteed by the two random consumables. Give a
        // known pair time to sync, but never drop a unit on guesswork.
        return targeted && ++copyReads<=2;
    }
    void Reconcile(List<Stock> store,HashSet<int> occupied,int gold,int remaining,byte[] frame,bool promotion)
    {
        var last=pending;
        pending=null;
        if(last?.Card is {} card)
        {
            bool gone=!store.Any(s=>s.Column==card.Column && s.Name==card.Name && s.Price==card.Price);
            var gained=occupied.Except(last.Before).ToArray();
            // Two consecutive offers can display the same free card at the
            // same index. A single arrival still confirms receipt.
            // A merge can consume both deployed copies and immediately offer
            // the same card again. Reject a stale shop unless a slot was freed
            // and exactly one previously visible matching piece disappeared.
            bool mergedOnBoard=!gone && card.Price==0 && !card.IsGear && gained.Length==0 &&
                remaining==last.Remaining+1 && board.Count+last.Remaining==capacity &&
                priorBadge.Count==2 && board.Count(p=>priorBadge.GetValueOrDefault(p.Id)>=145 &&
                    Badge(frame,p.At!,handOffset)<115)==1;
            if((gone || mergedOnBoard || card.Price==0 && gained.Length==1 && !card.IsGear) &&
                (card.Price==0 || gold==last.Gold-card.Price))
            {
                confirmed++;
                if(card.Price>0)buys++;
                if(card.IsGear){PrepareGearReceipt(card.Name);log("装备已购买，等待核对名称和进阶状态。");}
                else if(gained.Length==1)
                {
                    bench.RemoveAll(u=>u.Slot==gained[0]);
                    bench.Add(new Unit(serial++,card.Name,gained[0]));
                    log($"确认获得 {card.Name}，整备位 {gained[0]+1}。");
                }
                else
                {
                    var pairs=board.Concat(bench).Where(u=>!u.Elite && u.Name==card.Name).ToArray();
                    if(pairs.Length==2 && pairs.Count(u=>u.At!=null || occupied.Contains(u.Slot))==1)
                    {
                        var kept=pairs.Single(u=>u.At!=null || occupied.Contains(u.Slot));
                        Merge(pairs,kept,true);
                    }
                    else if(pairs.Length==2 && pairs.All(u=>u.At!=null) && remaining==last.Remaining+1)
                    {
                        var a=Badge(frame,pairs[0].At!,handOffset);
                        var b=Badge(frame,pairs[1].At!,handOffset);
                        bool leftGone=priorBadge.GetValueOrDefault(pairs[0].Id)>=145 && a<115;
                        bool rightGone=priorBadge.GetValueOrDefault(pairs[1].Id)>=145 && b<115;
                        int kept=leftGone!=rightGone ? (leftGone?1:0) : a>=b?0:1;
                        bool clear=leftGone!=rightGone;
                        Merge(pairs,pairs[kept],clear);
                        if(!clear)alternate[pairs[kept].Id]=pairs[1-kept].At!;
                    }
                    else log("卡位已变更，未确认整备位置，暂不操作该干员。");
                }
            }
            else {block.Add(last.Key);log("未确认购买收据，本轮跳过该卡位。");}
        }
        if(last is {Piece:{} sold,Cell:null})
        {
            var arrivals=occupied.Except(last.Before).ToArray();
            bool replaced=sold.At==null && gold>last.Gold && occupied.Contains(sold.Slot) &&
                Difference(reserveBefore,ReserveSample(frame,sold.Slot,handOffset))>=40;
            if(last.Key.StartsWith("bench") && sold.At!=null && arrivals.Length==1 && remaining==last.Remaining+1)
            {
                Forget(sold);
                bench.Add(sold with {Slot=arrivals[0],At=null});
                benched.Add(sold.Id);confirmed++;
                log($"已确认撤回 {sold.Name}，整备位 {arrivals[0]+1}。");
            }
            else if(last.Key.StartsWith("sell") && gold>last.Gold &&
                    (sold.At==null ? !occupied.Contains(sold.Slot) || replaced : remaining==last.Remaining+1 || Vacated(frame,sold.At)))
            {
                SaleConfirmed(sold);
                if(replaced)
                {
                    block.Remove("detail"+sold.Slot);
                    log("售出后整备位已被补入，等待重新核对。");
                }
                log("已确认出售 "+sold.Name);
            }
            else
            {
                block.Add(last.Key);
                if(sold.At!=null)
                {
                    uncertain.Add(sold.Id);
                    if(last.Key.StartsWith("sell") && gold>last.Gold && remaining==last.Remaining && Verified(sold))
                        delayedSale=(sold,last.Remaining,handOffset,turn+3);
                }
                log("未确认撤回或出售，暂停操作该干员。");
            }
        }
        if(last is {Piece:{} p,Cell:{} cell})
        {
            if(p.At!=null)ConfirmPosition(frame,p,cell,remaining==last.Remaining);
            else if(remaining==last.Remaining-1 &&
                    (!occupied.Contains(p.Slot) || ai.Summoners.Contains(p.Name) &&
                       NewOccupant(landingBefore,landingScore,frame,cell,handOffset)))
            {
                Forget(p);fielded.Add(p.Id);confirmed++;
                board.Add(p with {At=cell});
                enteredCell=p.Id;
                if(reader!=null)CheckLanding(p,cell,frame);
                if(!uncertain.Contains(p.Id))trusted.Add(p.Id);
                if(ai.Summoners.Contains(p.Name))
                {
                    foreach(int slot in occupied.Where(i=>i==p.Slot || !last.Before.Contains(i)))
                    {
                        summons[slot]=p.Id;
                        log($"保留 {p.Name} 的召唤物占位，整备位 {slot+1}。");
                    }
                }
                log($"已核对上场人数与整备位，{p.Name}。");
            }
            else
            {
                if(p.At==null && occupied.Contains(p.Slot) && ai.Summoners.Contains(p.Name) &&
                    remaining==last.Remaining-1 && board.Count+last.Remaining==capacity &&
                    board.All(u=>!Same(u.At!,cell)))
                    tokenReceipt=last;
                if(reader!=null && p.At==null && remaining==last.Remaining && occupied.SetEquals(last.Before) &&
                    occupied.Contains(p.Slot) && board.Count+remaining==capacity)
                    FindExchange(frame,p,cell);
                block.Add(last.Key);log("未确认落格，暂停重复部署该干员。");
            }
        }
        if(tokenReceipt?.Piece is {} waiting && !occupied.Contains(waiting.Slot))tokenReceipt=null;
        // A promotion can animate a merge or an automatic gift underneath
        // the shop. Process receipts first. Do not discard confirmed owners
        // or grant identities to transient silhouettes on this overlay.
        if(promotion)
        {
            occupied.Clear();
            occupied.UnionWith(bench.Select(u=>u.Slot));
            occupied.UnionWith(summons.Keys);
            return;
        }
        foreach(var u in bench.Where(u=>!occupied.Contains(u.Slot)).ToArray())Forget(u);
        foreach(var (slot,uid) in summons.ToArray())
            if(!occupied.Contains(slot) || board.All(u=>u.Id!=uid) || bench.Any(u=>u.Slot==slot))summons.Remove(slot);
    }
    string Choose(byte[] frame)
    {
        if(plan is { Map.Length:0 } && board.Count==0 && Number("Round",15)==1 &&
           Number("Slots",12)==capacity && ShopReader.EmptyMap(frame) is {Length:>0} recovered)
        {
            plan=plan with {Map=recovered};
            log($"小地图未确认，已由首回合空棋盘复核为 {recovered}。");
        }
        if(plan==null || !ai.Tiles.TryGetValue(plan.Map,out var tiles))
        {
            log("无法确认地图的部署范围。");return "";
        }
        int r=Number("Round",15),gold=Number("Gold"),remaining=Number("Slots",12),hp=Number("Life",99);
        if(reader!=null)remaining=ResolveSlots(frame,remaining);
        if(Text("Round").Contains('?') && round>=14)r=15;
        if(r<1 || r<round || gold<0 || remaining<0)
        {
            log($"本帧未能确认休整数据，回合 {r}，资金 {gold}，空位 {remaining}。");
            return Limit("重读"+round,6)?"Look":"";
        }
        retries.Remove("重读"+round);
        bool first=r!=round;
        if(first)
        {
            if(round>0)ResolveProjections();
            ResetTurn();
            round=r; turn=0; block.Clear();pending=null;rolled=null;missedRolls=0;
            log($"休整回合 {r}，生命 {hp}，资金 {gold}，空位 {remaining}。");
        }
        if(++turn>96 || ++steps>1050)return "";
        ReadLevel(frame);
        UpdateCounters(frame,hp,first);
        int col=level==1?2:level<=3?1:0;
        int up=UpgradeCost(Number("Up"+col)),roll=Number("Roll",2);
        var freeText=Text("FreeRoll").ToUpperInvariant().Replace('×','X').Replace(" ","");
        if(freeText.StartsWith("CFREEX"))freeText=freeText[1..];
        int freeRolls=freeText.StartsWith("FREEX") && int.TryParse(freeText[5..],out var uses) && uses is >0 and <10?uses:0;
        if(freeRolls>0)roll=0;
        handOffset=Camera(frame);
        var occupied=Occupied(frame,handOffset);
        // A sliding shop briefly moves both rows of badges down. A missing
        // badge here cannot confirm a sale, a deployment or a gear transfer.
        bool moving=reader?.ShopMoving==true;
        if(moving)
        {
            if(pending!=null || worn!=null || returnCheck!=null)return "Look";
            occupied.UnionWith(bench.Select(u=>u.Slot));
            occupied.UnionWith(summons.Keys);
        }
        // A board sale sometimes leaves the old count on screen until
        // another action changes the shop. Confirm both independent signals.
        if(pending is {Piece.At:{} origin,Cell:null} soldPiece && soldPiece.Key.StartsWith("sell") &&
           gold>soldPiece.Gold && remaining==soldPiece.Remaining &&
           Vacated(frame,origin) && board.Count+soldPiece.Remaining==capacity)
        {
            laggingSlots=remaining;
            remaining++;
            log("出售收入与原格空置已确认，空位显示尚未刷新。");
        }
        else if(remaining==laggingSlots && board.Count+remaining==capacity-1 && pending?.Piece==null)
            remaining++;
        else laggingSlots=-1;
        effectiveSlots=remaining;
        RevisitSale(frame,remaining);
        // Money, reserve and deployment count can update in different frames.
        // A read-only retry must precede the next rank request.
        if(pending is {} prev && receiptRetries<2 &&
           (prev.Piece is {At:not null} && prev.Cell==null && remaining!=prev.Remaining+1 ||
            prev.Piece is {At:null} && prev.Cell!=null && remaining!=prev.Remaining-1 ||
            prev.Card is {IsGear:false} bought && !occupied.Except(prev.Before).Any() &&
              (board.Count(u=>u.Name==bought.Name && !u.Elite)==2 && remaining!=prev.Remaining+1 ||
               board.Concat(bench).Count(u=>u.Name==bought.Name && !u.Elite)<2)))
        {
            receiptRetries++;
            log("等待整备位与场上人数同步。");
            return "Look";
        }
        receiptRetries=0;
        var store=new List<Stock>();
        missingCards.Clear();
        // Two or three free choices can all have single-glyph names.
        // Identify the banner before attempting the narrower name crops.
        bool offer=Enumerable.Range(0,6).Count(i=>FreePrice(frame,i) &&
            (Text("Name"+i)!="" || Number("Cost"+i,10)==0))>=2;
        for(int i=0;i<6;i++)
        {
            int price=Number("Cost"+i,10);
            if(offer && FreePrice(frame,i))price=0;
            if(price<0 || !offer && i<col)continue;
            string name=CardName(frame,i,Text("Name"+i),price,offer);
            if(name.Length==0){missingCards.Add(i);continue;}
            bool gear=ai.Gear.Contains(name);
            if(!gear && !ai.Names.Contains(name))continue;
            store.Add(new Stock(0,i,name,price,gear));
        }
        bool free=store.Count>0 && store.All(s=>s.Price==0);
        int width=free ? store.Count : 6-col;
        if(!free)
        {
            var observed=store.Where(s=>s.IsGear && s.Column>=col).ToArray();
            if(observed.Length==1)itemColumn=observed[0].Column;
            if(itemColumn<col)itemColumn=col;
            store.RemoveAll(s=>s.Column<col || s.IsGear!=(s.Column==itemColumn));
        }
        store=store.Select((s,i)=>s with {Index=free?i:s.IsGear?width-1:s.Column-col-(s.Column>itemColumn?1:0)}).ToList();
        merged=null;
        var gearSlots=GearSlots(frame,handOffset);
        if(moving)gearSlots.UnionWith(bag.Select(g=>g.Slot));
        if(WaitForReturns(gearSlots))return "Look";
        if(worn is {} waitingGear && gearSlots.Contains(waitingGear.Gear.Slot) && ++gearReads<=2)return "Look";
        if(CheckCopyGrant(frame,remaining,occupied,gearSlots))return "Look";
        copyReads=0;
        Reconcile(store,occupied,gold,remaining,frame,free);
        if(WaitForReturns(gearSlots))return "Look";
        bool full=occupied.Count>=10 || Text("FullText").Contains("干员已满") ||
            Text("FullText").Contains("整备区已达上限");
        string fingerprint=string.Join("|",store.Select(s=>$"{s.Column}={s.Name}"));
        if(rolled!=null)
        {
            missedRolls=rolled==fingerprint ? missedRolls+1 : 0;
            rolled=null;
            if(missedRolls==0)
            {
                refreshes++;confirmed++;
                block.RemoveWhere(k=>k.StartsWith("Buy"));
            }
            if(missedRolls>=2)log("连续两次未确认商品变化，本回合暂停刷新。");
        }
        foreach(int gone in lastGear.Except(gearSlots))returned.Remove(gone);
        if(merged is { Items.Count:>0 })
            foreach(int slot in gearSlots.Except(lastGear))
            {
                returned[slot]=merged;
                block.Remove("inspect"+slot);
            }
        lastGear=gearSlots;
        if(worn is {} used)
        {
            if(!gearSlots.Contains(used.Gear.Slot))
            {
                // A failed gear purchase may become possible after a confirmed use.
                foreach(var gear in store.Where(s=>s.IsGear))block.Remove("Buy"+gear.Column);
                block.Remove("inspect"+used.Gear.Slot);
                rejectedPairs.RemoveWhere(p=>p.item==used.Gear.Id);
                confirmed++;
                FinishGear(used.Gear,used.Owner,remaining,frame);
                log($"装备位已清空，{used.Gear.Name} → {used.Owner.Name}。");
            }
            else
            {
                rejectedPairs.Add((used.Gear.Id,used.Owner.Id));
                block.Remove("equip"+used.Gear.Id);
                log("装备位连续未清空，本轮跳过该装备与目标的配对。");
            }
            gearReads=0;
            worn=null;
        }
        bag.RemoveAll(g=>!gearSlots.Contains(g.Slot));
        if(reader!=null)
        {
            SampleBoard(frame,tiles,remaining);
            if(exchange!=null && ReviewExchange(remaining,occupied) is {} task)return task;
            if(!free && ReviewBoard(frame,remaining) is {} review)return review;
            if(returnCheck!=null)return "Look";
            if(!free && grid!=null && (unsure || board.Count+remaining!=capacity) && delayedSale==null)
                return ReadyGuard(remaining);
        }
        if(!free && turn<=25)
        {
            foreach(int i in occupied.Except(bench.Select(u=>u.Slot)))
            {
                if(summons.ContainsKey(i) || !block.Add("detail"+i))continue;
                inspectingUnit=i;
                return PointTask("InspectUnit"+i);
            }
        }
        if(!free && board.Count+bench.Count>0)
        {
            foreach(int i in gearSlots)
            {
                if(bag.Any(g=>g.Slot==i) || !block.Add("inspect"+i))continue;
                inspecting=i;
                return PointTask("InspectGear"+i);
            }
        }
        if(round==1 && remaining>=8 && board.Count==0 && bench.Count==0 && gold==0 && !free)return "";
        if(store.Count==0 && gold>0 && turn==1)return "Look";
        state=new JObject {
            ["round"]=r,["level"]=level,["band"]=band,["map"]=plan.Map,["money"]=gold,
            ["hp"]=previousHp>0?previousHp:1,["upgrade"]=up>=0?up:999,["cap"]=capacity,
            ["free"]=Math.Max(freeRolls,roll==0?1:0),["frozen"]=Text("LockText").Contains("解冻") || Text("LockText").Contains("取消"),["seed"]=1009*r+confirmed,
            ["bans"]=new JArray(plan.Banned.Split(',',StringSplitOptions.RemoveEmptyEntries)),
            ["width"]=width,["promo"]=free,
            ["board"]=new JArray(board.Select(u=>u.Json())),
            ["bench"]=new JArray(bench.Select(u=>u.Json())),
            ["bag"]=new JArray(bag.Where(u=>!unconfirmedGear.Contains(u.Id)).Select(u=>u.Json())),
            ["shop"]=new JArray(store.Select(s=>ShopEntry(s,free)))
        };
        if(board.Count>capacity){log("场上人数与部署上限冲突，停止。");return "";}
        AddContext(state,occupied,gearSlots,tiles);
        if(planned && !free)return Finish(frame,tiles,remaining,gold,occupied);
        bool occupiedWarning=full || Text("FullText").Contains("无法放置的单位") ||
            Text("FullText").Contains("整备区已满") || Text("FullText").Contains("无法从调度中心购买");
        string? RejectCandidate(JObject candidate)
        {
            if(BetaPolicy.Receipt(state,candidate,DecisionContext) is {} receipt)return receipt;
            if(BetaPolicy.Reject(state,candidate,remaining,occupiedWarning || DecisionContext?.Value<bool>("full")==true,
                blocked:k=>(k=="refresh" && missedRolls>=2) || DecisionContext?["blocked"]?.Values<string>().Contains(k)==true,
                refreshCost:roll<0?null:roll) is {} reason)return reason;
            switch((string?)candidate["kind"])
            {
                case "buy":case "offer":
                    var option=store.SingleOrDefault(c=>c.Index==(int?)candidate["idx"]);
                    if(option==null || block.Contains("Buy"+option.Column))return "购买未确认";
                    break;
                case "equip":
                    if(rejectedPairs.Contains((candidate.Value<int>("item"),candidate.Value<int>("target"))) ||
                       block.Contains("gearFull"+(int?)candidate["target"]) ||
                       block.Contains("equip"+(int?)candidate["item"]))return "上次装备未确认";
                    break;
            }
            return null;
        }
        // A failed purchase may expose a link behind the blocked card. Rerank
        // with the link applied before evaluating the next physical action.
        var reply=RankWithLinks(ai,state,links,log,row=>RejectCandidate(row)==null);
        confirmed=state.Value<int>("steps");
        if(reply.Value<string>("phase")!=(free?"offer":"econ") || reply["ranked"] is not JArray ranked)return "";
        // Never trade away another operator merely because the shop polling
        // budget was exhausted. Leave room for receipts, inspection and layout.
        if(!free && turn>=76 && board.Count>0)
        {
            log("本回合达到操作上限，保留当前阵容并核对站位。");
            return Finish(frame,tiles,remaining,gold,occupied);
        }
        bool allowFill=!filledThisRound && !unsure && uncertain.Count==0 &&
            DecisionContext?.Value<bool>("filled")!=true && DecisionContext?.Value<bool>("unknownBoard")!=true;
        var ordered=BetaPolicy.Ordered(ranked,state,remaining,ai.HighTier,RejectCandidate,allowFill);
        bool filling=allowFill && ranked.OfType<JObject>().FirstOrDefault(c=>RejectCandidate(c)==null)?.Value<string>("kind")=="end";
        foreach(var row in ordered)
        {
            var kind=row.Value<string>("kind");
            if(selected!=null)skipped.Add(selected);
            rankIndex=ranked.IndexOf(row)+1;selected=kind;
            if(RejectCandidate(row) is {} why){refused.Add(kind+" "+why);continue;}
            switch(kind)
            {
                case "buy":case "offer":
                    var card=store.SingleOrDefault(s=>s.Index==row.Value<int?>("idx"));
                    if(card==null || gold<card.Price || !free && card.Price!=row.Value<int?>("price") ||
                       !free && card.IsGear && gearSlots.Count>=5 ||
                       !free && !card.IsGear && full) {refused.Add(kind+" 卡位价格或容量未确认");continue;}
                    string key="Buy"+card.Column;
                    if(block.Contains(key)){refused.Add(kind+" 购买未确认");continue;}
                    priorBadge.Clear();
                    foreach(var u in board.Where(u=>u.Name==card.Name && !u.Elite))
                        priorBadge[u.Id]=Badge(frame,u.At!,handOffset);
                    pending=new(key,gold,remaining,occupied,card);
                    log($"AlphaArk 建议{(free?"领取":"购买")} {card.Name}，第 {card.Column+1} 栏，{card.Price} 金。");
                    return key;
                case "equip":
                    if(WouldReplace(row,frame))continue;
                    var use=Wear(row.Value<int?>("item"),row.Value<int?>("target"),gearSlots,occupied);
                    if(use!=null)return use;
                    continue;
                case "field" when remaining>0 && board.Count<capacity:
                    var piece=bench.SingleOrDefault(u=>u.Id==row.Value<int?>("uid"));
                    if(piece==null || uncertain.Contains(piece.Id) || block.Contains("field"+piece.Id) || !occupied.Contains(piece.Slot)){refused.Add("field 整备位未确认");continue;}
                    var target=Layout(piece,tiles);
                    if(target==null){refused.Add("field 未找到空置目标");continue;}
                    landingScore=Badge(frame,target,handOffset);
                    landingBefore=Sample(frame,target,handOffset);
                    if(filling){filledThisRound=true;log("结束采购前补足空位，部署 "+piece.Name+"。");}
                    BeforeField(frame,piece);
                    SnapshotOpen(frame,tiles);
                    pending=new("field"+piece.Id,gold,remaining,occupied,null,piece,target);
                    log($"部署 {piece.Name} 到 ({target.X},{target.Y})，朝向 {target.Dir}。");
                    return PointTask($"Move{piece.Slot}{target.X}{target.Y}");
                case "sell":case "bench":
                    var removal=RemovePiece(row,kind,occupied,gold,remaining,full,frame);
                    if(removal!=null)return removal;
                    continue;
                case "level" when up>=0 && up<=gold && level<6 && block.Add("Raise"+level):
                    raising=level;return "Raise"+col;
                case "refresh" when roll>=0 && gold>=roll && missedRolls<2:
                    if(missingCards.Count>0 && shopRetry!=fingerprint && turn<74)
                    {
                        shopRetry=fingerprint;
                        return "Look";
                    }
                    shopRetry=null;rolled=fingerprint;itemColumn=-1;
                    return "RollNow";
                case "refresh":
                    refused.Add("refresh "+(missedRolls>=2?"连续未确认":"价格或余额"));
                    continue;
                case "freeze" when Text("LockText")=="冻结" && block.Add("Lock"):freezePending=true;return "Lock";
                case "end":
                    if(board.Count==0 && remaining>=8 && round==1){refused.Add("end 首回合空盘");continue;}
                    return Finish(frame,tiles,remaining,gold,occupied);
                default:refused.Add(kind+" 当前状态不可执行");continue;
            }
        }
        if(selected!=null)skipped.Add(selected);
        selected=null;rankIndex=0;
        if(free && ranked.Count>0 && ranked.All(c=>(string?)c["kind"]=="skipOffer"))
        {
            // A stale ten-piece ledger alone must never trigger a sale.
            var locked=DecisionContext?["locked"]?.Values<string>()??[];
            if(!Text("FullText").Contains("干员已满") || occupied.Count!=10 ||
               DecisionContext?.Value<bool>("unknownBoard")==true ||
               locked.Any(k=>k is "bench" or "shop" or "money") ||
               board.Count+remaining!=capacity || unsure || uncertain.Count!=0)
            {
                promoVerified=null;
                return Limit("晋升核对"+round,3)?"Look":"";
            }
            var econ=(JObject)state.DeepClone();
            econ["shop"]=new JArray();econ["promo"]=false;econ["width"]=6-col;
            var ranking=ai.Query("rank",econ);
            if((string?)ranking["phase"]!="econ" || ranking["ranked"] is not JArray choices)return "";
            foreach(var choice in choices.OfType<JObject>().Where(c=>c.Value<string>("kind")=="sell"))
            {
                var u=bench.SingleOrDefault(p=>p.Id==choice.Value<int?>("uid"));
                if(u==null || u.Elite || u.Items.Count!=0 || u.Name=="伊桑" ||
                    summons.ContainsKey(u.Slot) || recoveredUids.Contains(u.Id))continue;
                // Only try the first eligible reserve. Prove a free card can be
                // claimed after the sale before even asking for its title.
                var after=(JObject)state.DeepClone();
                after["bench"]!.Single(p=>p.Value<int>("uid")==u.Id).Remove();
                var offers=ai.Query("rank",after);
                if((string?)offers["phase"]!="offer" || offers["ranked"] is not JArray options)return "";
                var pick=options.OfType<JObject>().FirstOrDefault(p=>p.Value<string>("kind")=="offer" &&
                    RejectCandidate(p)==null && store.Any(c=>c.Index==p.Value<int?>("idx") && !c.IsGear && c.Price==0));
                if(pick==null)return "";
                var card=store.Single(c=>c.Index==pick.Value<int>("idx"));
                var verify=new PromoCheck(u.Id,u.Slot,u.Name,fingerprint);
                PromotionPreview=new JObject {["slot"]=u.Slot,["name"]=u.Name,
                    ["column"]=card.Column,["card"]=card.Name};
                if(promoVerified!=verify)
                {
                    if(!Limit($"晋升核名{round}-{u.Id}",2))return "";
                    promoProbe=verify;inspectingUnit=u.Slot;
                    return PointTask("InspectUnit"+u.Slot);
                }
                promoVerified=null;
                return RemovePiece(choice,"sell",occupied,gold,remaining,full,frame)??"";
            }
        }
        if(free || round==1 && board.Count==0)return "";
        return ReadyGuard(remaining);
    }
    Place? Layout(Unit piece,int[][] cells)
    {
        var q=LayoutInput(state!);
        q["field_uid"]=piece.Id;
        q["tiles"]=new JArray(cells.Select(t=>new JArray(t[0],t[1],t[2]==1)));
        if(ai.Query("layout",q)["plan"] is not JArray layout)return null;
        var move=layout.OfType<JObject>().SingleOrDefault(p=>p.Value<int?>("uid")==piece.Id);
        if(move?["cell"] is not JArray a || a.Count!=2 ||
            move.Value<string>("dir") is not ("right" or "left" or "up" or "down"))return null;
        int x=(int)a[0],y=(int)a[1];
        if(!cells.Any(t=>t[0]==x && t[1]==y) || board.Any(u=>u.At!.X==x && u.At.Y==y))return null;
        return new(x,y,move.Value<string>("dir")!);
    }
}
