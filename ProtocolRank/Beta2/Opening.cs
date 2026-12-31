using Newtonsoft.Json.Linq;

namespace ProtocolRank;

internal sealed partial class MaaPlayer
{
    // Only switch among AlphaArk's own layouts. Do not invent actions or
    // assume aircraft follow the path around roadblocks.
    internal static JArray? Opening(Advisor ai,string map,int round,JArray units,JObject result)
    {
        if(!ai.LowerGround.TryGetValue(map,out var ground) || !ai.LowerFlights.TryGetValue(round,out var air) ||
           result["candidates"] is not JArray candidates || result["adjusted_scores"] is not JArray scores ||
           result["plan"] is not JArray original || units.Count==0 ||
           !units.Any(u=>ai.Blockers.Contains((string)u["name"]!)))return null;
        var names=units.ToDictionary(p=>(int)p["uid"]!,p=>(string)p["name"]!);
        (int,int) Cell(JToken p)=>((int)p["cell"]![0]!, (int)p["cell"]![1]!);
        bool Guard(JToken p)=>names.TryGetValue((int)p["uid"]!,out string? name) &&
            ai.Blockers.Contains(name) && ground.Contains(Cell(p));
        if(original.Any(Guard))return null;
        HashSet<(int,int)> Range(JToken p)
        {
            var (x,y)=Cell(p);
            var grid=ai.Reach[names[(int)p["uid"]!]].Grid;
            return grid.Select(v=>((string?)p["dir"]) switch {
                "right"=>(x+v[1],y-v[0]),"left"=>(x-v[1],y+v[0]),
                "down"=>(x+v[0],y+v[1]),_=>(x-v[0],y-v[1])
            }).ToHashSet();
        }
        bool AirCover(JArray rows)=>rows.Any(p=>ai.Reach.TryGetValue(names[(int)p["uid"]!],out var reach) &&
            reach.Air && Range(p).Overlaps(air));
        bool Heals(JArray rows)=>rows.Any(p=>ai.Reach.TryGetValue(names[(int)p["uid"]!],out var reach) &&
            reach.Heal && Range(p).Overlaps(rows.Where(Guard).Select(Cell)));
        bool retainAir=AirCover(original);
        JArray? best=null;double score=double.NegativeInfinity;
        foreach(var option in candidates)
        {
            if(option["plan"] is not JArray rows || rows.Count!=units.Count ||
               option.Value<int?>("index") is not int i || i<0 || i>=scores.Count ||
               rows.Any(p=>p["cell"] is not JArray { Count:2 } || !names.ContainsKey((int)p["uid"]!)) ||
               !rows.Any(Guard) || retainAir && !AirCover(rows))continue;
            // A modest tie-breaker among safe candidates. Leave every policy
            // score and training weight untouched.
            double value=(double)scores[i]!+(Heals(rows)?.06:0);
            if(value>score){best=rows;score=value;}
        }
        return best;
    }
}
