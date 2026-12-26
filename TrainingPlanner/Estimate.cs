using System.IO;
using Newtonsoft.Json.Linq;

namespace TrainingPlanner;

internal record Materials(Dictionary<string,int> Required, Dictionary<string,int> Craft,
    Dictionary<string,int> Missing, int Fee);

internal static class Estimate
{
    static readonly Lazy<JObject> Data = new(() => JObject.Parse(Planner.Resource("craft_data.json")));
    internal static Materials Calculate(Entry entry,int start,Dictionary<string,int>? stock)
    {
        if(start < 0 || start >= entry.Target) throw new ArgumentOutOfRangeException(nameof(start));
        var data=Data.Value;
        var result=new Materials(new(),new(),new(),0);
        var stages=(JArray)data["costs"]![entry.OperatorId]![entry.Skill-1]!;
        foreach(var stage in stages.Skip(start).Take(entry.Target-start).Cast<JObject>())
            foreach(var item in stage.Properties())
                result.Required[item.Name]=result.Required.GetValueOrDefault(item.Name)+(int)item.Value;
        if(stock==null) return result;

        // Deduct each shared ingredient only once. Unused batch output remains
        // available to the next recipe. Random byproducts are intentionally ignored.
        var inventory=new Dictionary<string,int>(stock);
        int fee=0;
        void Consume(string id,int count)
        {
            int held=inventory.GetValueOrDefault(id), take=Math.Min(count,held);
            inventory[id]=held-take;
            int need=count-take;
            if(need==0) return;
            if(data["recipes"]![id] is not JObject recipe)
            {
                result.Missing[id]=result.Missing.GetValueOrDefault(id)+need;
                return;
            }
            int batch=(int)recipe["yield"]!, times=(need+batch-1)/batch;
            foreach(var material in ((JObject)recipe["inputs"]!).Properties())
                Consume(material.Name,times*(int)material.Value);
            result.Craft[id]=result.Craft.GetValueOrDefault(id)+times*batch;
            inventory[id]+=times*batch-need;
            fee+=times*(int)recipe["lmd"]!;
        }
        foreach(var (id,count) in result.Required) Consume(id,count);
        Consume("4001",fee);
        return result with {Fee=fee};
    }
    static (Dictionary<string,int>? Stock,string Stamp) Snapshot(string file)
    {
        try
        {
            var record=JObject.Parse(File.ReadAllText(file));
            if(record["done"]?.Type==JTokenType.Boolean && (bool)record["done"]! &&
               record["data"] is JObject data && data.Count>0 &&
               data.Properties().All(p=>p.Value.Type==JTokenType.Integer && (int)p.Value>=0))
            {
                string time=DateTimeOffset.TryParse((string?)record["syncTime"],out var dt)?
                    dt.LocalDateTime.ToString("MM-dd HH:mm"):"时间未知";
                return (data.ToObject<Dictionary<string,int>>(),time);
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException
            or OverflowException or InvalidCastException or ArgumentException or FormatException) {}
        return (null,"");
    }

    internal static string Preview(Entry e,int start,string? snapshot=null)
    {
        var (stock,stamp)=Snapshot(snapshot??Path.Combine(AppContext.BaseDirectory,"data","DepotData.json"));
        var material=Calculate(e,start,stock);
        string Show(Dictionary<string,int> items) => string.Join("、",items.Select(p=>
            $"{(string?)Data.Value["items"]![p.Key]??p.Key}×{p.Value}"));
        var lines=new List<string>{"所需材料　"+Show(material.Required)};
        if(stock==null) lines.Add("暂无完整仓库记录，仅显示所需材料。");
        else
        {
            if(material.Craft.Count>0) lines.Add("预计合成　"+Show(material.Craft));
            if(material.Fee>0) lines.Add($"加工费　龙门币×{material.Fee}");
            lines.Add(material.Missing.Count>0?"仍需补充　"+Show(material.Missing):"仓库记录中的材料足够。");
            lines.Add($"仓库记录　{stamp}　仅估算当前技能，不含随机副产品。");
        }
        return string.Join(Environment.NewLine,lines);
    }
}
