using Newtonsoft.Json.Linq;
using ProtocolRank;

if(args.Length>0 && args[0]=="--parity"){ParityQA.Run(args);return;}
if(args.Length>0 && args[0]=="--panel"){RankPanelTests.Check(args[1]);return;}
if(args.Length>0 && args[0]=="--survey"){SurveyQA.Run(args);return;}
if(args.Length>0 && args[0]=="--cross"){SurveyQA.Cross(args);return;}

static void Check(bool ok,string test)
{
    if(!ok)throw new Exception(test);
    Console.WriteLine("OK "+test);
}
ReceiptTests.Run(Check);
var timer=new ConnectionWait();
for(int s=0;s<60;s+=5)Check(!timer.Due("network",1000*s),"wait "+s);
Check(timer.Due("network",60000),"one minute");
Check(!timer.Due("network",75000),"gap resets deadline");
var top=new Summit();
Check(top.Observe(20)==Decision.Seek && top.Observe(20)==Decision.Finished,"no battle at 20");
using var ai=new Advisor(System.IO.Path.GetFullPath(args[0]));
using var player=new MaaPlayer(ai,Console.WriteLine);
Check(player.Ready(),"decision directory");
Plan plan=new(true,"m03","band_bonus","炎,伊比利亚,萨尔贡,谢拉格,乌萨斯","","",false,"");
player.Begin(plan);
Check(ai.Names.Contains("镜匠") && ai.Gear.Contains("源石溶剂") && ai.Tiles.Count>=7,"real decision API");
string? Screen(string key,string text="")=>player.OnScreen(key,new JObject {["text"]=text,["score"]=.97},false);
{
    foreach(var reroll in new[]{false,true})
    foreach(var play in new[]{false,true})
    {
        var config=new RankOptions{Reroll=reroll,ContinueAt20=play};
        var trial=new Run(_=>1,()=>null,_=>{},player,()=>false,options:config);
        Check(!trial.TryReroll(false) && trial.TryReroll(true)==reroll && !trial.TryReroll(true),"reroll budget "+config);
        Check(trial.ObserveLevel(19)==Decision.Seek && trial.ObserveLevel(19)==Decision.Begin &&
            trial.ObserveLevel(20)==Decision.Seek && trial.ObserveLevel(20)==(play?Decision.Begin:Decision.Finished),"level 20 gate "+config);
        Check(trial.Begin() && trial.ObserveLevel(20)==Decision.Seek &&
            trial.ObserveLevel(20)==(play?Decision.Begin:Decision.Finished),"next loop "+config);
    }
    var queued=new List<string>();
    bool active=true;
    var flow=new Run(name=>{queued.Add(name);return queued.Count;},()=>null,_=>{},player,()=>false,()=>active);
    Check(flow.Begin(),"begin hold test");
    flow.WithHold(()=>{System.Threading.Thread.Sleep(1050);return "Look";});
    Check(queued.SequenceEqual(["MMURankEnter","MMURankPlayHold","MMURankPlayLook"]) && flow.Current==3,"one read-only hold covers slow OCR");
    active=false;
    flow.WithHold(()=>{System.Threading.Thread.Sleep(880);return "Start";});
    Check(queued.Count==3,"stop during recognition never appends input");
    for(int i=0;i<10;i++)Check(Screen("Idle")=="Look","unrecognized loading frame waits");
    Check(Run.Command("MMURankPlayInspectCell10")["task_names"]?.Last?.ToString()=="MMURankPlayIdle","a missed tap is not an empty tile");
}
Check(Screen("Page")=="Scroll" && Screen("Selected","复奏")=="Choose","strategy name gate");
Screen("NeedPair");
Screen("Ban0","本局禁用");Screen("Ban2","本局禁用");
Check(Screen("Form")=="Pair1","choose the available operator");
Screen("NeedOne");Screen("Ban0","本局禁用");Screen("Ban2","本局禁用");
Check(Screen("Form")=="TeamOK","never toggle the only available operator again");
Check(Screen("Collapsed","展开")=="Expand","closed shop");
Check(Run.Command("MMURankPlayExpand")["task_names"]?.Last?.ToString()=="MMURankPlayIdle","shop already opened, rescan");
Check(Screen("Idle")=="Look","unknown screen has no input");
var b=new byte[1280*720*3];
void Frame(params int[] occupied)
{
    Array.Fill(b,(byte)198);
    foreach(int i in occupied)
    for(int y=385;y<409;y++)
    for(int x=154+81*i;x<176+81*i;x++)
        Array.Clear(b,(y*1280+x)*3,3);
}
void Shop(string r,int gold,int slots,int lv=1)
{
    Screen("Shop");
    Screen("Round",r);Screen("Slots",slots.ToString());Screen("Life","20");
    Screen("Roll","1");
    Check(Screen("Gold",gold.ToString())==null,"money has no action");
    Screen(lv==1?"Lv2":"Lv0",lv==1?"I":"IV");
    Screen(lv==1?"Up2":"Up0","5");
}
void Card(int i,string n,int cost)
{
    Screen("Name"+i,n); Screen("Cost"+i,cost.ToString());
}
Frame();
Shop("1",2,8);
Card(5,"镜匠",2);
string? choice=player.Decide(b);
Check(choice=="Buy5","buy only seen in-budget operator: "+choice);
Check(Screen("Pay5")=="Look","check receipt");
Frame(9);Shop("1",0,8);
var move=player.Decide(b);
Check(move.StartsWith("Move9"),"deployment from confirmed slot: "+move);
var face=Screen(move)!;
Check(face.StartsWith("Face"+move[5..]) && Screen(face)=="Look","two-phase swipe");
Frame();Shop("1",0,7);
Check(player.Decide(b)=="Start","verified deployment");
object Access(string field)=>typeof(MaaPlayer).GetField(field,System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(player)!;
var roster=(System.Collections.IList)Access("board");
string? InspectFirst()
{
    var unit=roster[0]!;
    return (string?)typeof(MaaPlayer).GetMethod("ProbeCell",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!
        .Invoke(player,[unit,unit.GetType().GetProperty("At")!.GetValue(unit)]);
}
Check(InspectFirst()!.StartsWith("InspectCell") && Screen("BoardName","复奏")=="CloseDetail" &&
    ((HashSet<int>)Access("uncertain")).Count==1,"mismatch quarantines identity");
Check(InspectFirst()!=null && Screen("BoardName","镜匠")=="CloseDetail" &&
    ((HashSet<int>)Access("uncertain")).Count==0 && InspectFirst()==null,"recheck clears quarantine and limits taps");
Shop("2",0,7);player.Decide(b);
Check(InspectFirst()!=null && Screen("BoardName","复奏")=="CloseDetail" && InspectFirst()!=null &&
    Screen("BoardName","复奏")=="CloseDetail" && roster.Count==1 &&
    (string?)roster[0]!.GetType().GetProperty("Name")!.GetValue(roster[0])=="镜匠" &&
    ((HashSet<int>)Access("uncertain")).Count==1,"repeated OCR without visual corroboration stays quarantined");
Check(Screen("Reward","悬赏决策")==null,"read choices");
Screen("Card0","悬赏·损伤III");Screen("Card1","悬赏·折射III");Screen("Card2","悬赏·飞行I");
Check(Screen("Pick") is "CardAt0" or "CardAt1" or "CardAt2","bounded reward decision");
int recommended=-1;
ai.ObserveQuery=(q,a)=>{if((string?)q["op"]=="card")recommended=(int)a["ranked"]![0]!["idx"]!;};
Screen("Reward","悬赏决策");
Screen("Card0","W·悬赏");Screen("Card1","“自在”·悬赏");Screen("Card2","大鲍勃·悬赏");
Check(Screen("Pick")=="CardAt"+recommended && recommended>=0,"single-letter W bounty reaches model");
ai.ObserveQuery=null;
Screen("Reward","悬赏决策");
Check(Screen("Pick")=="Look","do not click an empty reward transition");
Shop("9",3,2,4);Card(3,"纯烬艾雅法拉",0);Card(4,"维娜·维多利亚",0);Card(5,"凛御银灰",0);
Check(player.Decide(b) is "Buy3" or "Buy4" or "Buy5","offer without API price");
Shop("14",0,0,4);player.Decide(b);
Shop("??",3,0,4);Card(3,"魔王",0);Card(4,"烛煌",0);Card(5,"浊心斯卡蒂",0);
Check(player.Decide(b) is "Buy3" or "Buy4" or "Buy5","hidden round after 14");
player.Begin(plan);
Shop("1",0,8);Card(5,"深靛",3);
Check(player.Decide(b)=="","no purchase or empty R1");
player.Begin(plan);
for(int i=0;i<6;i++){Shop("?",4,8);Check(player.Decide(b)=="Look","read again");}
Shop("?",4,8);Check(player.Decide(b)=="","bounded retries");
player.Begin(plan);
void ZeroShop(bool second)
{
    Screen("Shop");
    Screen("Round","12");Screen("Gold","0");Screen("Life","10");
    player.OnScreen("Slots",new JObject {["text"]="o",["score"]=.49},false);
    if(second) Screen("ZeroSlots","O");
}
ZeroShop(false);
Check(player.Decide(b)=="Look","low-confidence zero alone cannot start");
ZeroShop(true);
var verified=player.Decide(b);
Check(player.SeenRound && verified is "Start" or "Lock","round 12 double reading of zero, "+verified);
for(int i=0;i<6;i++){ZeroShop(false);Check(player.Decide(b)=="Look","failure counter reset");}
Check(Screen("Warning")=="Allow","verified ready prompt in battle");
player.Begin(plan);
Check(Screen("Warning")=="","never confirm a pre-battle warning");
Check(Screen("GoResume")=="Recover","resume original match");
Check(Screen("Resume2","个人模拟")=="","resume is recovery-only");
string First(string name,bool adb)=>Run.Command(name,adb)["task_names"]![0]!.ToString();
Check(First("MMURankPlaySell0_Right",true)=="MMURankPlaySell0_Right_Adb" &&
    First("MMURankPlayEquip423",false)=="MMURankPlayEquip423" &&
    First("MMURankPlayBuy0",true)=="MMURankPlayBuy0","controller routing");
if(args.Length>=3)
{
    var before=System.IO.File.ReadAllBytes(args[1]);
    var boss=System.IO.File.ReadAllBytes(args[2]);
    Check(MaaPlayer.HandOffset(before)==0 && MaaPlayer.Occupied(before,0).Count==10,"regular full hand");
    Check(MaaPlayer.HandOffset(boss)==40 && MaaPlayer.Occupied(boss,40).Count==10,"boss full hand");
    Check(MaaPlayer.GearSlots(before,0).SetEquals([4]) && MaaPlayer.GearSlots(boss,40).SetEquals([4]),"gear vs operator shadow");
    Shop("14",11,0,4);
    Card(4,"塔露拉",4);
    var command=player.Decide(boss);
    Check(command=="InspectUnit0_Right","read unknown slot before purchase on boss full hand, "+command);
    Check(Screen("UnitName","复奏")=="CloseDetail","inspect recruited operator");
    Check(ai.Consumables.Contains("简易通讯机") && !ai.Consumables.Contains("灵巧涡轮手套"),"instant use vs worn equipment");
    Shop("14",11,0,4);Card(4,"塔露拉",4);
    Check(player.Decide(boss)=="InspectUnit1_Right","skip confirmed recruit");
    Check(Screen("NoUnit")=="CloseDetail","unknown names are never guessed");
}
// Optional raw-frame fixture set. No connection to an emulator is required.
if(args.Length>=6)
{
    using var reader=ShopReader.Create(args[3],args[4],Console.WriteLine)!;
    Check(reader.Active,"native shop reader");
    using var cpu=new Advisor(System.IO.Path.GetFullPath(args[0]));
    using var test=new MaaPlayer(cpu,Console.WriteLine,reader);
    test.Begin(plan with {Map="m11"});
    byte[] FrameAt(int n)=>System.IO.File.ReadAllBytes(System.IO.Path.Combine(args[5],$"{n:0000}.bgr"));
    var ice=FrameAt(17);
    Check(MaaPlayer.Occupied(ice,0).Count==0,"empty ice bench");
    Check(MaaPlayer.BoardBadge(ice,3,2,0)>=145 && MaaPlayer.BoardBadge(FrameAt(24),3,2,0)<120,"sale before counter update");
    Check(MaaPlayer.BoardBadge(FrameAt(30),2,1,0)>MaaPlayer.BoardBadge(FrameAt(30),3,3,0)+28,"elite merge survivor");
    var early=reader.Layers(ice,cpu.LayerNames);
    Check(early.GetValueOrDefault("灵巧")==5 && early.GetValueOrDefault("叙拉古")==3,"short bar");
    Check(reader.Layers(System.IO.File.ReadAllBytes(args[2]),cpu.LayerNames).GetValueOrDefault("灵巧")==168,"scrolling bar");
    JObject? sent=null;
    cpu.ObserveQuery=(q,a)=>{if((string?)q["op"]=="rank")sent=q;};
    string pick=test.Quick(FrameAt(30));
    Check(sent?.Value<int>("level")==2,"level II from bars");
    Check(sent?.Value<bool>("promo")==true && sent["shop"]?.Count()==3 && pick is "Buy3" or "Buy4" or "Buy5","free pick during promotion: "+pick);
    Check(!Enumerable.Range(0,6).Any(i=>MaaPlayer.FreePrice(FrameAt(29),i)),"paid cards preserved");
    Check(First("MMURankPlayPosition1233_Right",true)=="MMURankPlayPosition1233_Right_Adb","board move routing");
}
if(args.Length>=7)
{
    byte[] Actual(int n)=>System.IO.File.ReadAllBytes(System.IO.Path.Combine(args[6],$"{n:0000}.bgr"));
    Check(MaaPlayer.CoveredMove(Actual(88),Actual(87),2,0,4,0,0),"row zero move behind covenant bar");
    Check(!MaaPlayer.CoveredMove(Actual(87),Actual(87),2,0,4,0,0),"no movement on duplicate frame");
    Check(!MaaPlayer.CoveredMove(Actual(88),Actual(87),2,0,1,0,0),"adjacent unit animation ignored");
    Check(MaaPlayer.BoardBadge(Actual(93),4,2,40)>=145 && MaaPlayer.BoardBadge(Actual(94),4,2,40)<115,"boss merge vacated source");
}
if(args.Length>=8)
{
    byte[] Recorded(int n)=>System.IO.File.ReadAllBytes(System.IO.Path.Combine(args[7],$"{n:0000}.bgr"));
    var initial=Recorded(24);
    var deployed=Recorded(25);
    Check(ai.Summoners.Contains("渡桥") && !ai.Summoners.Contains("卡达"),"summon eligibility from decision data");
    Check(MaaPlayer.Occupied(initial,0).SetEquals([8,9]) && MaaPlayer.Occupied(deployed,0).SetEquals([8,9]),"token replaces reserve in place");
    Check(MaaPlayer.TokenArrival(initial,deployed,0,2,0),"summoner visibly arrives while slot remains occupied");
    Check(!MaaPlayer.TokenArrival(deployed,deployed,0,2,0),"cannot infer deployment from slot alone");
    using var native=ShopReader.Create(args[3],args[4],Console.WriteLine)!;
    using var model=new Advisor(System.IO.Path.GetFullPath(args[0]));
    using var actual=new MaaPlayer(model,Console.WriteLine,native);
    actual.Begin(new Plan(true,"m11","band_bonus","叙拉古,卡西米尔,阿戈尔,萨尔贡,谢拉格","假想敌：械","特训敌人·折射、特训敌人·飞行",false,""));
    JObject? sent=null;
    model.ObserveQuery=(q,a)=>{if((string?)q["op"]=="rank")sent=q;};
    string[] actions=["Buy5","Buy3","Move952","Move842","Start","Look","Buy3","RollNow","Buy4","Move821","Move941",
        "Lock","Position5233","Position4223","Position2112","Position4113","Start","Buy3","RollNow","RollNow",
        "Buy4","Buy3","Buy4","InspectGear4","Move802"];
    for(int i=0;i<actions.Length;i++)
    {
        var action=actual.Quick(Recorded(i));
        Check(action==actions[i],$"native sequence {i} expected {actions[i]}, received {action}");
        if(action=="InspectGear4")
            actual.OnScreen("GearName",new JObject {["text"]="灵巧涡轮手套",["score"]=.99},false);
    }
    actual.Quick(deployed);
    Check(sent!["board"]!.Count()==5 && sent["board"]!.Any(x=>(string?)x["name"]=="渡桥"),"summoner enters model board");
    Check(sent["bench"]!.Count()==1 && sent["unknown_bench"]!.Values<int>().SequenceEqual([8]),"token is occupied and untradeable");
}
if(args.Length>=9)
{
    byte[] Round(int n)=>System.IO.File.ReadAllBytes(System.IO.Path.Combine(args[8],$"{n:0000}.bgr"));
    var covered=Round(65);
    foreach(int x in new[]{3,4})
        Check(MaaPlayer.BoardBadge(covered,x,0,0)<145 && MaaPlayer.Arrow(covered,x,0,0)>=55,"covered back row "+x);
    Check(MaaPlayer.Arrow(covered,1,0,0)<55,"empty back row");
    string? ReadTitle(string name,double confidence)=>MaaPlayer.FieldName(new JObject{["text"]=name,["score"]=confidence},["镜匠"]);
    Check(ReadTitle("镜匠。",.95)=="镜匠" && ReadTitle("镜匠",.81)==null && ReadTitle("镜将",.99)==null,"strict operator name and confidence");
    using var hpReader=ShopReader.Create(args[3],args[4],Console.WriteLine)!;
    foreach(var (directory,index,expected) in new[]{(8,0,"18"),(8,159,"8"),(8,218,"8"),(6,119,"10"),(5,70,"5"),(7,104,"1")})
    {
        string? hp=null;
        var captured=System.IO.File.ReadAllBytes(System.IO.Path.Combine(args[directory],$"{index:0000}.bgr"));
        hpReader.Scan(captured,(key,value)=>{if(key=="Life")hp=(string?)value["text"];});
        Check(hp==expected,$"visible life {expected} in {directory}/{index} received {hp}");
    }
    foreach(int j in new[]{166,195})
    {
        var a=Round(j);var b2=Round(j+1);
        Check(MaaPlayer.Occupied(a,0).Contains(5) && MaaPlayer.Occupied(b2,0).Contains(5),"reserve slot refilled "+j);
        Check(MaaPlayer.Replaced(a,b2,5,0),"sale changed the identity in the same slot "+j);
        Check(!MaaPlayer.Replaced(a,b2,6,0),"neighbor idle animation is not a replacement "+j);
    }
}
if(args.Length>=11)
{
    var snapshot=JObject.Parse(System.IO.File.ReadAllText(args[10]));
    byte[] Trial(int n)=>System.IO.File.ReadAllBytes(System.IO.Path.Combine(args[9],$"{n:0000}.bgr"));
    var first=Trial(124);var second=Trial(125);
    Console.WriteLine("source badges "+string.Join(",",new[]{MaaPlayer.BoardBadge(first,1,3,0),MaaPlayer.BoardBadge(second,1,3,0),
        MaaPlayer.BoardBadge(first,4,2,0),MaaPlayer.BoardBadge(second,4,2,0)}));
    const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
    void Put(string key,object value)=>typeof(MaaPlayer).GetField(key,flags)!.SetValue(player,value);
    player.Begin(plan with {Banned=string.Join(",",snapshot["bans"]!),Boss="矩兽"});
    var at=typeof(MaaPlayer).GetNestedType("Place",System.Reflection.BindingFlags.NonPublic)!;
    var type=typeof(MaaPlayer).GetNestedType("Unit",System.Reflection.BindingFlags.NonPublic)!;
    foreach(string side in new[]{"board","bench","bag"}){
        var list=(System.Collections.IList)Access(side);
        foreach(var u in snapshot[side]!){
           object? p=u["cell"]==null?null:Activator.CreateInstance(at,[(int)u["cell"]![0]!, (int)u["cell"]![1]!, (string)u["dir"]!]);
           var one=Activator.CreateInstance(type,[(int)u["uid"]!,(string)u["name"]!,(int?)u["slot"]??0,(bool)u["elite"]!,p]);
           foreach(var g in u["items"]!)((List<MaaPlayer.Attachment>)type.GetProperty("Items",flags)!.GetValue(one)!).Add(new((string)g["name"]!, g.Value<bool>("elite")));
           list.Add(one);
        }
    }
    Put("level",4);Put("round",9);Put("serial",100);Put("confirmed",(int)snapshot["steps"]!);
    using var sr=ShopReader.Create(args[3],args[4],Console.WriteLine)!;
    void ReadShop(byte[] frame)
    {
        Screen("Shop");
        sr.Scan(frame,(k,v)=>player.OnScreen(k,v,false));
    }
    ai.ObserveQuery=null;
    ReadShop(first);
    var offer=player.Decide(first);
    Check(offer=="Buy4","same-column free offer, got "+offer);
    ReadShop(second);
    JObject? observed=null;
    player.ObserveStep=(s,f)=>observed=s;
    player.Decide(second);
    Check(observed!["board"]!.Count()==7 && observed["board"]!.Single(x=>(string?)x["name"]=="迷迭香")!["elite"]!.Value<bool>(),"same-column merge with vacant source");
    foreach(int i in Enumerable.Range(211,7))
    {
        ReadShop(Trial(i));
        Check(((Dictionary<string,string>)Access("values")).GetValueOrDefault("Slots")=="1","remaining slots in R13 "+i);
    }
    Screen("Shop");Screen("Slots","0");
    player.OnScreen("ZeroSlots",new JObject{["text"]="1",["score"]=.99},false);
    Check(((Dictionary<string,string>)Access("values"))["Slots"]=="0","narrow fallback cannot replace valid zero");
}
if(args.Length>=13)
{
    var snapshot=JObject.Parse(System.IO.File.ReadAllText(args[12]));
    byte[] Trial(int n)=>System.IO.File.ReadAllBytes(System.IO.Path.Combine(args[11],$"{n:0000}.bgr"));
    var first=Trial(73);var second=Trial(74);
    Console.WriteLine("source badges "+string.Join(",",new[]{MaaPlayer.BoardBadge(first,2,1,0),MaaPlayer.BoardBadge(second,2,1,0),
        MaaPlayer.BoardBadge(first,3,1,0),MaaPlayer.BoardBadge(second,3,1,0)}));
    const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
    void Put(string key,object value)=>typeof(MaaPlayer).GetField(key,flags)!.SetValue(player,value);
    player.Begin(plan with {Banned=string.Join(",",snapshot["bans"]!),Boss="盐风主教昆图斯",Map="m11"});
    var at=typeof(MaaPlayer).GetNestedType("Place",System.Reflection.BindingFlags.NonPublic)!;
    var type=typeof(MaaPlayer).GetNestedType("Unit",System.Reflection.BindingFlags.NonPublic)!;
    foreach(string side in new[]{"board","bench","bag"}){
        var list=(System.Collections.IList)Access(side);
        foreach(var u in snapshot[side]!){
           object? p=u["cell"]==null?null:Activator.CreateInstance(at,[(int)u["cell"]![0]!, (int)u["cell"]![1]!, (string)u["dir"]!]);
           var one=Activator.CreateInstance(type,[(int)u["uid"]!,(string)u["name"]!,(int?)u["slot"]??0,(bool)u["elite"]!,p]);
           foreach(var g in u["items"]!)((List<MaaPlayer.Attachment>)type.GetProperty("Items",flags)!.GetValue(one)!).Add(new((string)g["name"]!, g.Value<bool>("elite")));
           list.Add(one);
        }
    }

    Put("level",5);Put("round",10);
    var piece=roster.Cast<object>().Single(x=>(string)type.GetProperty("Name")!.GetValue(x)! =="华法琳");
    var dst=Activator.CreateInstance(at,[3,1,"down"]);
    typeof(MaaPlayer).GetMethod("ConfirmPosition",flags)!.Invoke(player,[second,piece,dst,true]);
    var ask=(string?)typeof(MaaPlayer).GetMethod("ReviewBoard",flags)!.Invoke(player,[second,0]);
    Check(ask=="InspectCell31","ambiguous move checks the destination first "+ask);
    Check(Screen("BoardName","华法琳")=="CloseDetail","replayed full operator name on moved unit");
    var now=roster.Cast<object>().Single(x=>(string)type.GetProperty("Name")!.GetValue(x)! =="华法琳");
    Check(dst!.Equals(type.GetProperty("At")!.GetValue(now)),"recovered moved unit");
}
if(args.Length>=15)
{
    var snapshot=JObject.Parse(System.IO.File.ReadAllText(args[14]));
    byte[] Trial(int n)=>System.IO.File.ReadAllBytes(System.IO.Path.Combine(args[13],$"{n:0000}.bgr"));
    const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
    void Put(string key,object value)=>typeof(MaaPlayer).GetField(key,flags)!.SetValue(player,value);
    player.Begin(plan with {Banned=string.Join(",",snapshot["bans"]!),Boss="矩兽"});
    var at=typeof(MaaPlayer).GetNestedType("Place",System.Reflection.BindingFlags.NonPublic)!;
    var type=typeof(MaaPlayer).GetNestedType("Unit",System.Reflection.BindingFlags.NonPublic)!;
    foreach(string side in new[]{"board","bench","bag"}){
        var list=(System.Collections.IList)Access(side);
        foreach(var u in snapshot[side]!){
           object? p=u["cell"]==null?null:Activator.CreateInstance(at,[(int)u["cell"]![0]!, (int)u["cell"]![1]!, (string)u["dir"]!]);
           var one=Activator.CreateInstance(type,[(int)u["uid"]!,(string)u["name"]!,(int?)u["slot"]??0,(bool)u["elite"]!,p]);
           foreach(var g in u["items"]!)((List<MaaPlayer.Attachment>)type.GetProperty("Items",flags)!.GetValue(one)!).Add(new((string)g["name"]!, g.Value<bool>("elite")));
           list.Add(one);
        }
    }
    Put("level",1);Put("round",3);Put("serial",100);Put("confirmed",(int)snapshot["steps"]!);
    using var sr=ShopReader.Create(args[3],args[4],Console.WriteLine)!;
    void ReadShop(byte[] frame)
    {
        Screen("Shop");
        sr.Scan(frame,(k,v)=>player.OnScreen(k,v,false));
    }
    ai.ObserveQuery=null;

    JObject? observed=null;
    player.ObserveStep=(o,f)=>observed=o;
    string Play(int j){var f=Trial(j);ReadShop(f);return player.Decide(f);}
    var unit=roster.Cast<object>().Single(x=>(string)type.GetProperty("Name")!.GetValue(x)! =="褐果");
    var ask=(string?)typeof(MaaPlayer).GetMethod("ProbeCell",flags)!.Invoke(player,[unit,type.GetProperty("At")!.GetValue(unit)]);
    Check(ask=="InspectCell20" && Screen("BoardName","褐果")=="CloseDetail","read back-row name before sale");
    var sell=Play(15);
    Check(sell=="Retire20","retire verified back row "+sell);
    Check(Play(16)=="Look" && Play(17)=="Look" && roster.Count==4,"keep piece until delayed receipt");
    var next=Play(18);
    Check(next=="Buy3" && roster.Count==4,"unresolved sale followed by normal purchase "+next);
    Play(19);
    Check(roster.Count==3 && !roster.Contains(unit),"remove the sold unit after count refresh");
}
if(args.Length>=16)
{
    var test=JObject.Parse(System.IO.File.ReadAllText(args[15]));
    var units=(JArray)test["req"]!["board"]!;
    var answer=(JObject)test["res"]!;
    Check(ai.LowerFlights.Keys.ToHashSet().SetEquals([1,2,3]) && ai.LowerGround["m04"].Contains((1,2)) &&
          !ai.LowerGround["m04"].Contains((1,1)),"separate ground route and flight gates");
    foreach(int r in new[]{1,2,3})
    {
        var pick=MaaPlayer.Opening(ai,"m04",r,units,answer)!;
        Check(pick!=null && JToken.DeepEquals(pick,answer["candidates"]![2]!["plan"]!),"R"+r+" guard and healer from existing candidate 2");
    }
    Check(MaaPlayer.Opening(ai,"m04",4,units,answer)==null,"disable single entrance check when top opens");
}
if(args.Length>=17)
{
    using var native=ShopReader.Create(args[3],args[4],Console.WriteLine)!;
    using var model=new Advisor(System.IO.Path.GetFullPath(args[0]));
    using var actual=new MaaPlayer(model,Console.WriteLine,native);
    actual.Begin(new Plan(false,"m04","band_bonus","伊比利亚,阿戈尔,莱塔尼亚,维多利亚,乌萨斯","矩兽","特训敌人·折射、特训敌人·元素",false,""));
    byte[] OpeningFrame(int n)=>System.IO.File.ReadAllBytes(System.IO.Path.Combine(args[16],$"{n:0000}.bgr"));
    string[] prev=["Buy3","Buy4","Move951","Move811"];
    for(int i=0;i<prev.Length;i++)Check(actual.Quick(OpeningFrame(i))==prev[i],"replay initial field step "+i);
    var next=actual.Quick(OpeningFrame(4));
    Check(next=="Position5112","move blocker onto bottom approach before combat "+next);
}





if(args.Length>=18)
{
    using var nativeCopy=ShopReader.Create(args[3],args[4],Console.WriteLine)!;
    using var copyModel=new Advisor(System.IO.Path.GetFullPath(args[0]));
    using var copyPlayer=new MaaPlayer(copyModel,Console.WriteLine,nativeCopy);
    SurveyQA.Mimic(args[17],copyPlayer,copyModel);
    if(args.Length>=19)SurveyQA.Ties(args[18],copyPlayer,copyModel);
    if(args.Length>=20)SurveyQA.Summon(args[19],copyPlayer,copyModel);
    if(args.Length>=21)SurveyQA.Trades(args[20],copyPlayer,copyModel);
    if(args.Length>=22)
    {
        HashSet<int> Slots(int i)=>MaaPlayer.GearSlots(System.IO.File.ReadAllBytes(System.IO.Path.Combine(args[21],"frames",$"{i:0000}.bgr")),40);
        Check(Slots(293).SetEquals([0,1,2,3,4]),"iron crates: both wide orange badges count as occupied");
        Check(Slots(354).SetEquals([0,1,3,4]),"iron crates: do not convert the bright empty tile to an item");
        Check(!MaaPlayer.CanReturnGear(1,Slots(355)),"no room after last return");
        Check(!MaaPlayer.CanBuyNow(true,5,"",false) && !MaaPlayer.CanBuyNow(true,3,"装备已满",false),
            "full row and banner both suppress unavailable gear before ranking");
        Check(MaaPlayer.CanBuyNow(true,4,"",false) && !MaaPlayer.CanBuyNow(true,4,"",true) &&
              MaaPlayer.CanBuyNow(false,5,"装备已满",false),"preserve other columns when a card is blocked");
    }
}
