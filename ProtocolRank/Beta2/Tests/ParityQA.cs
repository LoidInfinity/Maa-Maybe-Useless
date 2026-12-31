using System.IO;
using Newtonsoft.Json.Linq;
using ProtocolRank;

internal static partial class ParityQA
{
    static void Check(bool ok,string message)
    {
        if(!ok)throw new InvalidDataException(message);
        Console.WriteLine("OK "+message);
    }
    internal static void Run(string[] args)
    {
        using var model=new Advisor(Path.GetFullPath(args[2]));
        using var reader=ShopReader.Create(args[3],args[4],Console.WriteLine)??throw new Exception("reader");
        using var player=new MaaPlayer(model,_=>{},reader);
        player.Begin(new Plan(true,"m04","band_bonus","","","",false,""));
        string lab=args[1],folder=args[5];
        var rows=new JArray();
        foreach(var r in JArray.Parse(File.ReadAllText(Path.Combine(folder,"rounds.json"))))
        {
            var frame=File.ReadAllBytes(Path.Combine(lab,(string)r[2]!,"frames",$"{(int)r[3]!:D4}.bgr"));
            var a=reader.ReadBar(frame,model.LayerNames);
            rows.Add(new JObject{["sample"]=r,["bar"]=JObject.FromObject(a)});
        }
        File.WriteAllText(Path.Combine(folder,"bar-results.json"),rows.ToString());
        Check(rows.Count==87,"recorded rest screens");
        if(args.Length>6 && args[6]=="bars")return;
        if(args.Length>6 && args[6]=="cards")
        {
            using var dst=new StreamWriter(Path.Combine(folder,"native-cards.jsonl"));
            foreach(var t in JArray.Parse(File.ReadAllText(Path.Combine(folder,"queue.json"))))
            {
                var frame=File.ReadAllBytes(Path.Combine(lab,(string)t[0]!,"frames",$"{(int)t[1]!:D4}.bgr"));
                var fields=new Dictionary<string,JObject>();
                bool success=reader.Scan(frame,(k,val)=>fields[k]=val);
                JObject shop=new(),costs=new();
                for(int i=0;i<6;i++)
                {
                    var n=fields.GetValueOrDefault("Name"+i);
                    var c=fields.GetValueOrDefault("Cost"+i);
                    var cost=c?.Value<string>("text")?.Replace("O","0").Replace("o","0");
                    if(!(c?.Value<double>("score")>=.58) || !int.TryParse(cost,out int price) || price>10)continue;
                    var name=player.CardName(frame,i,n?.Value<double>("score")>=.70?(string)n["text"]!:"",price,false);
                    costs[i.ToString()]=price;
                    if(name!="")shop[i.ToString()]=name;
                }
                dst.WriteLine(new JObject{["row"]=t,["ok"]=success,["shop"]=shop,["cost"]=costs}.ToString(Newtonsoft.Json.Formatting.None));
            }
            return;
        }
        var truth=JArray.Parse(File.ReadAllText(Path.Combine(folder,"bar-truth.json")));
        Check(rows.Count==truth.Count && rows.Zip(truth).All(pair=>
            JToken.DeepEquals(pair.First["sample"],pair.Second["sample"]) &&
            JToken.DeepEquals(pair.First["bar"]!["Active"],pair.Second["expected"])),
            "active counters on all 87 pre-combat screens");
        TestGear(lab,folder,player);
        TestMoves(folder,model);
        TestDecisions(lab,folder,player,model);
        if(args.Length>6 && args[6]=="policy")TestPolicy(folder,model);
    }
}
