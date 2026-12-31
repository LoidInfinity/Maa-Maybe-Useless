using Newtonsoft.Json.Linq;
using System.IO;

namespace ProtocolRank;

// The camera tracker owns stable local identities. Only the CPU bridge sees the
// address IDs used by beta.1. Map back before generating a native touch task.
internal sealed class BetaAddress
{
    readonly Dictionary<int,int> outward=[], inward=[];
    internal static BetaAddress Encode(JObject q)
    {
        var map=new BetaAddress();
        foreach(var key in new[]{"board","bench","bag"})
        {
            if(q[key] is not JArray parts)continue;
            foreach(var u in parts.OfType<JObject>())
            {
                int id=(int)u["uid"]!;
                int wire=key=="board"?200+(int)u["cell"]![1]!*7+(int)u["cell"]![0]!
                    :(key=="bench"?100:300)+(int)u["slot"]!;
                if(!map.outward.TryAdd(id,wire)|| !map.inward.TryAdd(wire,id))
                    throw new InvalidDataException("局面身份或槽位重复，请重新识别");
                u["uid"]=wire;
                if(key=="bag")u.Remove("items");
            }
            q[key]=new JArray(key=="board"
                ?parts.OrderBy(u=>(int)u["cell"]![0]!).ThenBy(u=>(int)u["cell"]![1]!)
                :parts.OrderBy(u=>(int)u["slot"]!));
        }
        foreach(string key in new[]{"fielded","benched","linked"})
            if(q[key] is JArray set)q[key]=new JArray(set.Values<int>().Where(map.outward.ContainsKey)
                .Select(k=>map.outward[k]).Distinct().Order());
        if(q["links"] is JArray links)
            q["links"]=new JArray(links.OfType<JArray>().Where(pair=>pair.Count==2 && pair.Values<int>().All(map.outward.ContainsKey))
                .Select(pair=>new JArray(pair.Values<int>().Select(id=>map.outward[id]))).OrderBy(pair=>(int)pair[0]));
        if(q["field_uid"] is {} incoming)q["field_uid"]=map.outward[(int)incoming];
        if(q["tiles"] is JArray tiles)q["tiles"]=new JArray(tiles.OrderBy(t=>(int)t[0]!).ThenBy(t=>(int)t[1]!));
        if(q["bans"] is JArray bans)q["bans"]=new JArray(bans.Values<string>().Order(StringComparer.Ordinal));
        return map;
    }
    internal JObject Decode(JObject response)
    {
        foreach(string array in new[]{"ranked","plan"})
            if(response[array] is JArray rows)
                foreach(var row in rows.OfType<JObject>())
                    foreach(string k in new[]{"uid","source","target","item"})
                        if(row[k]?.Type==JTokenType.Integer)
                        {
                            if(!inward.TryGetValue((int)row[k]!,out var local))
                                throw new InvalidDataException("模型返回了未知干员或装备编号");
                            row[k]=local;
                        }
        return response;
    }
}
