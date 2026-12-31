using System.IO;
using System.Collections;
using System.Reflection;
using Newtonsoft.Json.Linq;
using ProtocolRank;

internal static partial class ParityQA
{
    // Restore the observed roster and counters without replaying the earlier game.
    // The real OCR, shop indexing, AlphaArk rank loop and action dispatch run here.
    static void TestDecisions(string lab,string folder,MaaPlayer player,Advisor ai)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(MaaPlayer);
        object Get(string k)=>type.GetField(k,flags)!.GetValue(player)!;
        void Set(string k,object value)=>type.GetField(k,flags)!.SetValue(player,value);
        void Do(string k,params object[] values)=>type.GetMethod(k,flags)!.Invoke(player,values);
        var unit=type.GetNestedType("Unit",BindingFlags.NonPublic)!;
        var report=new JArray();
        foreach(var d in Rows(folder,"proof"))
        {
            var path=(string)d["source"]!;
            bool knife=path.EndsWith("/0210.bgr")||path.EndsWith("/0224.bgr");
            var q=(JObject)d["before"]!;
            var boss=ai.Bosses.SingleOrDefault(e=>e.Value==(string?)q["boss"]).Key??"";
            player.Begin(new Plan(true,(string)q["map"]!,"band_bonus",string.Join(',',q["bans"]!.Values<string>()),boss,"",false,""));
            foreach(var side in new[]{"board","bench","bag"})
            {
                if(side=="bag" && knife)continue;
                foreach(var u in q[side]!)
                {
                    var pos=u["cell"] is {} c?new MaaPlayer.Place((int)c[0]!, (int)c[1]!, (string)u["dir"]!):null;
                    var v=Activator.CreateInstance(unit,(int)u["uid"]!, (string)u["name"]!,u.Value<int>("slot"),(bool)u["elite"]!,pos)!;
                    var items=(List<MaaPlayer.Attachment>)unit.GetProperty("Items",flags)!.GetValue(v)!;
                    foreach(var g in u["items"]!)items.Add(new((string)g["name"]!,g.Value<bool>("elite")));
                    ((IList)Get(side)).Add(v);
                }
            }
            // The recorded reserve slots held Roberta summons. They were
            // non-tradeable, and were never operators to inspect.
            var owners=q["board"]!.Where(x=>ai.Summoners.Contains((string)x["name"]!)).Select(x=>(int)x["uid"]!).ToArray();
            foreach(var (slot,id) in q["unknown_bench"]!.Values<int>().Zip(owners))
                ((Dictionary<int,int>)Get("summons"))[slot]=id;
            foreach(var k in new[]{"buys","sells","refreshes","level","round"})Set(k,(int)q[k]!);
            foreach(var k in new[]{"fielded","benched"})((HashSet<int>)Get(k)).UnionWith(q[k]!.Values<int>());
            Set("confirmed",(int)q["steps"]!);Set("capacity",(int)q["cap"]!);Set("turn",1);Set("previousHp",(int)q["hp"]!);
            if(knife)
            {
                Set("serial",50);
                Do("PrepareGearReceipt","伊比利亚骨刺刀");Set("inspecting",4);
                player.OnScreen("GearName",new JObject{["text"]="伊比利亚骨刺刀",["score"]=.99},false,
                    File.ReadAllBytes(Path.Combine(lab,"WaveN09/details/0210_GearName.bgr")));
            }
            if((int)q["round"]! ==15)Do("ResolveProjections");
            var trace=new JArray();
            ai.ObserveQuery=(req,res)=>{if((string?)req["op"]=="rank")trace.Add(new JObject{["q"]=req,["top"]=res["ranked"]![0]});};
            var action=player.Quick(File.ReadAllBytes(Path.Combine(lab,path)));
            ai.ObserveQuery=null;
            report.Add(new JObject{["source"]=path,["action"]=action,["trace"]=trace});
            Console.WriteLine(path+" "+action+" "+string.Join(" ",trace.Select(x=>(string?)x["top"]!["kind"])));
        }
        File.WriteAllText(Path.Combine(folder,"dispatch.json"),report.ToString());
        var expected=Rows(folder,"proof");
        Check(report.Count==9 && report.Zip(expected).All(t=>
            t.First["trace"]?.Last?["top"] is {} actual &&
            JToken.DeepEquals(Signature(actual),Signature(t.Second["changed"]![0]!))),
            "nine corrected decisions from captured shop pixels and restored rosters");
        Check(report.Any(t=>(string?)t["action"]=="Buy2" && t["trace"]!.Count()==2 &&
            (string?)t["trace"]![0]!["top"]!["kind"]=="link") &&
            report.Count(t=>(string?)t["action"]=="Equip413")==2,"promotion purchase and two blade dispatches");
    }
}