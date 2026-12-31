using Newtonsoft.Json.Linq;

namespace ProtocolRank;

internal sealed partial class MaaPlayer
{
    readonly Dictionary<int,Place> goals=[];
    bool planned;
    int moves;
    byte[] fromPixels=[],toPixels=[];
    (int Id,int From,int To,int Offset)? pendingRelocation;
    bool SameNameMove(Unit u,Place to)
    {
        // Two fresh title reads alone cannot tell two copies apart. Require
        // the exact drag endpoints and account for every other original cell.
        if(u.At==null || pendingRelocation!=(u.Id,Address(u.At),Address(to),handOffset) ||
            grid is not {Reliable:true} || grid.Count!=board.Count ||
            effectiveSlots+board.Count!=capacity || grid.Has(Address(u.At)) ||
            !grid.Has(Address(to)) || readBack.GetValueOrDefault(Address(to))!=u.Name ||
            !grid.Cells.Any(c=>c.Key==Address(u.At) && c.Score<380 && c.Arrow<45) ||
            !grid.Occupants.Any(c=>c.Key==Address(to) && c.Score>=480 && c.Delta>=30))return false;
        return board.Where(p=>p.Id!=u.Id).All(p=>grid.Has(Address(p.At!)) &&
            (p.Name!=u.Name || !uncertain.Contains(p.Id)));
    }

    // The first row of tier badges can be hidden behind the covenant bar.
    // Keep small samples of both tile centres instead of the pooled frame.
    static byte[] Sample(byte[] frame,Place cell,int offset)
    {
        int cx=(int)Math.Round(640+(cell.X-2.5)*new[]{65.6,67.6,69.6,72.2}[cell.Y])+offset;
        int cy=new[]{177,231,288,348}[cell.Y];
        byte[] pixels=new byte[36*54*3];
        for(int row=0;row<54;row++)
            Buffer.BlockCopy(frame,3*((cy+row-42)*1280+cx-18),pixels,row*108,108);
        return pixels;
    }
    static int Difference(byte[] a,byte[] b)
    {
        int sum=0;
        if(a.Length!=b.Length || a.Length==0)return 0;
        for(int i=0;i<a.Length;i++)sum+=Math.Abs(a[i]-b[i]);
        return sum/a.Length;
    }
    internal static bool CoveredMove(byte[] frame,byte[] before,int sx,int sy,int tx,int ty,int offset)
    {
        Place source=new(sx,sy,""),target=new(tx,ty,"");
        return CoveredMove(frame,Sample(before,source,offset),Sample(before,target,offset),source,target,offset);
    }
    static bool CoveredMove(byte[] frame,byte[] src,byte[] dst,Place source,Place target,int offset)
        =>target.Y==0 && Badge(frame,source,offset)<120 &&
            Difference(src,Sample(frame,source,offset))>=30 &&
            Difference(dst,Sample(frame,target,offset))>=35;

    int Camera(byte[] frame)
    {
        int offset=HandOffset(frame);
        // With an empty reserve the unit badges on the board still distinguish
        // the two camera positions. Do not infer a shift from terrain alone.
        if(board.Count>=2 && Occupied(frame,offset).Count==0 && GearSlots(frame,offset).Count==0)
        {
            int Votes(int dx)=>board.Count(u=>Badge(frame,u.At!,dx)>=148);
            int a=Votes(0),b=Votes(40);
            if(Math.Max(a,b)>=2 && Math.Abs(a-b)>=2)return b>a?40:0;
        }
        return offset;
    }
    static bool Same(Place a,Place b)=>a.X==b.X && a.Y==b.Y;
    internal static JObject LayoutInput(JObject snapshot)
    {
        // Match the original AlphaArk profile for both fielding and team layouts.
        return (JObject)snapshot.DeepClone();
    }
    void PlanFormation(int[][] tiles)
    {
        planned=true;
        var result=ai.Query("layout",LayoutInput(state!));
        if(result.Value<bool?>("kept_current")==true)return;
        if(result["plan"] is not JArray rows || rows.Count!=board.Count)return;
        Dictionary<int,Place> targets=[];
        foreach(var row in rows)
        {
            if(row is not JObject entry || entry.Value<int?>("uid") is not int uid ||
               !board.Any(u=>u.Id==uid) || targets.ContainsKey(uid) ||
               entry["cell"] is not JArray cell || cell.Count!=2 ||
               cell[0].Type!=JTokenType.Integer || cell[1].Type!=JTokenType.Integer ||
               entry.Value<string>("dir") is not ("up" or "down" or "left" or "right"))return;
            var to=new Place((int)cell[0],(int)cell[1],entry.Value<string>("dir")!);
            if(!tiles.Any(t=>t[0]==to.X && t[1]==to.Y) || targets.Values.Any(v=>Same(v,to)))return;
            targets.Add(uid,to);
        }
        foreach(var (uid,dst) in targets)goals.Add(uid,dst);
        buffered.Clear();
    }
    string Finish(byte[] frame,int[][] tiles,int remaining,int gold,HashSet<int> occupied)
    {
        if(!planned && reader!=null && board.Count>=5 && !audited && probes==0 && turn<38 &&
           board.Count+remaining==capacity)
        {
            audited=true;
            var inspect=board.OrderBy(u=>lastAudit.GetValueOrDefault(u.Id))
                .ThenBy(u=>Badge(frame,u.At!,handOffset)).First();
            if(ProbeCell(inspect,inspect.At!) is {} probe)return probe;
        }
        if(!unsure && board.Count>0 && board.Count+remaining==capacity && uncertain.Count==0 && moves<22 && turn<94)
        {
            if(!planned)PlanFormation(tiles);
            var byId=board.ToDictionary(u=>u.Id);
            var current=byId.ToDictionary(p=>p.Key,p=>p.Value.At!);
            bool Empty(Place at)=>Badge(frame,at,handOffset)<=138 &&
                (grid==null || grid.Reliable && !grid.Has(Address(at)));
            foreach(var move in Shifts(current,goals,tiles,handOffset,buffered,
                id=>ai.HighGround.Contains(byId[id].Name),Empty))
            {
                var (uid,from,to,temporary)=move;
                var piece=byId[uid];
                if(temporary && (!MatchesBoard() || grid==null ||
                   !grid.Cells.Any(c=>c.Key==Address(to) && c.Score<380 && c.Arrow<45)))continue;
                if(Badge(frame,from,handOffset)<145)
                {
                    // Boss-stage HUD covers the top row. A confirmed title and
                    // independently empty destination allow the rest of a chain.
                    if(from.Y!=0 || reader==null || grid is not {Reliable:true} ||
                       !MatchesBoard() || !grid.Cells.Any(c=>c.Key==Address(to) &&
                           c.Score<320 && c.Delta<=32 && c.Badge<110 && c.Arrow<40))continue;
                    if(!Verified(piece))
                    {
                        if(ProbeCell(piece,from) is {} check)return check;
                        continue;
                    }
                }
                if(temporary)buffered.Add(uid);
                moves++;
                fromPixels=Sample(frame,from,handOffset);
                toPixels=Sample(frame,to,handOffset);
                pending=new("position"+uid,gold,remaining,occupied,null,piece,to);
                log($"AlphaArk 调整站位 {piece.Name} ({from.X},{from.Y}) → ({to.X},{to.Y})，朝向 {to.Dir}。");
                return PointTask($"Position{from.X}{from.Y}{to.X}{to.Y}");
            }
        }
        return ReadyGuard(remaining);
    }
    void ConfirmPosition(byte[] frame,Unit piece,Place cell,bool sameCount)
    {
        pendingRelocation=null;
        Invalidate(piece.Id);
        if(goals.TryGetValue(piece.Id,out var target) && target==cell)
        {
            goals.Remove(piece.Id);
            buffered.Remove(piece.Id);
        }
        if(sameCount && (Badge(frame,cell,handOffset)>=145 && Badge(frame,piece.At!,handOffset)<140 ||
           CoveredMove(frame,fromPixels,toPixels,piece.At!,cell,handOffset)))
        {
            board[board.IndexOf(piece)]=piece with {At=cell};
            log("已确认换位 "+piece.Name+"。");
        }
        else
        {
            goals.Clear();
            // A flashing rim can temporarily survive a successful drag.
            // Keep BOTH endpoints until a native detail tap resolves the move.
            uncertain.Add(piece.Id);
            alternate[piece.Id]=cell;
            if(sameCount)pendingRelocation=(piece.Id,Address(piece.At!),Address(cell),handOffset);
            log("未确认换位，暂停本轮调整。");
        }
    }
}
