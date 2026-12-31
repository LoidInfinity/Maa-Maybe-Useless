namespace ProtocolRank;

internal sealed partial class MaaPlayer
{
    readonly HashSet<int> buffered=[];
    internal sealed record Shift(int Id,Place From,Place To,bool Buffer);
    // While held the shop closes and the projected tile centre changes. A
    // one-cell shift can otherwise be physically indistinguishable from a tap.
    internal static bool LongDrag(Place from,Place to,int offset)
    {
        double dx=Math.Round(640+(from.X-2.5)*new[]{65.6,67.6,69.6,72.2}[from.Y])+offset
                 -Math.Round(640+(to.X-2)*new[]{77,79,83,86.3}[to.Y]);
        int dy=new[]{177,231,288,348}[from.Y]-new[]{234,298,367,441}[to.Y];
        return dx*dx+dy*dy>=48*48;
    }

    // Return one gesture. Never assume a chain succeeded. Recompute occupancy
    // from its receipt before selecting the next link.
    internal static IEnumerable<Shift> Shifts(IReadOnlyDictionary<int,Place> current,
        IReadOnlyDictionary<int,Place> targets,int[][] tiles,int offset,ISet<int> parked,
        Func<int,bool> high,Func<Place,bool> empty)
    {
        var occupied=current.Values.Select(Address).ToHashSet();
        var reserved=targets.Values.Select(Address).ToHashSet();
        if(occupied.Count!=current.Count || reserved.Count!=targets.Count)yield break;
        var pending=targets.Where(x=>current.TryGetValue(x.Key,out var at) && x.Value!=at).ToArray();
        bool Allowed(int id,Place to)=>tiles.Any(t=>t[0]==to.X && t[1]==to.Y && (t[2]==0 || high(id)));
        foreach(var (id,to) in pending)
        {
            var from=current[id];
            if(!occupied.Contains(Address(to)) && Allowed(id,to) && LongDrag(from,to,offset) && empty(to))
                yield return new(id,from,to,false);
        }
        // The old engine uses a non-reserved empty cell to open a cycle or
        // turn in place. The same path avoids a short first or second drag.
        foreach(var (id,to) in pending.OrderBy(x=>Same(current[x.Key],x.Value)))
        {
            var from=current[id];
            if(parked.Contains(id) || !Allowed(id,to))continue;
            if(!occupied.Contains(Address(to)) && LongDrag(from,to,offset))continue;
            var options=tiles.Where(t=>t[2]==0 || high(id)).Select(t=>new Place(t[0],t[1],from.Dir))
                .Where(v=>!occupied.Contains(Address(v)) && !reserved.Contains(Address(v)) &&
                       LongDrag(from,v,offset) && LongDrag(v,to,offset) && empty(v))
                .OrderBy(v=>v.Y==0).ThenBy(v=>Math.Abs(from.X-v.X)+Math.Abs(from.Y-v.Y));
            if(options.FirstOrDefault() is {} buffer)yield return new(id,from,buffer,true);
        }
    }
}