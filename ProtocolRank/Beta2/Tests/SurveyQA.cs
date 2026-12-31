using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using ProtocolRank;
using System.Collections;
using System.Diagnostics;

internal static partial class SurveyQA
{
    const BindingFlags Hidden=BindingFlags.NonPublic|BindingFlags.Instance;
    static object? Invoke(MaaPlayer player,string name,params object[] args)=>
        typeof(MaaPlayer).GetMethod(name,Hidden)!.Invoke(player,args);
    static object Get(MaaPlayer player,string name)=>typeof(MaaPlayer).GetField(name,Hidden)!.GetValue(player)!;
    static void Set(MaaPlayer player,string name,object? v)=>typeof(MaaPlayer).GetField(name,Hidden)!.SetValue(player,v);
    // The labelled cells are used by the test harness only. Assign distinct,
    // synthetic identities and replay a title response only after a real probe
    // request for the correct cell. This tests reconstruction, not OCR.
    static readonly Type Place=typeof(MaaPlayer).GetNestedType("Place",BindingFlags.NonPublic)!;
    static readonly Type Unit=typeof(MaaPlayer).GetNestedType("Unit",BindingFlags.NonPublic)!;
    static object Piece(int id,string name,int cell)=>Activator.CreateInstance(Unit,id,name,0,false,
        Activator.CreateInstance(Place,cell%7,cell/7,"right"))!;
    static JObject Json(object piece)=>(JObject)Unit.GetMethod("Json",Hidden)!.Invoke(piece,null)!;
    static int KeyOf(JToken a)=>(int)a["cell"]![0]!+7*(int)a["cell"]![1]!;
    static void Faults(MaaPlayer player,JObject sample,MaaPlayer.ScanResult scan,MaaPlayer.ScanResult? prev,
        string[] names,int offset,JArray log)
    {
        int[] cells=sample["truth"]!.Values<int>().Order().ToArray();
        int[] empty=scan.Cells.Select(x=>x.Key).Except(cells).Order().ToArray();
        var board=(IList)Get(player,"board");
        int j=(int)sample["j"]!,choice=cells.Length==0?0:j%cells.Length;
        var bank=(MaaPlayer.PortraitBank)Get(player,"portraits");
        int vacant=empty.Length==0?-1:empty[j%empty.Length];
        var reference=cells.Select((key,i)=>(key,i)).ToDictionary(p=>p.key,p=>p.i);
        foreach(string kind in new[]{"clean","missing","shift","extra","swap","misread"})
        {
            if(cells.Length==0 && kind!="clean" && kind!="extra" ||
               vacant<0 && kind is "shift" or "extra" ||
               kind=="swap" && (cells.Length<2 || prev==null))continue;
            Invoke(player,"ClearSurvey");
            board.Clear();((HashSet<string>)Get(player,"block")).Clear();
            ((HashSet<int>)Get(player,"uncertain")).Clear();
            ((List<string>)Get(player,"repairs")).Clear();
            Set(player,"grid",scan);Set(player,"turn",6);Set(player,"round",(int)sample["r"]!);
            Set(player,"serial",100);Set(player,"effectiveSlots",8-cells.Length);Set(player,"handOffset",offset);
            int second=cells.Length==0?0:(choice+1)%cells.Length;
            for(int i=0;i<cells.Length;i++)
            {
                if(kind=="missing" && i==choice)continue;
                int cell=cells[i];
                if(kind=="shift" && i==choice)cell=vacant;
                if(kind=="swap")cell=cells[i==choice?second:i==second?choice:i];
                board.Add(Piece(i+1,names[i],cell));
                if(prev!=null)
                    bank.Learn(i+1,names[i],"right",false,prev.Cells.Single(p=>p.Key==cells[i]).Print,true);
            }
            if(kind=="extra")board.Add(Piece(77,names[^1],vacant));
            int taps=0;
            if(kind=="misread")
            {
                for(int t=0;t<2;t++)
                {
                    var u=board[choice]!;
                    if(Invoke(player,"ProbeCell",u,Unit.GetProperty("At")!.GetValue(u)!)==null)
                        throw new Exception($"missing probe {j}, {t}, {names[choice]}, {names[^1]}, {Json(u)}");
                    string? response=player.OnScreen("BoardName",new JObject{["score"]=.99,["text"]=names[^1]},false);
                    if(t==0 && ((IDictionary)Get(player,"firstTitle")).Count==0)
                        throw new Exception($"title missing {response} {Get(player,"handOffset")} {names[^1]} {Json(u)}");
                    taps++;
                }
            }
            else for(int n=0;n<10;n++)
            {
                var task=(string?)Invoke(player,"CheckGrid");
                if(task==null)break;
                if(task=="Look")continue;
                if(!task.StartsWith("InspectCell"))throw new Exception(task);
                int key=(task[11]-'0')+7*(task[12]-'0');
                if(reference.TryGetValue(key,out int i))
                    player.OnScreen("BoardName",new JObject{["score"]=.99,["text"]=names[i]},false);
                else player.OnScreen("NoBoard",null,false);
                taps++;
            }
            var end=board.Cast<object>().Select(Json).ToArray();
            bool wrong=end.Any(u=>!reference.TryGetValue(KeyOf(u),out int i) || names[i]!=(string)u["name"]! ||
                ((int)u["uid"]! !=i+1 && (kind!="missing" || i!=choice)));
            bool ok=!wrong && end.Length==cells.Length &&
                end.Select(KeyOf).Distinct().Count()==cells.Length && !(bool)Get(player,"unsure");
            if(kind=="misread")ok&=((HashSet<int>)Get(player,"uncertain")).Contains(choice+1);
            if(!ok && kind=="clean")
                Console.WriteLine($"Unexpected {j} "+string.Join(",",scan.Occupants.Select(s=>$"{s.Key} {bank.Match(s.Print)} self={bank.Cost(reference.GetValueOrDefault(s.Key)+1,s.Print)}")));
            if(!ok && kind=="swap")
                Console.WriteLine($"swap {j} "+string.Join(",",new[]{choice,second}.SelectMany(i=>new[]{choice,second}.Select(t=>bank.Cost(i+1,scan.Cells.Single(c=>c.Key==cells[t]).Print)))));
            log.Add(new JObject{["kind"]=kind,["game"]=sample["game"],["frame"]=j,["ok"]=ok,["taps"]=taps,
                ["prior"]=prev!=null,["wrong"]=wrong,["corrections"]=new JArray((List<string>)Get(player,"repairs")),
                ["spare"]=vacant,["chosen"]=choice});
        }
        board.Clear();
        Invoke(player,"ClearSurvey");
    }
    internal static void Summon(string folder,MaaPlayer player,Advisor model)
    {
        var rows=File.ReadLines(Path.Combine(folder,"actions.jsonl")).Select(JObject.Parse).ToList();
        var state=rows.Single(r=>(int)r["index"]! ==72 && (string?)r["kind"]=="step")["data"]!;
        var title=(JObject)rows.Single(r=>(int)r["index"]! ==75 && (string?)r["kind"]=="step")["data"]!["raw"]!["BoardName"]!;
        byte[] Frame(int i)=>File.ReadAllBytes(Path.Combine(folder,"frames",$"{i:0000}.bgr"));
        foreach(bool valid in new[]{false,true})
        {
            player.Begin(new Plan(true,"m03","band_bonus","炎,维多利亚,萨尔贡,谢拉格,乌萨斯","假想敌：鳍","",false,""));
            var board=(IList)Get(player,"board");var bench=(IList)Get(player,"bench");
            foreach(var u in state["board"]!)board.Add(Piece((int)u["uid"]!, (string)u["name"]!,KeyOf(u)));
            var owner=Activator.CreateInstance(Unit,17,"Mon3tr",9,false,null)!;
            bench.Add(owner);
            var cell=Activator.CreateInstance(Place,5,1,"down");
            var receipt=Activator.CreateInstance(typeof(MaaPlayer).GetNestedType("ActionReceipt",BindingFlags.NonPublic)!,
                "field17",6,1,new HashSet<int>{7,8,9},null,owner,cell);
            Set(player,"round",7);Set(player,"turn",6);Set(player,"effectiveSlots",0);
            Set(player,"pending",receipt);Set(player,"landingScore",MaaPlayer.BoardBadge(Frame(72),5,1,0));
            ((MaaPlayer.GridScanner)Get(player,"scanner")).CaptureEmpty(Frame(0),model.Tiles["m03"],0);
            var emptyStore=Activator.CreateInstance(typeof(List<>).MakeGenericType(typeof(MaaPlayer).GetNestedType("Stock",BindingFlags.NonPublic)!))!;
            string? Step(int i)
            {
                var frame=Frame(i);
                Invoke(player,"Reconcile",emptyStore,MaaPlayer.Occupied(frame,0),6,0,frame);
                Invoke(player,"SampleBoard",frame,model.Tiles["m03"],0);
                return (string?)Invoke(player,"ReviewBoard",frame,0);
            }
            if(Step(73)!="Look" || Step(74)!="InspectCell51")throw new Exception("deployment must be verified");
            player.OnScreen("BoardName",valid?title:new JObject{["score"]=.99,["text"]="卡达"},false);
            Step(75);
            var summons=(Dictionary<int,int>)Get(player,"summons");
            if(valid ? board.Count!=8 || bench.Contains(owner) || summons.GetValueOrDefault(9)!=17 ||
                !(bool)Invoke(player,"MatchesBoard")! : board.Count!=7 || !bench.Contains(owner) || summons.ContainsKey(9))
                throw new Exception("summoner receipt mismatch");
            Console.WriteLine("OK same-slot token at weak badge, title match="+valid);
        }
    }
    internal static void Ties(string folder,MaaPlayer player,Advisor model)
    {
        byte[] Frame(int i)=>File.ReadAllBytes(Path.Combine(folder,"frames",$"{i:0000}.bgr"));
        var state=File.ReadLines(Path.Combine(folder,"actions.jsonl")).Select(JObject.Parse)
            .Single(r=>(int)r["index"]! ==257 && (string?)r["kind"]=="step")["data"]!;
        foreach(bool clear in new[]{false,true})
        {
            player.Begin(new Plan(false,"m10","band_bonus","","","",false,""));
            var board=(IList)Get(player,"board");
            foreach(var u in state["board"]!)board.Add(Piece((int)u["uid"]!, (string)u["name"]!,KeyOf(u)));
            Set(player,"turn",19);Set(player,"round",13);Set(player,"effectiveSlots",0);
            var scanner=(MaaPlayer.GridScanner)Get(player,"scanner");
            scanner.CaptureEmpty(Frame(0),model.Tiles["m10"],0);
            string? Probe(int n)
            {
                var raw=Frame(n);
                Set(player,"grid",scanner.Measure(raw,0,8));
                return (string?)Invoke(player,"ReviewBoard",raw,0);
            }
            if(Probe(258)!="Look" || Probe(259)!="InspectCell00")throw new Exception("ambiguous cell was not inspected");
            player.OnScreen(clear?"BoardName":"NoBoard",clear?new JObject{["score"]=.99,["text"]="陨星"}:null,false);
            Probe(260);
            if((bool)Invoke(player,"MatchesBoard")! !=clear)throw new Exception("unconfirmed ambiguous mask");
            if(clear && (Probe(265)!=null || !(bool)Invoke(player,"MatchesBoard")!))throw new Exception("tie changed confirmed position");
            Console.WriteLine("OK near tie on back row, title confirmed="+clear);
        }
    }
    internal static void Trades(string folder,MaaPlayer player,Advisor model)
    {
        void Expect(bool ok,string detail)
        {
            if(!ok)throw new Exception(detail);
            Console.WriteLine("OK "+detail);
        }
        var trace=File.ReadLines(Path.Combine(folder,"actions.jsonl")).Select(JObject.Parse)
            .Single(r=>(int)r["index"]! ==265 && (string?)r["kind"]=="query" && (string?)r["data"]!["request"]!["op"]=="rank");
        var q=(JObject)trace["data"]!["request"]!;
        var frame=File.ReadAllBytes(Path.Combine(folder,"frames","0265.bgr"));
        player.Begin(new Plan(true,"m05","band_bonus",string.Join(",",q["bans"]!),"盐风主教昆图斯","",false,""));
        var board=(IList)Get(player,"board");
        var bench=(IList)Get(player,"bench");
        foreach(var key in new[]{"board","bench"})
        foreach(var a in q[key]!)
        {
            var unit=Activator.CreateInstance(Unit,(int)a["uid"]!,(string)a["name"]!, (int?)a["slot"]??0,(bool)a["elite"]!,
                a["cell"]==null?null:Activator.CreateInstance(Place,KeyOf(a)%7,KeyOf(a)/7,(string)a["dir"]!))!;
            foreach(var g in a["items"]!)((List<string>)Unit.GetProperty("Items",Hidden)!.GetValue(unit)!).Add((string)g["name"]!);
            (key=="board"?board:bench).Add(unit);
        }
        Set(player,"handOffset",40);Set(player,"round",14);Set(player,"turn",20);
        var occupied=MaaPlayer.Occupied(frame,40);
        var gear=MaaPlayer.GearSlots(frame,40);
        Expect(gear.Count==0 && occupied.Contains(2),"verify shop and reserve on original round 14 frame");
        var orders=trace["data"]!["response"]!["ranked"]!;
        string? Remove(int i)=>(string?)Invoke(player,"RemovePiece",orders[i]!,"sell",occupied,3,0,false,frame);
        Expect(Remove(0)=="Retire21_Right","first choice equipped 折光 instead of 遥");
        Expect(Remove(1)=="Sell2_Right","equipped reserve sale");
        Expect(!MaaPlayer.CanReturnGear(2,[0,1,2,3]) && MaaPlayer.CanReturnGear(2,[0,2,4]) &&
               !MaaPlayer.CanReturnGear(1,[0,1,2,3,4]),"return capacity uses occupied slots including unknowns");
        var bag=(IList)Get(player,"bag");
        bag.Add(Activator.CreateInstance(Unit,120,"精准狙击镜",3,false,null));
        Expect((string?)Invoke(player,"Wear",120,68,new HashSet<int>{3},occupied)=="EquipReserve31_Right","equip reserve by visible slot");
        Expect(Invoke(player,"Wear",120,68,new HashSet<int>{3},new HashSet<int>())==null,"do not equip missing reserve");
        var haruka=bench.Cast<object>().Single(u=>(int)Json(u)["uid"]! ==68);
        var sold=board.Cast<object>().Single(u=>(int)Json(u)["uid"]! ==9);
        bool Keep(object u)=>(bool)Invoke(player,"KeepForQuintus",u)!;
        var store=Activator.CreateInstance(typeof(List<>).MakeGenericType(typeof(MaaPlayer)
            .GetNestedType("Stock",BindingFlags.NonPublic)!))!;
        JObject? Priority(JToken ranking,int left)=>(JObject?)Invoke(player,"QuintusChoice",ranking,store,false,false,occupied,left,3);
        Expect(Keep(haruka) && !Keep(sold),"protect only required support before the Quintus fight");
        Expect(Priority(orders,0)?.Value<string>("kind")=="bench","choose reversible recall on a full board");
        board.Remove(sold);
        var fields=JArray.Parse("[{kind:'end'},{kind:'field',uid:68}]");
        Expect(Priority(fields,1)?.Value<int>("uid")==68,"prefer offered deployment before ending");
        var third=Piece(131,"夜莺",9);
        board.Add(third);
        Expect(!Keep(haruka) && Keep(third) && Priority(fields,0)==null,"three on board suffice");
        board.Remove(third);board.Add(sold);
        Set(player,"round",13);
        Expect(!Keep(haruka) && Priority(orders,0)==null,"no override outside boss round");
        Set(player,"round",14);
        Set(player,"plan",new Plan(true,"m05","band_bonus","","矩兽","",false,""));
        Expect(!Keep(haruka) && Priority(orders,0)==null,"other bosses keep model order");
        Invoke(player,"SaleConfirmed",sold);
        Expect(bag.Count==0 && !board.Contains(sold),"invalidate stale item ids on sale");
        bool Wait(params int[] slots)=>(bool)Invoke(player,"WaitForReturns",new HashSet<int>(slots))!;
        Expect(Wait() && Wait(4) && Wait(3,4) && !Wait(3,4),"return wait tolerates asynchronous arrival");
        Invoke(player,"SaleConfirmed",sold);
        Expect(Wait(2) && !Wait(2),"merged return never invents extra copies");
        player.Begin(new Plan(true,"m05","band_bonus","","","",false,""));
    }
    internal static void Mimic(string folder,MaaPlayer player,Advisor model)
    {
        var trace=File.ReadLines(Path.Combine(folder,"actions.jsonl")).Select(JObject.Parse)
            .Single(r=>(int)r["index"]! ==181 && (string?)r["kind"]=="query" && (string?)r["data"]!["request"]!["op"]=="rank");
        var state=trace["data"]!["request"]!;
        byte[] Frame(int i)=>File.ReadAllBytes(Path.Combine(folder,"frames",$"{i:0000}.bgr"));
        player.Begin(new Plan(true,"m05","band_bonus",string.Join(",",state["bans"]!),"盐风主教昆图斯","",false,""));
        var board=(IList)Get(player,"board");
        foreach(var a in state["board"]!)
        {
            var unit=Activator.CreateInstance(Unit,(int)a["uid"]!,(string)a["name"]!,0,(bool)a["elite"]!,
                Activator.CreateInstance(Place,(int)a["cell"]![0]!, (int)a["cell"]![1]!, (string)a["dir"]!))!;
            foreach(var g in a["items"]!)((List<string>)Unit.GetProperty("Items",Hidden)!.GetValue(unit)!).Add((string)g["name"]!);
            board.Add(unit);
        }
        var worn=typeof(MaaPlayer).GetField("worn",Hidden)!;
        var effect=Activator.CreateInstance(Unit,45,"拟态物质",4,false,null);
        var owner=board.Cast<object>().Single(u=>(int)Json(u)["uid"]! ==28);
        worn.SetValue(player,Activator.CreateInstance(Nullable.GetUnderlyingType(worn.FieldType)!,effect,owner));
        ((MaaPlayer.GridScanner)Get(player,"scanner")).CaptureEmpty(Frame(0),model.Tiles["m05"],0);
        Set(player,"round",11);Set(player,"level",5);Set(player,"serial",100);
        JObject? last=null;
        player.ObserveStep=(s,_)=>last=s;
        var hold=player.Quick(Frame(181));
        if(board.Count!=8 || board.Cast<object>().Any(u=>(string)Json(u)["name"]! =="隐德来希" && (bool)Json(u)["elite"]!))
            throw new Exception("false merge before consumption");
        // Replay the exact worn receipt (the earlier frame was a negative control).
        worn.SetValue(player,Activator.CreateInstance(Nullable.GetUnderlyingType(worn.FieldType)!,effect,owner));
        Set(player,"pending",null);
        player.Quick(Frame(182));
        var survivors=board.Cast<object>().Select(Json).Where(u=>(string)u["name"]! =="隐德来希").ToArray();
        if(board.Count!=7 || survivors.Length!=1 || KeyOf(survivors[0])!=11 || !(bool)survivors[0]["elite"]! ||
            survivors[0]["items"]!.Count()!=2 || last?["vision"]?["repairs"]?.Count()!=1)
            throw new Exception("mimic did not produce one confirmed elite "+last?["vision"]);
        Console.WriteLine("OK item-triggered promotion and preserved both items, no early consumption "+hold);
    }
    internal static void Run(string[] args)
    {
        var lab=Path.GetFullPath(args[1]);
        var dir=Path.GetFullPath(args[2]);
        using var model=new Advisor(Path.GetFullPath(args[3]));
        using var reader=ShopReader.Create(args[4],args[5],Console.WriteLine)??throw new Exception("MAA model unavailable");
        using var player=new MaaPlayer(model,_=>{},reader);
        player.Begin(new Plan(false,"m04","band_bonus","","矩兽","",false,""));
        bool pool=args.Length>6 && args[6]=="pool";
        if(!pool && File.Exists(Path.Combine(dir,"titles.json")))
        {
            JArray titles=JArray.Parse(File.ReadAllText(Path.Combine(dir,"titles.json")));
            foreach(JObject a in titles)
            {
                var raw=(JObject)a["raw"]!;
                var native=MaaPlayer.FieldName(raw,model.Names);
                var secondary=native==null?reader.Detail(File.ReadAllBytes((string)a["path"]!),model.Names):null;
                a["got"]=native??MaaPlayer.FieldName(secondary,model.Names)??"?";
                a["fallback"]=secondary!=null;
            }
            File.WriteAllText(Path.Combine(dir,"name-result.json"),titles.ToString());
        }

        byte[] Frame(string folder,int j)=>File.ReadAllBytes(Path.Combine(lab,folder,"frames",$"{j:0000}.bgr"));
        var all=JArray.Parse(File.ReadAllText(Path.Combine(dir,pool?"pool.json":"survey.json")));
        JArray faults=[];
        string[] names=model.Names.Order(StringComparer.Ordinal).Take(14).ToArray();
        List<double> elapsed=[];
        var output=new JArray();
        string prior="";
        var scanner=new MaaPlayer.GridScanner();
        var cache=Path.Combine(dir,pool?"rawpool.json":"scans.json");
        var inputs=File.Exists(cache)?JObject.Parse(File.ReadAllText(cache)):new JObject();
        foreach(JObject sample in all)
        {
            var map=(string)sample["stage"]!;
            int j=(int)sample["j"]!;
            var game=(string)sample["game"]!;
            string key=$"{game}/{j}";
            var image=Frame(game,j);
            if(prior!=map+game)
            {
                scanner.CaptureEmpty(Frame((string)sample["baseline"]!,0),model.Tiles[map],0);
                prior=map+game;
            }
            if(inputs[key] is not JObject raw)
            {
                raw=new JObject();
                if(!reader.Scan(image,(k,v)=>raw[k]=v))Console.WriteLine("unreadable panel "+key);
                inputs[key]=raw;
                if(inputs.Count%125==0)File.WriteAllText(cache,inputs.ToString());
            }
            player.OnScreen("Shop",null,false);
            foreach(var p in raw.Properties())player.OnScreen(p.Name,(JObject)p.Value,false);
            var values=(Dictionary<string,string>)Get(player,"values");
            int slots=int.TryParse(values.GetValueOrDefault("Slots"),out int n)?n:-1;
            Set(player,"round",(int)sample["r"]!);
            int dx=(int)Invoke(player,"Camera",image)!;
            var start=Stopwatch.StartNew();
            var result=scanner.Measure(image,dx,slots<0?-1:8-slots);
            start.Stop();elapsed.Add(start.Elapsed.TotalMilliseconds);
            var row=new JObject{["game"]=game,["frame"]=j,["round"]=sample["r"],["slots"]=slots,["camera"]=dx,["valid"]=result.Reliable,
                ["gap"]=result.Gap,["pred"]=new JArray(result.Occupants.Select(s=>s.Key)),["truth"]=sample["truth"],
                ["scores"]=new JArray(result.Cells.Select(s=>new JArray(s.Key,s.Score,s.Delta,s.Badge,s.Arrow)))};
            output.Add(row);
            if(!pool)
            {
                var previous=sample["reference"]?.Value<int>() is int h?
                    scanner.Measure(Frame(game,h),dx,8-slots):null;
                Faults(player,sample,result,previous,names,dx,faults);
            }
        }
        if(!pool)File.WriteAllText(Path.Combine(dir,"faults.json"),faults.ToString());
        File.WriteAllText(cache,inputs.ToString());
        File.WriteAllText(Path.Combine(dir,pool?"pool-result.json":"results.json"),output.ToString());
        Console.WriteLine($"Scanned {elapsed.Count}. Median {elapsed.Order().ElementAt(elapsed.Count/2):F2} ms p95 {elapsed.Order().ElementAt(elapsed.Count*95/100):F2} ms");
    }
}
