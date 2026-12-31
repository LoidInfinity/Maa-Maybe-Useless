using System.Collections;
using System.IO;
using System.Reflection;
using MaaWpfGui.Main;
using MaaWpfGui.Models;
using MaaWpfGui.Constants.Enums;
using Newtonsoft.Json.Linq;
using ProtocolRank;

internal static partial class SurveyQA
{
    // Local fixtures from the first crossover. Names supplied for new probes
    // are scripted responses. Geometry, pixels and prior actions are recorded.
    internal static void Cross(string[] args)
    {
        using var model=new Advisor(Path.GetFullPath(args[2]));
        using var reader=ShopReader.Create(args[3],args[4],Console.WriteLine)??throw new Exception("reader");
        using var player=new MaaPlayer(model,Console.WriteLine,reader);
        static void Check(bool ok,string s){if(!ok)throw new Exception(s);Console.WriteLine("OK "+s);}
        static JObject Title(string s)=>new(){["text"]=s,["score"]=.99};
        object GetP(string k)=>Get(player,k);
        object? Do(string k,params object[] a)=>Invoke(player,k,a);
        void Put(string k,object? a)=>Set(player,k,a);
        var board=(IList)GetP("board");var bench=(IList)GetP("bench");
        string loc="";string map="";JObject[] data=[];
        var blankShop=Activator.CreateInstance(typeof(List<>).MakeGenericType(typeof(MaaPlayer).GetNestedType("Stock",BindingFlags.NonPublic)!))!;
        string group="CrossN";
        byte[] Frame(int i,string? alt=null)=>File.ReadAllBytes(Path.Combine(args[1],group+(alt??loc),"frames",$"{i:D4}.bgr"));
        object At(int k)=>Activator.CreateInstance(Place,k%7,k/7,"right")!;
        void Load(string name,int index)
        {
            loc=name;map=name.StartsWith("03")?"m11":name.StartsWith("11")?"m03":"m09";
            if(group=="WaveN")map=name=="05"?"m02":name=="03"?"m04":"m03";
            data=File.ReadLines(Path.Combine(args[1],group+name,"actions.jsonl")).Select(JObject.Parse)
                .Where(x=>(string?)x["kind"]=="step").Select(x=>(JObject)x["data"]!).ToArray();
            player.Begin(new Plan(true,map,"band_bonus","","","",false,""));
            var d=data[index];
            foreach(string s in new[]{"board","bench"})
            foreach(var u in d[s]!)
            {
                object? pos=s=="board"?Activator.CreateInstance(Place,(int)u["cell"]![0]!, (int)u["cell"]![1]!, (string)u["dir"]!):null;
                var p=Activator.CreateInstance(Unit,(int)u["uid"]!, (string)u["name"]!,u.Value<int>("slot"),(bool)u["elite"]!,pos)!;
                foreach(var item in u["items"]!)((List<MaaPlayer.Attachment>)Unit.GetProperty("Items",Hidden)!.GetValue(p)!).Add(new((string)item["name"]!, item.Value<bool>("elite")));
                ((IList)GetP(s)).Add(p);
                if(pos!=null && d["verified"]!.Values<int>().Contains((int)u["uid"]!))
                    ((IDictionary)GetP("checkedCells"))[(int)u["uid"]!]=pos;
            }
            foreach(string f in new[]{"turn","round","level","capacity","effectiveSlots"})Put(f,(int)d[f]!);
            Put("handOffset",(int)d["offset"]!);Put("serial",100);
            ((MaaPlayer.GridScanner)GetP("scanner")).CaptureEmpty(Frame(0,name[..2]),model.Tiles[map],0);
            ((HashSet<int>)GetP("uncertain")).UnionWith(d["uncertain"]!.Values<int>());
        }
        object ById(IList list,int id)=>list.Cast<object>().Single(x=>(int)Json(x)["uid"]! ==id);
        void Pending(int index,int id,int target)
        {
            var d=data[index];var f=Frame(index);int o=(int)d["offset"]!;
            var p=ById(target<0?board:bench,id);int source=target<0?KeyOf(Json(p)):target;
            var point=At(source);
            var sample=typeof(MaaPlayer).GetMethod("Sample",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[f,point,o]);
            Put(target<0?"salePixels":"landingBefore",sample);
            Put(target<0?"saleBadge":"landingScore",MaaPlayer.BoardBadge(f,source%7,source/7,o));
            if(target>=0){Do("BeforeField",f,p);Do("SnapshotOpen",f,model.Tiles[map]);}
            Put("pending",Activator.CreateInstance(typeof(MaaPlayer).GetNestedType("ActionReceipt",BindingFlags.NonPublic)!,
                (target<0?"sell":"field")+id,(int)d["gold"]!,(int)d["effectiveSlots"]!,MaaPlayer.Occupied(f,o),null,p,target<0?null:point));
        }
        string? Scan(int i)
        {
            var f=Frame(i);int slots=(int)data[i]["effectiveSlots"]!;
            Put("effectiveSlots",slots);
            var hand=MaaPlayer.Occupied(f,(int)GetP("handOffset"));
            Do("Reconcile",blankShop,hand,(int)data[i]["gold"]!,slots,f);
            Do("SampleBoard",f,model.Tiles[map],slots);
            if(GetP("exchange")!=null && Do("ReviewExchange",slots,hand) is string op)return op;
            return (string?)Do("ReviewBoard",f,slots);
        }
        foreach(bool valid in new[]{false,true})
        {
            Load("03",28);Pending(28,7,10);
            Check(Scan(31)=="InspectUnit9","reserve portrait changed at constant count");
            player.OnScreen("UnitName",Title("霜叶"),false);
            Check(Scan(31)=="InspectCell41","inspect the changed field cell");
            player.OnScreen("BoardName",Title(valid?"承曦格雷伊":"空弦"),false);Scan(31);
            Check((board.Cast<object>().Any(u=>(int)Json(u)["uid"]! ==7)==valid) &&
                (valid?KeyOf(Json(ById(board,7)))==11 && (int)Json(ById(bench,4))["slot"]! ==9:
                    ((HashSet<int>)GetP("uncertain")).IsSupersetOf([4,7])),"exchange corroboration "+valid);
        }
        Load("03",42);Pending(42,14,22);
        Check(Scan(43)=="Look" && Scan(44)=="InspectCell23","duplicate displaced to adjacent cell");
        player.OnScreen("BoardName",(JObject)data[45]["raw"]!["BoardName"]!,false);Scan(45);
        Check(KeyOf(Json(ById(board,14)))==23 && KeyOf(Json(ById(board,3)))==18 && (bool)Do("MatchesBoard")!,"two mirror copies distinct");
        Load("03a",123);Pending(123,24,8);
        Check(Scan(124)=="Look" && Scan(125)=="InspectCell21","displaced landing");
        player.OnScreen("BoardName",(JObject)data[126]["raw"]!["BoardName"]!,false);
        Check(Scan(126)=="InspectCell33","do not guess a displaced owner");
        player.OnScreen("BoardName",Title("空弦"),false);Scan(127);
        Check(KeyOf(Json(ById(board,24)))==24 && KeyOf(Json(ById(board,1)))==9 && (bool)Do("MatchesBoard")!,"pair and equipment preserved");
        Load("03b",23);Pending(23,31,-1);
        Check(Scan(24)=="Look" && Scan(25)=="InspectCell13","late repair after turn 46");
        player.OnScreen("NoBoard",null,false);Scan(26);
        Check(board.Count==6 && (bool)Do("MatchesBoard")! && (int)GetP("sells")==0,"absence without a gold receipt is not a confirmed sale");
        Load("11",106);Pending(106,10,-1);
        Check(!(bool)Do("Vacated",Frame(106),At(4))!,"unchanged covered cell is not empty");
        Put("receiptRetries",2);
        var values=(Dictionary<string,string>)GetP("values");
        foreach(var p in ((JObject)data[109]["ocr"]!).Properties())values[p.Name]=(string)p.Value!;
        var action=player.Decide(Frame(109));
        Check(board.Count==7 && (int)GetP("effectiveSlots")==1 && (int)GetP("sells")==1 &&
            !board.Cast<object>().Any(p=>(int)Json(p)["uid"]! ==10),"covered top row sale with lagging slot count");
        foreach(var (n,i) in new[]{("11a",1),("11b",10),("11f",18),("11h",47),("11i",11)})
        {
            Load(n,i);
            for(int k=0;k<5;k++)
            {
                var task=Scan(i);
                if(task==null)break;
                if(task=="Look")continue;
                if(task!="InspectCell51")throw new Exception(n+" unexpected "+task);
                player.OnScreen("BoardName",Title("艾雅法拉"),false);
            }
            Check((bool)Do("MatchesBoard")! && !(bool)GetP("unsure") && KeyOf(Json(ById(board,22)))==12,"overlay "+n);
        }
        Load("09",266);var image=Frame(266);
        Do("SampleBoard",image,model.Tiles[map],0);
        Put("planned",true);
        ((IDictionary)GetP("goals"))[17]=At(9);
        string? Finish()=>(string?)Do("Finish",image,model.Tiles[map],0,0,MaaPlayer.Occupied(image,40));
        Check(Finish()=="InspectCell40_Right","boss HUD must require a title");
        player.OnScreen("BoardName",Title("华法琳"),false);
        Check(Finish()=="Position4021_Right","execute the previously skipped R15 move");
        if(args.Length<6 || args[5]!="wave")return;
        group="WaveN";
        foreach(var (n,index,id,src,dst,other) in new[]{("05",316,26,9,3,54),("11",44,3,15,12,1)})
        foreach(bool correct in new[]{false,true})
        {
            Load(n,index);
            int offset=(int)GetP("handOffset");
            var before=Frame(index);var after=Frame(index+1);
            var obj=ById(board,id);
            var items=Json(obj)["items"]!;
            var peer=Json(ById(board,other));
            object Crop(int k)=>typeof(MaaPlayer).GetMethod("Sample",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[before,At(k),offset])!;
            Put("fromPixels",Crop(src));Put("toPixels",Crop(dst));
            Do("ConfirmPosition",after,obj,At(dst),true);
            Check(Scan(index+1)=="Look" && Scan(index+2)!.StartsWith("InspectCell"),"recheck displaced duplicate "+n);
            player.OnScreen("BoardName",(JObject)data[index+3]["raw"]!["BoardName"]!,false);
            Check(Scan(index+3)!.StartsWith("InspectCell") && KeyOf(Json(ById(board,id)))==src,"one title insufficient "+n);
            player.OnScreen("BoardName",correct?(JObject)data[index+4]["raw"]!["BoardName"]!:Title("真理"),false);
            Scan(index+4);
            Check(KeyOf(Json(ById(board,id)))==(correct?dst:src) && JToken.DeepEquals(peer,Json(ById(board,other))) &&
                  JToken.DeepEquals(items,Json(ById(board,id))["items"]) && (bool)Do("MatchesBoard")! ==correct,
                  "UID and items unchanged after duplicate position "+n+" valid="+correct);
        }
        Load("03",338);
        var gear=Activator.CreateInstance(Unit,109,"拟态物质",3,false,null)!;
        var holder=ById(bench,59);
        var wornType=typeof(MaaPlayer).GetField("worn",Hidden)!.FieldType;
        Put("worn",Activator.CreateInstance(Nullable.GetUnderlyingType(wornType)!,gear,holder));
        Check(player.OnScreen("Collapsed",Title("展开"),false)=="CheckReplace","check overlay before expand");
        Check(player.OnScreen("ReplaceClose",null,false)=="Look" && GetP("worn")==null &&
            ((HashSet<string>)GetP("block")).IsSupersetOf(["equip109","gearFull59"]),"dismiss replacement and protect items");
        Check(player.OnScreen("CheckInDate",null,true)=="GoCheckInDate" &&
            player.OnScreen("CheckInDate",null,false)=="","check-in recovery only");
        var queued=new List<string>();
        var flow=new Run(task=>{queued.Add(task);return queued.Count;},()=>null,Console.WriteLine,player,()=>false,()=>true);
        void Seen(string task,string text="")
        {
            var msg=new JObject{["taskid"]=flow.Current,["taskchain"]="Custom",["subtask"]="ProcessTask",
                ["details"]=new JObject{["task"]="MMURank"+task,["result"]=Title(text)}};
            flow.Receive(AsstMsg.SubTaskStart,msg.ToObject<AsstSubTaskMsg>()!);
        }
        flow.Begin();
        typeof(Run).GetField("playing",Hidden)!.SetValue(flow,true);
        typeof(Run).GetMethod("Queue",Hidden)!.Invoke(flow,["MMURankPlayRollNow"]);
        int owner=flow.Current;
        Seen("PlayRollFast");
        Check(queued[^1]=="MMURankPlayRollFast" && flow.Current==owner,"refresh retains its own read-only successor");
        Seen("Network","战斗将重新进行");
        Check(queued[^1]=="MMURankPlayRetryWave","retry only interrupted battle");
        Seen("PlayRetryWave");
        Seen("PlayRetryWaveOK","确认");
        Check(queued[^1]=="MMURankPlayFast","recheck the battle after timeout");
        Seen("Network","当前网络连接中断");
        Check(queued[^1]=="MMURankPlayLostMatch","network interrupted");
        Seen("PlayLostMatch");
        Seen("PlayLostMatchOK","确认");
        Check(queued[^1]=="MMURankPlayReturnFast","recover the same game via event lobby");
        Seen("Network","即将进行同步");
        Check(queued[^1]=="MMURankPlayReturnFast","sync requires second read");
        Seen("Network","即将进行同步");
        Check(queued[^1]=="MMURankPlayPrompt","sync uses verified confirmation only");
    }
}
