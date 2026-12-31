using Newtonsoft.Json.Linq;

namespace ProtocolRank;

internal sealed partial class MaaPlayer
{
    readonly GridScanner scanner=new();
    readonly PortraitBank portraits=new();
    ScanResult? grid;
    readonly Dictionary<int,string> readBack=[],firstRead=[];
    readonly Dictionary<int,int> lastVisual=[];
    readonly HashSet<int> recoveredUids=[];
    readonly HashSet<int> trusted=[];
    readonly HashSet<int> shield=[];
    readonly Dictionary<int,Unit> lost=[];
    int suspectMask=-1,repeatMask,reviewCost,revision;
    readonly List<string> repairs=[];
    bool unsure;

    void NewBattle()
    {
        scanner.Clear();portraits.Clear();recoveredUids.Clear();lost.Clear();trusted.Clear();
        revision=0;ResetGrid();
    }
    void ResetGrid()
    {
        pendingRelocation=null;
        grid=null;tokenReceipt=null;exchange=null;enteredCell=null;readBack.Clear();firstRead.Clear();lastVisual.Clear();suspectMask=-1;repeatMask=reviewCost=0;unsure=false;shield.Clear();
    }
    void RemovePortrait(int id)
    {
        portraits.Drop(id);trusted.Remove(id);recoveredUids.Remove(id);
    }
    void Repaired(string message)
    {
        revision++;goals.Clear();planned=false;state=null;
        repairs.Add(message);log("棋盘重建 "+message);
    }
    void Learn(Unit u)
    {
        if(u.At==null || !trusted.Contains(u.Id) || uncertain.Contains(u.Id) || grid is not {Reliable:true})return;
        var cell=grid.Occupants.FirstOrDefault(s=>s.Key==Address(u.At));
        if(cell==null)return;
        if(portraits.Match(cell.Print) is {} old && old.Id!=u.Id)return;
        portraits.Learn(u.Id,u.Name,u.At.Dir,u.Elite,cell.Print,Verified(u));
    }
    // The visual count can replace an absent/impossible counter only when
    // every known cell and the specific pending action agree. Never synthesize
    // a sale from a low OCR score.
    int ResolveSlots(byte[] frame,int shown)
    {
        if(!scanner.Ready || shown>=0 && shown<=capacity &&
            !(shown==capacity && board.Count>=2))return shown;
        int dx=Camera(frame);
        var scan=scanner.Measure(frame,dx,-1);
        if(!scan.Reliable || scan.Count>capacity)return -1;
        var expected=board.Select(u=>Address(u.At!)).ToHashSet();
        if(pending is {Piece:{} piece,Cell:{} target})
        {
            if(piece.At==null && Occupied(frame,dx).Contains(piece.Slot))return -1;
            if(piece.At!=null)expected.Remove(Address(piece.At));
            expected.Add(Address(target));
        }
        if(pending is {Piece.At:{} from,Cell:null} removed &&
            removed.Key.StartsWith("sell") && Number("Gold")>removed.Gold &&
            !scan.Has(Address(from)))expected.Remove(Address(from));
        if(!expected.SetEquals(scan.Occupants.Select(c=>c.Key)))return -1;
        log($"部署数读数异常，已用棋盘与操作回执复核为 {capacity-scan.Count} 空位。");
        return capacity-scan.Count;
    }
    void SampleBoard(byte[] frame,int[][] tiles,int remaining)
    {
        if(!scanner.Ready && round==1 && board.Count==0 && remaining==capacity && pending?.Piece==null)
            scanner.CaptureEmpty(frame,tiles,handOffset);
        grid=scanner.Ready?scanner.Measure(frame,handOffset,capacity-remaining):null;
    }
    bool MatchesBoard()=>grid is { Reliable:true } &&
        grid.Count==board.Count && board.All(p=>p.At!=null && grid.Has(Address(p.At))) &&
        board.Select(p=>Address(p.At!)).Distinct().Count()==board.Count;

    // Current snapshot, independent of the order in which the units were
    // previously deployed. A visual match must be unique in BOTH directions.
    internal static Dictionary<int,int> Assignment(ScanResult scan,PortraitBank bank)
    {
        Dictionary<int,int> located=[];
        if(!scan.Reliable)return located;
        foreach(var match in scan.Occupants.Select(c=>(c.Key,Portrait:bank.Match(c.Print)))
            .Where(m=>m.Portrait.HasValue).GroupBy(m=>m.Portrait!.Value.Id))
            if(match.Count()==1)located[match.Key]=match.First().Key;
        return located;
    }

    void ResetEvidence()
    {
        repeatMask=0;readBack.Clear();firstRead.Clear();lastVisual.Clear();
        block.RemoveWhere(k=>k.StartsWith("readField",StringComparison.Ordinal));
    }
    string? RequestUnknown(int k)
    {
        if(turn>=88 || reviewCost>=12 || !block.Add("readField"+k))return null;
        var at=AtKey(k);
        queryCell=new(-1-k,at,handOffset);reviewCost++;
        log($"独立核对新增棋盘格 ({at.X},{at.Y})。");
        return PointTask($"InspectCell{at.X}{at.Y}");
    }
    void Restore(Unit who,int k,string dir,string basis)
    {
        var to=AtKey(k,dir);
        board[board.IndexOf(who)]=who with {At=to};
        Invalidate(who.Id);uncertain.Remove(who.Id);shield.Add(who.Id);
        Repaired($"{basis}确认 {who.Name} 位于 ({to.X},{to.Y})。");
    }
    // Weak visual evidence selects cells to ask about, never a new name.
    // The assignment itself still requires two independent title reads.
    (Unit A,Unit B)? SuspectPair()
    {
        var cells=grid!.Occupants.ToDictionary(c=>c.Key);
        var candidates=board.Where(u=>board.Count(v=>v.Name==u.Name)==1)
            .Select(u=>(Unit:u,Self:portraits.Cost(u.Id,cells[Address(u.At!)].Print)))
            .Where(t=>t.Self>17).ToArray();
        int best=11;
        (Unit,Unit)? pair=null;
        foreach(var a in candidates)
        foreach(var b in candidates)
        {
            if(a.Unit.Id>=b.Unit.Id || Verified(a.Unit) && Verified(b.Unit))continue;
            int x=portraits.Cost(a.Unit.Id,cells[Address(b.Unit.At!)].Print);
            int y=portraits.Cost(b.Unit.Id,cells[Address(a.Unit.At!)].Print);
            // Both identities fit both tiles equally well but neither meets
            // the portrait threshold. Ask the two titles before assigning.
            if(pair==null && x is >17 and <=24 && y is >17 and <=24 &&
                Math.Abs(x-a.Self)<=1 && Math.Abs(y-b.Self)<=1)pair=(a.Unit,b.Unit);
            if(a.Self<22 || b.Self<22)continue;
            int gain=a.Self+b.Self-x-y;
            if(x>30 || y>30 || x+3>a.Self || y+3>b.Self || gain<=best)continue;
            best=gain;pair=(a.Unit,b.Unit);
        }
        return pair;
    }
    // Reconcile only stable observations. Never make a missing unit appear by
    // copying a guessed name into an unrecognized square.
    string? CheckGrid()
    {
        if(grid==null)return null;
        unsure=!grid.Reliable;
        if(unsure)
        {
            ResetEvidence();
            if(board.Count!=grid.Count && slotRetries++<2)return "Look";
            return null;
        }
        int mask=grid.Mask;
        bool match=MatchesBoard();
        var found=Assignment(grid,portraits);
        // Similar copies can have indistinguishable idle poses. Neither a
        // duplicate name nor a visual claim contradicted by both titles
        // overrides a verified pair.
        foreach(var u in board)
        {
            if(!found.TryGetValue(u.Id,out int key) || Address(u.At!)==key)continue;
            var at=board.FirstOrDefault(v=>Address(v.At!)==key);
            if(board.Count(v=>v.Name==u.Name)>1 || at!=null &&
                (at.Name==u.Name || board.Count(v=>v.Name==at.Name)>1 || Verified(at) && Verified(u)))
                found.Remove(u.Id);
        }
        bool other=board.Any(p=>found.TryGetValue(p.Id,out int k) && k!=Address(p.At!));
        var pair=match && !other?SuspectPair():null;
        if(match && !other && pair==null)
        {
            suspectMask=-1;ResetEvidence();slotRetries=0;tokenReceipt=null;enteredCell=null;pendingRelocation=null;
            foreach(var u in board)Learn(u);
            return null;
        }
        if(suspectMask!=mask)
        {
            suspectMask=mask;ResetEvidence();
        }
        var stable=found.Where(a=>lastVisual.GetValueOrDefault(a.Key,-1)==a.Value)
            .ToDictionary(a=>a.Key,a=>a.Value);
        lastVisual.Clear();
        foreach(var (id,pos) in found)lastVisual[id]=pos;
        if(++repeatMask==1 && reviewCost++<12)return "Look";
        if(pair is {} two)
        {
            int a=Address(two.A.At!),b=Address(two.B.At!);
            if(!readBack.ContainsKey(a) && RequestUnknown(a) is {} first)return first;
            if(!readBack.ContainsKey(b) && RequestUnknown(b) is {} second)return second;
            if(readBack.GetValueOrDefault(a)==two.B.Name && readBack.GetValueOrDefault(b)==two.A.Name)
            {
                Restore(two.A,b,two.A.At!.Dir,"交叉核名");Restore(two.B,a,two.B.At!.Dir,"交叉核名");
            }
            else if(readBack.GetValueOrDefault(a)==two.A.Name && readBack.GetValueOrDefault(b)==two.B.Name)
            {
                checkedCells[two.A.Id]=two.A.At!;checkedCells[two.B.Id]=two.B.At!;
            }
            else
            {
                uncertain.Add(two.A.Id);uncertain.Add(two.B.Id);
            }
        }
        var missing=board.Where(p=>!grid.Has(Address(p.At!))).ToArray();
        var open=grid.Occupants.Where(c=>board.All(p=>Address(p.At!)!=c.Key)).ToList();
        foreach(var u in missing)
        {
            if(!stable.TryGetValue(u.Id,out int k) || !open.Any(s=>s.Key==k))continue;
            var spot=open.Single(s=>s.Key==k);
            var seen=portraits.Match(spot.Print)!.Value;
            if(board.Count(p=>p.Name==u.Name)!=1 || seen.Cost>14)continue;
            Restore(u,k,seen.Dir,"特征");open.Remove(spot);
        }
        // A two-way identity swap keeps both the count and occupancy mask.
        foreach(var u in board.ToArray())
        {
            if(!board.Contains(u) || !stable.TryGetValue(u.Id,out int k) || k==Address(u.At!))continue;
            var v=board.SingleOrDefault(p=>Address(p.At!)==k);
            if(v==null || v.Name==u.Name || board.Count(p=>p.Name==u.Name)!=1 ||
               board.Count(p=>p.Name==v.Name)!=1)continue;
            int reverse=Address(u.At!);
            if(stable.GetValueOrDefault(v.Id,-1)==reverse)
            {
                Restore(u,k,portraits.Match(grid.Cells.Single(s=>s.Key==k).Print)!.Value.Dir,"双向特征");
                Restore(v,reverse,portraits.Match(grid.Cells.Single(s=>s.Key==reverse).Print)!.Value.Dir,"双向特征");
            }
            else
            {
                if(!readBack.ContainsKey(k) && RequestUnknown(k) is {} q1)return q1;
                if(!readBack.ContainsKey(reverse) && RequestUnknown(reverse) is {} q2)return q2;
                if(readBack.GetValueOrDefault(k)==v.Name && readBack.GetValueOrDefault(reverse)==u.Name)
                {
                    checkedCells[v.Id]=v.At!;checkedCells[u.Id]=u.At!;
                    found.Remove(u.Id);
                    continue;
                }
                if(readBack.GetValueOrDefault(k)!=u.Name || readBack.GetValueOrDefault(reverse)!=v.Name)continue;
                Restore(u,k,u.At!.Dir,"双向核名");Restore(v,reverse,v.At!.Dir,"双向核名");
            }
        }
        foreach(var spot in open)
        {
            if(!readBack.TryGetValue(spot.Key,out var name))
            {
                if(RequestUnknown(spot.Key) is {} ask)return ask;
                continue;
            }
            if(string.IsNullOrEmpty(name))continue;
            var candidates=board.Where(p=>!grid.Has(Address(p.At!)) && p.Name==name).ToArray();
            if(candidates.Length==0 && tokenReceipt is {Piece:{} reserve,Cell:{} target} receipt &&
                bench.Contains(reserve) && reserve.Name==name && Address(target)==spot.Key &&
                board.Count+1==grid.Count && effectiveSlots==receipt.Remaining-1 &&
                effectiveSlots+grid.Count==capacity && board.All(u=>grid.Has(Address(u.At!))))
            {
                // A summoner can leave a token in its own reserve slot. The
                // stable grid and actual field title corroborate the receipt.
                Forget(reserve);board.Add(reserve with {At=target});fielded.Add(reserve.Id);
                summons[reserve.Slot]=reserve.Id;trusted.Add(reserve.Id);shield.Add(reserve.Id);
                checkedCells[reserve.Id]=target;confirmed++;tokenReceipt=null;
                Repaired($"核实 {name} 上场，保留整备位 {reserve.Slot+1} 的召唤物。");
            }
            else if(candidates.Length==1 && (board.Count(p=>p.Name==name)==1 ||
                UniqueArrival(candidates[0],spot,missing,open.Count)))
            {
                var u=candidates[0];
                string dir=alternate.TryGetValue(u.Id,out var dest) && Address(dest)==spot.Key?dest.Dir:u.At!.Dir;
                Restore(u,spot.Key,dir,"核名");trusted.Add(u.Id);checkedCells[u.Id]=AtKey(spot.Key,dir);
            }
            else if(candidates.Length==0 && missing.Length==1 && open.Count==1 &&
                enteredCell==missing[0].Id && board.Count==grid.Count && effectiveSlots+grid.Count==capacity &&
                board.Count(u=>u.Name==name)==1 && board.Count(u=>u.Name==missing[0].Name)==1 &&
                board.Single(u=>u.Name==name) is {} otherUnit)
            {
                // A prior collision may leave the incoming unit on the old
                // occupant's square. Both names must be observed, not guessed.
                int old=Address(otherUnit.At!);
                if(!readBack.ContainsKey(old) && RequestUnknown(old) is {} check)return check;
                if(readBack.GetValueOrDefault(old)!=missing[0].Name)continue;
                var displaced=missing[0];
                Restore(otherUnit,spot.Key,otherUnit.At!.Dir,"两格核名");
                Restore(displaced,old,displaced.At!.Dir,"两格核名");
                checkedCells[otherUnit.Id]=AtKey(spot.Key);checkedCells[displaced.Id]=AtKey(old);
                trusted.Add(otherUnit.Id);trusted.Add(displaced.Id);
            }
            else if(candidates.Length==0 && board.Count<grid.Count && !bench.Any(p=>p.Name==name))
            {
                // A previously unseen name has no independent receipt. Require
                // a second tap, and never infer its items from the lost UID.
                if(!firstRead.TryGetValue(spot.Key,out string? once))
                {
                    firstRead[spot.Key]=name;readBack.Remove(spot.Key);
                    block.Remove("readField"+spot.Key);
                    if(RequestUnknown(spot.Key) is {} check)return check;
                    continue;
                }
                if(once!=name)continue;
                var known=lost.Values.Where(p=>p.Name==name).ToArray();
                if(known.Length>1 || board.Any(p=>p.Name==name))continue;
                Unit restored=known.Length==1?known[0] with {At=AtKey(spot.Key,known[0].At!.Dir)}:
                    new Unit(serial++,name,0,false,AtKey(spot.Key));
                board.Add(restored);lost.Remove(restored.Id);
                if(known.Length==0)recoveredUids.Add(restored.Id);
                trusted.Add(restored.Id);checkedCells[restored.Id]=restored.At!;
                shield.Add(restored.Id);
                Repaired($"核名补回 {name}，未复核的装备与朝向不作为出售依据。");
            }
        }
        // Negative evidence alone is unsafe. Removal needs an independent
        // count, an empty-looking source and a corroborated operation.
        foreach(var u in missing.Where(board.Contains))
        {
            uncertain.Add(u.Id);
            var origin=grid.Cells.FirstOrDefault(s=>s.Key==Address(u.At!));
            if(effectiveSlots>=0 && effectiveSlots+grid.Count!=capacity || board.Count<=grid.Count || origin==null ||
               grid.Occupants.Any(s=>board.All(p=>Address(p.At!)!=s.Key)))continue;
            bool clear=origin.Delta<=20 && origin.Arrow<45;
            if(clear && delayedSale?.Unit.Id==u.Id)
            {
                SaleConfirmed(u);delayedSale=null;
                Repaired($"售出后移除 {u.Name}。");
            }
            else if(bench.Count(b=>b.Name==u.Name && b.Id==u.Id)==0 && u.Items.Count==0 &&
                !summons.ContainsValue(u.Id) && !alternate.ContainsKey(u.Id))
            {
                if(!readBack.ContainsKey(origin.Key) && RequestUnknown(origin.Key) is {} check)return check;
                if(readBack.GetValueOrDefault(origin.Key)!="" || repeatMask<3)continue;
                if(!clear && !firstRead.ContainsKey(origin.Key))
                {
                    // Adjacent artwork may obscure a vacant cell. Require a
                    // second separate tap as well as the independent HUD count.
                    firstRead[origin.Key]="";readBack.Remove(origin.Key);
                    block.Remove("readField"+origin.Key);
                    if(RequestUnknown(origin.Key) is {} again)return again;
                    continue;
                }
                lost[u.Id]=u;Forget(u);
                Repaired($"两次空格和空详情确认，移出 {u.Name}，保留历史供恢复。");
            }
        }
        unsure=!MatchesBoard() || board.Any(p=>found.TryGetValue(p.Id,out int k) && k!=Address(p.At!));
        if(!unsure)
        {
            foreach(var u in board)Learn(u);
            slotRetries=0;
        }
        return null;
    }
    string ReadyGuard(int remaining)
    {
        if(grid!=null && (unsure || !MatchesBoard() || board.Count+remaining!=capacity))
        {
            if(reviewCost++<12 && turn<88)return "Look";
            log("格位与人数无法相互确认，保留存档。");
            return "";
        }
        return Limit("就绪"+round,3)?"Start":"";
    }
    JObject? VisionLog()=>grid==null?null:new JObject{
        ["mask"]=grid.Mask,["reliable"]=grid.Reliable,["gap"]=grid.Gap,["profiles"]=portraits.Count,
        ["revision"]=revision,["repairs"]=new JArray(repairs),["protected"]=new JArray(recoveredUids),
        ["cells"]=new JArray(grid.Cells.Select(c=>new JArray(c.Key,c.Score,c.Badge,c.Arrow,c.Delta)))
    };
}
