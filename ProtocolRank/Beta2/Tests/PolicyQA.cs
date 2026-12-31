using System.IO;
using System.Collections;
using System.Reflection;
using Newtonsoft.Json.Linq;
using ProtocolRank;
using Cell=ProtocolRank.MaaPlayer.Place;

internal static partial class ParityQA
{
    static JArray Rows(string folder,string file)=>JArray.Parse(File.ReadAllText(Path.Combine(folder,file+".json")));
    static void TestGear(string lab,string folder,MaaPlayer player)
    {
        var images=Directory.GetDirectories(lab,"WaveN*").Select(p=>Path.Combine(p,"details"))
            .Where(Directory.Exists).SelectMany(p=>Directory.GetFiles(p,"*_GearName.bgr")).ToArray();
        var grades=images.Select(f=>MaaPlayer.GearGrade(File.ReadAllBytes(f))).ToArray();
        Console.WriteLine($"grade counts {grades.Length} gold={grades.Count(a=>a==true)} unknown={grades.Count(a=>a==null)}");
        Check(grades.Length==138 && grades.All(v=>v.HasValue) &&
            MaaPlayer.GearGrade(new byte[1280*720*3])==null,"detail grade and blank screen rejection");
        byte[] Blade(int n)=>File.ReadAllBytes(Path.Combine(lab,"WaveN09","details",$"{n:D4}_GearName.bgr"));
        Check(MaaPlayer.GearGrade(Blade(152))==false && MaaPlayer.GearGrade(Blade(210))==true,"two tiers of knife");
        byte[] Raw(int k)=>File.ReadAllBytes(Path.Combine(lab,"WaveN03","frames",$"{k:D4}.bgr"));
        Check(new[]{297,305,328,338}.All(k=>MaaPlayer.ReserveEquipmentFull(Raw(k),9,40)) &&
            !MaaPlayer.ReserveEquipmentFull(Raw(175),8,0),"two occupied equipment bars on the shifted reserve");
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(MaaPlayer);
        var unit=type.GetNestedType("Unit",BindingFlags.NonPublic)!;
        object Read(string field)=>type.GetField(field,hidden)!.GetValue(player)!;
        object? Do(string method,params object[] args)=>type.GetMethod(method,hidden)!.Invoke(player,args);
        IList board=(IList)Read("board"),bag=(IList)Read("bag");
        object New(int uid,string name,Cell? at)=>Activator.CreateInstance(unit,uid,name,4,false,at)!;
        List<MaaPlayer.Attachment> Items(object u)=>(List<MaaPlayer.Attachment>)unit.GetProperty("Items",hidden)!.GetValue(u)!;
        JObject Data(object u)=>(JObject)unit.GetMethod("Json",hidden)!.Invoke(u,null)!;
        const string knife="伊比利亚骨刺刀";
        var eyja=New(21,"艾雅法拉",new Cell(1,3,"up"));
        Items(eyja).Add(new(knife,false));board.Add(eyja);
        Do("PrepareGearReceipt",knife);
        type.GetField("inspecting",hidden)!.SetValue(player,4);
        player.OnScreen("GearName",new JObject{["text"]=knife,["score"]=.99},false,Blade(210));
        Check(Items(eyja).Count==0 && bag.Count==1 && Data(bag[0]!).Value<bool>("elite"),"fusion removes the old copy only");
        Do("FinishGear",bag[0]!,eyja,0,Blade(210));
        Check((bool)Data(eyja)["items"]![0]!["elite"]!,"advanced equipment stays advanced on board");
        var pallas=New(36,"帕拉斯",new Cell(1,1,"right"));board.Add(pallas);
        Do("FinishGear",New(42,"博士投影",null),pallas,0,Blade(210));
        Check(!Data(pallas).Value<bool>("elite") && Items(pallas).Count==1,"projection defers promotion");
        Do("ResolveProjections");
        Check(Data(board[1]!).Value<bool>("elite") && Items(board[1]!).Count==0,"projection expires next turn");
        Check(MaaPlayer.GearGrade(new byte[12])==null,"incomplete popup never classified");
    }

    static Dictionary<int,Cell> Positions(JToken rows)=>rows.ToDictionary(v=>(int)v["uid"]!,
        v=>new Cell((int)v["cell"]![0]!, (int)v["cell"]![1]!, (string)v["dir"]!));
    static bool Matches(Dictionary<int,Cell> left,Dictionary<int,Cell> right)
        =>left.Count==right.Count && left.All(p=>right.GetValueOrDefault(p.Key)==p.Value);
    static void TestMoves(string folder,Advisor model)
    {
        int corrected=0,needed=0,total=0;
        JArray log=[];
        foreach(var row in Rows(folder,"final-targets"))
        {
            int game=(int)row[0]!,round=(int)row[1]!,offset=(int)row[5]!;
            var before=Positions(row[2]!);var target=Positions(row[3]!);
            if(Matches(before,target))continue;
            var high=row[2]!.ToDictionary(x=>(int)x["uid"]!,x=>model.HighGround.Contains((string)x["name"]!));
            var tiles=row[4]!.Select(t=>new[]{(int)t[0]!, (int)t[1]!, (bool)t[2]!?1:0}).ToArray();
            HashSet<int> parked=[];
            JArray path=[];
            for(int j=0;j<22 && !Matches(before,target);j++)
            {
                var move=MaaPlayer.Shifts(before,target,tiles,offset,parked,id=>high[id],_=>true).FirstOrDefault();
                if(move==null)break;
                if(!MaaPlayer.LongDrag(move.From,move.To,offset) ||
                   before.Values.Any(c=>c.X==move.To.X && c.Y==move.To.Y))throw new Exception("unsafe drag");
                before[move.Id]=move.To;
                if(move.Buffer)parked.Add(move.Id);
                path.Add(JObject.FromObject(move));
            }
            bool exact=Matches(before,target);
            if(round>=4){needed++;if(exact)corrected++;}
            if(exact)total++;
            log.Add(new JObject{["game"]=game,["round"]=round,["complete"]=exact,["moves"]=path});
        }
        File.WriteAllText(Path.Combine(folder,"routes.json"),log.ToString());
        Console.WriteLine($"Legal ideal routes {corrected}/{needed} from R4, {total}/{log.Count} overall");
        Check(needed==24 && corrected==24,"all recorded post-opening gaps have legal paths");
    }

    static JObject Signature(JToken t)
    {
        var copy=(JObject)t.DeepClone();
        foreach(var k in new[]{"logit","index","score","value","prob"})copy.Remove(k);
        return copy;
    }
    static void TestPolicy(string folder,Advisor model)
    {
        var links=Rows(folder,"links").ToDictionary(x=>((string)x["n"]!,(int)x["frame"]!));
        int calls=0,aligned=0,link=0,match=0;
        foreach(var line in File.ReadLines(Path.Combine(folder,"control.jsonl")))
        {
            var row=JObject.Parse(line);
            var q=(JObject)row["q"]!;
            if((string?)q["op"]=="layout")
            {
                foreach(var k in new[]{"match_identical","include_current","cycle_penalty","move_penalty","turn_penalty","incremental_field","no_link"})q.Remove(k);
                var reply=model.Query("layout",MaaPlayer.LayoutInput(q));
                calls++;
                if(Matches(Positions(reply["plan"]!),Positions(row["b"]!["plan"]!)))aligned++;
            }
            else if(links.TryGetValue(((string)row["name"]!,(int)row["idx"]!),out var test))
            {
                var r=MaaPlayer.RankWithLinks(model,q,[]);
                link++;
                if(JToken.DeepEquals(Signature(r["ranked"]![0]!),Signature(test["seq"]!.Last!)))match++;
            }
        }
        Console.WriteLine($"Layout {aligned}/{calls}, links {match}/{link}");
        Check(calls==281 && aligned==calls && link==169 && match==link,"beta default parameters and link sequences");
    }
}