namespace ProtocolRank;

internal sealed record Plan(bool Right, string Map, string Strategy, string Banned, string Boss, string Effects, bool Difficult, string Summary);

internal sealed class Briefing
{
    static readonly string[] Core = ["炎","叙拉古","伊比利亚","卡西米尔","阿戈尔",
        "莱塔尼亚","维多利亚","萨尔贡","谢拉格","乌萨斯"];
    readonly Dictionary<string,string> fields = new();
    string terrain="未知", preview="";
    bool lowerGate;

    internal void Record(string key, string text)
    {
        text = string.Concat(text.Where(c=>!char.IsWhiteSpace(c)));
        if (!string.IsNullOrEmpty(text)) fields[key]=text;
    }

    internal void ObserveMap(byte[] bgr)=>ObserveMap(bgr,null);
    internal void ObserveMap(byte[] bgr,string[]? pacts)
    {
        // Inspect the small map while the pre-match screen is verified. Ignore the red spawns.
        if(pacts is {Length:10} && pacts.ToHashSet().SetEquals(Core))
            for(int i=0;i<pacts.Length;i++)Record("Pact"+i,pacts[i]);
        else Pacts.Read(bgr,Record);
        preview=Matchup.Preview(bgr);
        int top=0,bottom=0,warm=0,snow=0;
        for(int y=162;y<272;y++)
        for(int x=940;x<1210;x++)
        {
            int i=(y*1280+x)*3;
            int b=bgr[i],g=bgr[i+1],r=bgr[i+2];
            if(x>=975 && x<=1025 && b>150 && b-r>45 && b-g>15)
            {
                if(y<210) top++; else bottom++;
            }
            if(r>b+48 && g>b+17 && r>145) warm++;
            if(b>188 && g>175 && r>160 && b>=r) snow++;
        }
        lowerGate = bottom>24 && bottom>2*top;
        terrain = (warm>8500 ? "沙地" : snow>7000 ? "雪地" : "常规地形")+
            (lowerGate ? "·左下蓝门" : top>24 && top>2*bottom ? "·左上蓝门" : "·蓝门未确认");
    }

    internal Plan Decide(int level)
    {
        string Text(string key)=>fields.GetValueOrDefault(key,"未知");
        string boss=Text("Leader"), effects=Text("Effect1")+"、"+Text("Effect2");
        // The final character of this name wraps onto a second line at 1280×720.
        if(boss=="阿利斯泰尔，帝国余") boss+="晖";
        bool sustain=effects.Contains("持续") || effects.Contains("致命") || boss.Contains('管') || boss.Contains('茧');
        bool burst=effects.Contains("坚固") || effects.Contains("强韧") || boss.Contains('胄') || boss.Contains('械');
        var sides=new[]{new HashSet<string>(),new HashSet<string>()};
        for(int i=0;i<10;i++)
        {
            string value=Text("Pact"+i);
            string? name=Core.FirstOrDefault(k=>value.Contains(k,StringComparison.Ordinal));
            if(name!=null) sides[i/5].Add(name);
        }
        if(!sides[0].Overlaps(sides[1]))
        {
            for(int i=0;i<2;i++)
                if(sides[i].Count==5) sides[1-i]=Core.Except(sides[i]).ToHashSet();
        }
        // Compare equally sized sets only. A failed OCR must not bias selection to the other side.
        bool known=sides.All(s=>s.Count==5) && !sides[0].Overlaps(sides[1]);
        int Score(HashSet<string> group)=>group.Sum(pact=>pact switch {
            "炎"=>sustain ? 9 : 6, "伊比利亚"=>sustain ? 7 : 5, "叙拉古"=>5,
            "阿戈尔"=>lowerGate ? 5 : 3, "卡西米尔"=>4,
            "乌萨斯"=>burst ? 7 : 4, "萨尔贡"=>burst ? 6 : 3, "谢拉格"=>4, _=>2 });
        int Adjusted(HashSet<string> group)=>Score(group)+
            (effects.Contains("飞行") ? Matchup.AirCoverage(group)*2 : 0);
        // Stay with the trained solo policy unless its two estimates are close.
        // A weak preference is less useful than early anti-air against 飞行.
        int margin=known && level>=15 ? Matchup.Preference(preview,boss,sides[1]) : 0;
        int threshold=effects.Contains("飞行") ? 180 : 100;
        bool useModel=Math.Abs(margin)>=threshold;
        bool right=useModel ? margin>0 : known && Adjusted(sides[1])>Adjusted(sides[0]);
        string basis=useModel ? "模型选组" : known ? "词条选组" : "盟约识别不完整";
        var active=sides[right?1:0];
        string Describe(HashSet<string> group)=>string.Join("、",group)+(known?"":"（识别不完整）");
        string stage=preview switch { "m02"=>"02 沙地","m03"=>"03 铁板箱","m10"=>"10 盐坨子炮","m06"=>"06 沼泽",
            "m04"=>"04 沙地侵蚀格","m05"=>"05 城区","m09"=>"09 雪地隐匿格","m11"=>"11 雪地冰面","m12"=>"12 宫殿加速格",
            _=>level<=4 ? "01" : terrain };
        // AlphaArk solo training used only 复奏. The portrait picker falls back
        // to another visible strategy when 复奏 cannot be selected.
        const string strategy="band_bonus";
        const string label="复奏";
        return new Plan(right,preview,strategy,known?string.Join(",",sides[right?0:1]):"",boss,effects,
            known && Matchup.Difficult(level,preview,effects,boss,active),
            $"首领 {boss}，敌方 {effects}，地图 {stage}。\n"+
            $"{basis}，选{(right?"右":"左")}侧 {Describe(active)}，禁用 {Describe(sides[right?0:1])}。优先使用{label}，根据商店与阵容调整。");
    }
}
