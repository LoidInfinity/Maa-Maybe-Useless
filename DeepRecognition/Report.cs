using System.IO;
using Newtonsoft.Json.Linq;
namespace MaybeExtension;

internal static class Report
{
    // Identifiers are retained even if a future client introduces an unknown skill.
    private static readonly Lazy<Dictionary<string,string>> Names=new(()=>{
        using var stream=typeof(Report).Assembly.GetManifestResourceStream("DeepRecognition.Labels.json");
        return stream==null ? [] : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,string>>(stream)??[];
    });
    private static void Label(JObject value)
    {
        if(value.Value<string>("id") is {} id && Names.Value.TryGetValue(id,out var label))
            value["label"]=label;
    }

    public static JObject Create(Fields mask,JArray rows,bool done)
    {
        if(mask==Fields.None || (mask&~Fields.All)!=0) throw new InvalidDataException("未选择识别项目。");
        var result=new JArray();
        var seen=new HashSet<string>();
        int unknown=0;
        foreach(var row in rows.OfType<JObject>())
        {
            if(row.Value<int>("deepFields")!=(int)mask) throw new InvalidDataException("识别核心或设置不匹配。");
            var id=row.Value<string>("id");
            if(string.IsNullOrEmpty(id) || !seen.Add(id)) throw new InvalidDataException("干员标识缺失或重复。");
            var item=new JObject {["id"]=id,["name"]=row.Value<string>("name")};
            bool incomplete=false;
            void Number(Fields field,string key,int min,int max)
            {
                if(!mask.HasFlag(field)) return;
                var value=row.Value<int?>(key);
                if(value is int number && number>=min && number<=max) item[key]=number;
                else { item[key]=null; incomplete=true; }
            }
            Number(Fields.Level,"level",1,90);
            Number(Fields.Elite,"elite",0,2);
            Number(Fields.Potential,"potential",1,6);
            if(mask.HasFlag(Fields.Skills))
            {
                var rank=row.Value<int?>("mainSkillLevel");
                if(row["skills"] is JArray skills && !row.Value<bool>("deepSkillUnknown") &&
                    (skills.Count==0 || rank is >=1 and <=7))
                {
                    var list=new JArray();
                    foreach(var skill in skills.OfType<JObject>())
                    {
                        var mastery=skill.Value<int?>("level");
                        if(mastery is not (>=0 and <=3) || (mastery>0 && rank!=7)) { incomplete=true; break; }
                        var entry=new JObject {["id"]=skill.Value<string>("id"),["rank"]=rank,
                            ["mastery"]=mastery,["level"]=rank+mastery};
                        Label(entry);
                        list.Add(entry);
                    }
                    item["skills"]=list.Count==skills.Count ? list : null;
                }
                else { item["skills"]=null; incomplete=true; }
            }
            if(mask.HasFlag(Fields.Modules))
            {
                item["equips"]=row["equips"]?.DeepClone();
                if(item["equips"] is JArray equips)
                    foreach(var equip in equips.OfType<JObject>()) Label(equip);
                if(row.Value<bool>("deepEquipUnknown") || row["equips"] is not JArray)
                {
                    incomplete=true;
                    item["modulesIncomplete"]=true;
                }
            }
            if(incomplete) ++unknown;
            result.Add(item);
        }
        if(result.Count!=rows.Count) throw new InvalidDataException("干员数据格式不正确。");
        return new JObject {["fields"]=(int)mask,["complete"]=done,["time"]=DateTimeOffset.Now,
            ["unknown"]=unknown,["operators"]=result};
    }

    public static string? Tooltip(JObject row,Fields field)
    {
        var key=field==Fields.Skills?"skills":"equips";
        if(row[key] is not JArray { Count:>0 } list) return null;
        var lines=list.Select((entry,i)=>{
            string label=entry.Value<string>("label")??entry.Value<string>("id")??"";
            if(field==Fields.Skills)
            {
                int mastery=entry.Value<int>("mastery");
                string spec=mastery>0?$"（专{mastery}）":"";
                return $"{i+1}技　{label}　{entry.Value<int>("level")} 级{spec}";
            }
            string stage=entry.Value<int?>("level") switch {0=>"未解锁",>=1 and <=3=>entry["level"]+" 级",_=>"未识别"};
            return $"{label}　{stage}";
        });
        return string.Join(Environment.NewLine,lines);
    }

    public static string Cell(JObject row, Fields field)
    {
        static string Modules(JArray list,bool unknown)
        {
            var values=list.Select(e=>{
                string code=e.Value<string>("type") switch {"A"=>"α","B"=>"β","D"=>"Δ",var s=>s??"?"};
                return code+" "+(e.Value<int?>("level") switch {0=>"未解锁",>=1 and <=3=>e["level"]+" 级",_=>"未识别"});
            }).ToList();
            if(unknown) values.Add("未识别");
            return values.Count>0 ? string.Join("  ·  ",values) : "未开放";
        }
        return field switch {
            Fields.Potential=>row["potential"]?.Value<int?>()?.ToString()??"未识别",
            Fields.Level=>row["level"]?.Value<int?>()?.ToString()??"未识别",
            Fields.Elite=>row["elite"]?.Value<int?>() switch {0=>"未精英化",1=>"精英一",2=>"精英二",_=>"未识别"},
            Fields.Skills when row["skills"] is JArray skills=>skills.Count==0?"无技能":
                string.Join("  ·  ",skills.Select((s,i)=>$"{i+1}技 "+(s.Value<int>("mastery")>0?
                    "专"+s.Value<int>("mastery"):s.Value<int>("rank")+" 级"))),
            Fields.Modules when row["equips"] is JArray eq=>Modules(eq,row.Value<bool>("modulesIncomplete")),
            _=>"未识别"
        };
    }
}
