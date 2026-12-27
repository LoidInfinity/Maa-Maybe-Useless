using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ProtocolRank;

int count=0;
void Check(bool value,string what)
{
    if(!value) throw new Exception(what);
    count++;
}

var waiting=new ConnectionWait();
for(int i=0;i<60;i+=5) Check(!waiting.Due("sync",i*1000),"brief network wait");
Check(waiting.Due("sync",60000),"one minute elapsed");
waiting.Clear();
Check(!waiting.Due("sync",65000) && !waiting.Due("sync",126000),"interrupted wait");
Check(!waiting.Due("other",127000),"different signal");
var now=DateTime.Now;
Check(!Pilot.Stalled(now,now.AddMinutes(-3),now.AddMinutes(-3),0),"normal slow load");
Check(Pilot.Stalled(now,now.AddMinutes(-7),now,0),"looping startup");
Check(!Pilot.Stalled(now,now.AddMinutes(-8),now,12),"active late-game shop");
Check(!Pilot.Stalled(now,now.AddMinutes(-17),now,15),"long hidden battle");
Check(Pilot.Stalled(now,now.AddMinutes(-26),now,15),"hidden battle stuck");
Check(Pilot.Stalled(now,now.AddMinutes(-17),now.AddMinutes(-6),15),"hidden battle heartbeat lost");
Check(Pilot.Stalled(now,now.AddMinutes(-16),now,4),"looping card choice");
Check(Pilot.Stalled(now,now.AddMinutes(-7),now.AddMinutes(-6),10),"no new frames");
Check(!Pilot.InMatch(1,"等待休整期") && !Pilot.InMatch(1,"开局选策"),"no phantom round on reconnect");
Check(Pilot.InMatch(1,"发现休整期") && Pilot.InMatch(1,"AlphaArk · 购买") && Pilot.InMatch(2,null),"active play");
var summit=new Summit();
Check(summit.Observe(3)==Decision.Seek,"start");
Check(summit.Observe(8)==Decision.Seek,"jump");
Check(summit.Observe(19)==Decision.Seek,"first 19");
Check(summit.Observe(19)==Decision.Begin,"repeat 19");
summit=new();
Check(summit.Observe(20)==Decision.Seek,"first 20");
Check(summit.Observe(20)==Decision.Finished,"repeat 20");
summit=new();
Check(summit.Observe(0)==Decision.Seek && summit.Observe(0)==Decision.Seek &&
    summit.Observe(0)==Decision.Stop,"no reliable OCR");
summit=new();
Check(summit.Observe(18)==Decision.Seek && summit.Observe(17)==Decision.Stop,"regression");
Check(Levels.Read(new byte[1280*720*3])==0 && Levels.Read([])==0,"blank level");

var weak=new HashSet<string>{"炎","萨尔贡","卡西米尔","阿戈尔","维多利亚"};
Check(!Matchup.Difficult(6,"m06","飞行、致命","假想敌：械",weak),"early");
Check(!Matchup.Difficult(19,"m06","飞行、未知","假想敌：鳍",weak),"unknown");
Check(!Matchup.Difficult(19,"m06","元素、致命","假想敌：鳍",weak),"one risk");
Check(Matchup.Difficult(19,"m02","飞行、致命","假想敌：械",weak),"weak anti-air");
var normal=new HashSet<string>{"炎","叙拉古","阿戈尔","莱塔尼亚","萨尔贡"};
Check(Matchup.AirCoverage(normal)==10,"duplicate operator");
Check(!Matchup.Difficult(20,"m02","飞行、致命","假想敌：械",normal),"playable");

Check(!Matchup.Difficult(20,"","飞行、致命","假想敌：械",weak),"unknown map");
Check(!Matchup.Difficult(20,"m06","飞行、致命","假想敌",weak),"partial boss");
Check(!Matchup.Difficult(20,"m06","飞行、飞行","假想敌：鳍",weak),"duplicate trait");
string[] core=["炎","叙拉古","伊比利亚","卡西米尔","阿戈尔","莱塔尼亚","维多利亚","萨尔贡","谢拉格","乌萨斯"];
var probe=new HashSet<string>{"炎","叙拉古","维多利亚","谢拉格","乌萨斯"};
Check(Matchup.Preference("m05","阿利斯泰尔，帝国余晖",probe)<-100,"I favours opposite side");
Check(Matchup.Preference("m06","假想敌：械",normal)>100,"E favours anti-air group");
Check(Matchup.Preference("m06","假想敌：械",new HashSet<string>{"炎"})==0,"unknown side");
foreach(int mask in Enumerable.Range(0,1024).Where(i=>(i&1)>0 && System.Numerics.BitOperations.PopCount((uint)i)==5))
{
    var a=core.Where((_,i)=>(mask & (1<<i))!=0).ToHashSet();
    var b=core.Except(a).ToHashSet();
    foreach(var (stage,boss) in new[]{("",""),("m05","阿利斯泰尔，帝国余晖"),("m06","假想敌：械"),("","矩兽")})
        Check(Matchup.Preference(stage,boss,a)==-Matchup.Preference(stage,boss,b),"symmetric "+mask);
}
var wrapped=new Briefing();
wrapped.Record("Leader","阿利斯泰尔，帝国余");
Check(wrapped.Decide(19).Boss=="阿利斯泰尔，帝国余晖","wrapped leader");
wrapped.Record("Leader","假想敌：");
Check(wrapped.Decide(20).Boss=="假想敌：","ambiguous leader");
var rerolls=new RerollBudget();
Check(!rerolls.TryUse(false) && rerolls.TryUse(true),"optional reroll");
Check(!rerolls.TryUse(true),"no consecutive rerolls");
rerolls.Settled();
Check(rerolls.TryUse(true),"new game budget");
if (args.Length==1)
{
    // Optional private regression captures. Never require an emulator.
    byte[] Image(string name)
    {
        using var input=File.OpenRead(Path.Combine(args[0],name+".png"));
        var source=BitmapFrame.Create(input,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
        var pixels=new byte[1280*720*3];
        new FormatConvertedBitmap(source,PixelFormats.Bgr24,null,0).CopyPixels(pixels,3840,0);
        return pixels;
    }
    for(int i=1;i<=20;i++) Check(Levels.Read(Image(i==20?"lvl20":"level"+i))==i,"level "+i);
    byte[] mixed=Image("level19"), final=Image("lvl20");
    Array.Copy(final,665*3840,mixed,665*3840,55*3840);
    Check(Levels.Read(mixed)==0,"mismatched displayed values");
    var selected=Image("E/capture00235");
    var left=Image("bafter");
    Check(Pacts.SelectedRight(selected)==true && Pacts.SelectedRight(left)==false,"side");
    Check(Pacts.SelectedRight(final)==null,"unrelated frame");
    Check(Matchup.Preview(selected)=="m06","preview");
    if(File.Exists(Path.Combine(args[0],"I","stage2.bgr")))
        Check(Matchup.Preview(File.ReadAllBytes(Path.Combine(args[0],"I","stage2.bgr")))=="m05","urban scene");
    if(File.Exists(Path.Combine(args[0],"H2","stage2.bgr")))
        Check(Matchup.Preview(File.ReadAllBytes(Path.Combine(args[0],"H2","stage2.bgr")))=="m09","snow with crates");
    if(File.Exists(Path.Combine(args[0],"K","stage2.bgr")))
        Check(Matchup.Preview(File.ReadAllBytes(Path.Combine(args[0],"K","stage2.bgr")))=="m12","blue tiles");
    if(File.Exists(Path.Combine(args[0],"L","stage2.bgr")))
    {
        var captured=File.ReadAllBytes(Path.Combine(args[0],"L","stage2.bgr"));
        Check(Matchup.Preview(captured)=="m03","desert crates");
        var fin=new Briefing();
        fin.ObserveMap(captured);
        fin.Record("Leader","假想敌：鳍");
        fin.Record("Effect1","特训敌人·致命");
        fin.Record("Effect2","特训敌人·飞行");
        foreach(int level in new[]{18,19,20})
        {
            var choice=fin.Decide(level);
            Check(!choice.Right && !choice.Difficult && choice.Map=="m03" &&
                choice.Banned.Split(',').ToHashSet().SetEquals(["炎","伊比利亚","维多利亚","萨尔贡","乌萨斯"]),
                "play the strong anti-air side at "+level+" "+choice.Summary);
        }
    }
    var brief=new Briefing();
    brief.ObserveMap(selected);
    brief.Record("Effect1","特训敌人·飞行");
    brief.Record("Effect2","特训敌人·致命");
    brief.Record("Leader","假想敌：械");
    var plan=brief.Decide(20);
    Check(plan.Right && plan.Strategy=="band_bonus" && plan.Difficult && plan.Banned.Split(',').Length==5,plan.Summary);
}
if(args.Length==2 && args[0]=="--lifetime") Guard.Check(args[1], Check);
Console.WriteLine($"OK: {count} opening tests");
