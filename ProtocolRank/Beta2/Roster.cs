using Newtonsoft.Json.Linq;

namespace ProtocolRank;

internal sealed partial class MaaPlayer
{
    // A title belongs to a particular tap, not to the last recognized text.
    // Never hold a reference to a pooled screenshot across callbacks.
    sealed record Probe(int Id,Place Cell,int Offset);
    Probe? queryCell;
    readonly Dictionary<int,Place> checkedCells=[],alternate=[];
    readonly Dictionary<(int,int,int),string> firstTitle=[];
    readonly Dictionary<(int,int,int),int> taps=[];
    readonly Dictionary<(int,int),int> priorCells=[];
    readonly Dictionary<int,int> lastAudit=[];
    bool audited;
    int probes,slotRetries;
    byte[] salePixels=[];
    (Unit Unit,int Slots,int Offset,int Until)? delayedSale;
    void RevisitSale(byte[] frame,int remaining)
    {
        if(delayedSale is not {} entry)return;
        Unit u=entry.Unit;
        if(turn>entry.Until || !board.Contains(u) || u.At==null ||
           handOffset!=entry.Offset || pending?.Piece!=null || worn!=null ||
           pending?.Card is {IsGear:false} card && board.Concat(bench).Count(p=>p.Name==card.Name && !p.Elite)>=2)
        {
            delayedSale=null;
            return;
        }
        // The count may not refresh until the next shop action. A weak
        // covered-cell change alone must never remove a tracked piece.
        if(remaining!=entry.Slots+1 || board.Count+remaining!=capacity+1 ||
           Badge(frame,u.At,handOffset)>=120 || Arrow(frame,u.At.X,u.At.Y,handOffset)>=45 ||
           Difference(salePixels,Sample(frame,u.At,handOffset))<20)return;
        SaleConfirmed(u);delayedSale=null;
        log("部署数已刷新，补记出售 "+u.Name+"。");
    }
    readonly List<string> refused=[];
    void ResetSurvey()
    {
        ResetGrid();queryCell=null;checkedCells.Clear();firstTitle.Clear();taps.Clear();
        probes=slotRetries=0;audited=false;delayedSale=null;
    }
    void ClearSurvey()
    {
        NewBattle();ResetSurvey();alternate.Clear();priorCells.Clear();lastAudit.Clear();salePixels=[];
    }
    void Invalidate(int id)
    {
        checkedCells.Remove(id);alternate.Remove(id);
        foreach(var key in firstTitle.Keys.Where(k=>k.Item1==id).ToArray())firstTitle.Remove(key);
    }
    // Facing marks are positive evidence only. Up-facing marks are often
    // obscured by the sprite and the HUD covers the badges in the back row.
    internal static int Arrow(byte[] frame,int x,int y,int offset)
    {
        int cx=(int)Math.Round(640+(x-2.5)*new[]{65.6,67.6,69.6,72.2}[y])+offset-(offset==40?5:0);
        int cy=new[]{177,231,288,348}[y];
        int Count(int dx,int dy,int w,int h)
        {
            int n=0;
            for(int j=cy+dy-h;j<=cy+dy+h;j++)
            for(int i=cx+dx-w;i<=cx+dx+w;i++)
            {
                int p=(1280*j+i)*3,b=frame[p],g=frame[p+1],r=frame[p+2];
                if(r>202 && g>105 && g<191 && b<86 && r-g>52 && g-b>71)n++;
            }
            return n;
        }
        int best=0;
        foreach(int height in new[]{0,16})
        {
            int left=Count(-22,10-height,7,13),right=Count(22,10-height,7,13);
            best=Math.Max(best,Math.Max(Math.Abs(left-right),Count(0,27-height,15,6)));
        }
        return best;
    }
    static bool Visible(byte[] frame,Place c,int dx)
        =>Badge(frame,c,dx)>=145 || Arrow(frame,c.X,c.Y,dx)>=55;
    bool Verified(Unit u)=>u.At!=null && checkedCells.TryGetValue(u.Id,out var at) && Same(at,u.At);
    bool Vacated(byte[] frame,Place at)=>
        scanner.EmptyAt(frame,Address(at),handOffset) && Difference(salePixels,Sample(frame,at,handOffset))>=30 ||
        // A named unit under the covenant bar can leave an overlay behind.
        // This test is used only with a positive gold receipt for this sale.
        at.Y==0 && pending?.Piece is {} owner && Verified(owner) && saleBadge>=120 &&
        Badge(frame,at,handOffset)<110 && Arrow(frame,at.X,at.Y,handOffset)<35 &&
        Difference(salePixels,Sample(frame,at,handOffset))>=27 ||
        Badge(frame,at,handOffset)<120 &&
        (saleBadge>=145 || Difference(salePixels,Sample(frame,at,handOffset))>=32 &&
            Arrow(frame,at.X,at.Y,handOffset)<45);
    string? ProbeCell(Unit u,Place at)
    {
        var key=(u.Id,at.X,at.Y);
        if(probes>=6 || turn>=88 || taps.GetValueOrDefault(key)>=(firstTitle.ContainsKey(key)?2:1) ||
           board.Any(p=>p.Id!=u.Id && Same(p.At!,at)))return null;
        taps[key]=taps.GetValueOrDefault(key)+1;probes++;
        lastAudit[u.Id]=round;
        queryCell=new(u.Id,at,handOffset);
        log($"复核棋盘 {u.Name} ({at.X},{at.Y})，编号 {u.Id}。");
        return PointTask($"InspectCell{at.X}{at.Y}");
    }
    internal static string? FieldName(JObject? data,IEnumerable<string> names)
    {
        var text=data?.Value<string>("text")?.Trim().TrimEnd('.','。');
        return data?.Value<double?>("score")>=.88 && !string.IsNullOrEmpty(text) && names.Contains(text)?text:null;
    }
    string ReadFieldTitle(JObject? data)
    {
        var request=queryCell;queryCell=null;
        if(request==null)return "Look";
        var at=request.Cell;
        var u=board.SingleOrDefault(p=>p.Id==request.Id);
        var key=(request.Id,at.X,at.Y);
        var name=FieldName(data,ai.Names);
        if(request.Id<0)
        {
            if(request.Offset==handOffset && request.Id==-1-Address(at))
            {
                if(name!=null)readBack[Address(at)]=name;
                else if(data==null)readBack[Address(at)]="";
            }
            return "CloseDetail";
        }
        if(u?.At==null || request.Offset!=handOffset || name==null)
        {
            log("棋盘详情未读清，保留原有保护。");
            return "CloseDetail";
        }
        if(name==u.Name)
        {
            if(!Same(at,u.At))
            {
                if(!alternate.TryGetValue(u.Id,out var candidate) || !Same(candidate,at) ||
                    board.Any(p=>Same(p.At!,at)))return "CloseDetail";
                bool duplicate=board.Count(p=>p.Name==name)>1;
                if(duplicate && !SameNameMove(u,at))return "CloseDetail";
                board[board.IndexOf(u)]=u with {At=at};
                pendingRelocation=null;
                if(duplicate)
                {
                    shield.Add(u.Id);
                    Repaired($"两次核名及换位前后格位确认 {name} #{u.Id}，保留各自装备。");
                }
                goals.Clear();planned=false;
                log($"纠正棋盘位置 {name} → ({at.X},{at.Y})。");
            }
            trusted.Add(u.Id);
            checkedCells[u.Id]=at;uncertain.Remove(u.Id);alternate.Remove(u.Id);
            log($"棋盘核名通过 {name} ({at.X},{at.Y})。");
        }
        else if(Same(at,u.At))
        {
            uncertain.Add(u.Id);checkedCells.Remove(u.Id);
            // Repeating the same OCR error is not corroboration. Require a
            // previously learned visual match for the proposed name.
            var image=grid?.Occupants.FirstOrDefault(c=>c.Key==Address(at));
            // A single OCR outlier cannot rename a piece. Do not transfer
            // equipment, elite status or summoner links to a new identity.
            if(image!=null && portraits.Supports(name,image.Print) && firstTitle.GetValueOrDefault(key)==name &&
               !u.Name.Contains(name,StringComparison.Ordinal) &&
               !name.Contains(u.Name,StringComparison.Ordinal) && !u.Elite && u.Items.Count==0 &&
               !summons.ContainsValue(u.Id) && !alternate.ContainsKey(u.Id) &&
               !board.Concat(bench).Any(p=>p.Name==name))
            {
                Forget(u);
                var corrected=new Unit(serial++,name,u.Slot,false,at);
                board.Add(corrected);checkedCells[corrected.Id]=at;
                trusted.Add(corrected.Id);recoveredUids.Add(corrected.Id);shield.Add(corrected.Id);
                goals.Clear();planned=false;
                block.Add("sell"+corrected.Id);
                Repaired($"两次核名与图像一致，纠正棋盘身份 {u.Name} → {name}。");
            }
            else
            {
                firstTitle[key]=name;
                log($"棋盘身份存疑，原记录 {u.Name}，详情 {name}。");
            }
        }
        return "CloseDetail";
    }
    void SnapshotOpen(byte[] frame,int[][] tiles)
    {
        priorCells.Clear();
        foreach(var t in tiles)
            if(!board.Any(u=>u.At!.X==t[0] && u.At.Y==t[1]))
                priorCells[(t[0],t[1])]=BoardBadge(frame,t[0],t[1],handOffset);
    }
    void CheckLanding(Unit piece,Place target,byte[] frame)
    {
        bool changed=Difference(landingBefore,Sample(frame,target,handOffset))>=25;
        if(changed && (Visible(frame,target,handOffset) || target.Y==0 && landingScore<140))return;
        var gained=priorCells.Where(k=>k.Value<115 && BoardBadge(frame,k.Key.Item1,k.Key.Item2,handOffset)>=155 &&
            k.Key!=(target.X,target.Y)).Select(k=>k.Key).Take(2).ToArray();
        if(gained.Length==1)alternate[piece.Id]=new(gained[0].Item1,gained[0].Item2,target.Dir);
        uncertain.Add(piece.Id);
        log($"落点待核名 {piece.Name}。");
    }
    // A persistent overlay can make an empty tile score as highly as an
    // occupied tile. Rereading that same overlay will not break the tie.
    // Confirm the disputed roster cells on the native detail panel. Use
    // the HUD as an independent count, never guess a name or manufacture a UID.
    string? VerifyCloseScores(int remaining)
    {
        if(grid is not {} view || board.Count==0 ||
            board.Count+remaining!=capacity || view.Count>board.Count || view.Count<board.Count-1 ||
            board.Select(p=>Address(p.At!)).Distinct().Count()!=board.Count)return null;
        if(view.Reliable && MatchesBoard())return null;
        var known=board.ToDictionary(p=>Address(p.At!));
        if(known.Keys.Except(view.Cells.Select(c=>c.Key)).Any())return null;
        // A banner or a summon's sprite can win by a wide margin. Let the
        // detail panel adjudicate even a high-gap split, but never salvage
        // an actually empty source or mask a fresh move to another square.
        if(view.Reliable || view.Count!=board.Count)
        {
            var absent=view.Cells.Where(c=>known.ContainsKey(c.Key) && !view.Has(c.Key)).ToArray();
            // The covenant bar can hide most of a top-row badge. Permit a
            // title probe only for the one missing address when every other
            // unit agrees. The disputed loop below still requires the title.
            bool covered=absent.Length==1 && view.Count==board.Count-1 &&
                view.Occupants.All(c=>known.ContainsKey(c.Key)) &&
                absent[0] is {Key:<7,Delta:>=18,Score:>=265,Badge:>=85} &&
                pending==null && pendingRelocation==null && exchange==null &&
                !view.Cells.Any(c=>!known.ContainsKey(c.Key) && c.Score+80>=absent[0].Score);
            if(absent.Length==0 || absent.Any(c=>!covered && (c.Delta<21 || c.Score<250 ||
                c.Badge<100 && c.Arrow<40) || alternate.ContainsKey(known[c.Key].Id)) ||
                view.Occupants.Any(c=>!known.ContainsKey(c.Key) && (c.Score>=660 || c.Arrow>=55 || c.Badge>=145)))return null;
        }
        int limit=view.Cells.Where(c=>!known.ContainsKey(c.Key)).Select(c=>c.Score).DefaultIfEmpty(0).Max();
        var disputed=view.Cells.Where(c=>known.ContainsKey(c.Key) &&
            (c.Score<380 || c.Delta<21 || c.Score-limit<50)).ToArray();
        if(disputed.Length==0 || disputed.Length>3)return null;
        if(reviewCost==0){reviewCost++;return "Look";}
        foreach(var cell in disputed)
        {
            var u=known[cell.Key];
            if(Verified(u) && !uncertain.Contains(u.Id))continue;
            if(ProbeCell(u,u.At!) is {} probe)return probe;
            return null;
        }
        // Only confirmed cells may outrank a stronger visual alternative.
        grid=view with {Cells=view.Cells.OrderByDescending(c=>known.ContainsKey(c.Key)).ToArray(),Count=board.Count,Reliable=true};
        if(block.Add("tie"+grid.Mask))log("棋盘候选格分数接近，已用详情姓名与部署总数复核。");
        return null;
    }
    string? ReviewBoard(byte[] frame,int remaining)
    {
        if(VerifyCloseScores(remaining) is {} title)return title;
        if(CheckGrid() is {} work)return work;
        if(board.Count+remaining!=capacity && slotRetries++<2)
        {
            log("棋盘与剩余部署数不符，重新读屏。");
            return "Look";
        }
        if(board.Count+remaining==capacity)slotRetries=0;
        foreach(var u in board.Where(p=>uncertain.Contains(p.Id)))
        {
            if(alternate.TryGetValue(u.Id,out var other) &&
               ProbeCell(u,other) is {} alt)return alt;
            if(ProbeCell(u,u.At!) is {} probe)return probe;
        }
        return null;
    }
}
