using System.Text.Json;

namespace ProtocolRank;

internal static class Matchup
{
    static readonly Dictionary<string,int[]> Samples=JsonSerializer.Deserialize<Dictionary<string,int[]>>(
        typeof(Matchup).Assembly.GetManifestResourceStream("Maps.json")!)!;

    private sealed record OpeningTable(string[] Pacts,int[] Masks,Dictionary<string,int[]> Values);
    static readonly OpeningTable Table=JsonSerializer.Deserialize<OpeningTable>(
        typeof(Matchup).Assembly.GetManifestResourceStream("Bonds.json")!)!;

    // Positive favours keeping this group. The table stores one signed difference
    // per partition, with the side containing 炎 first. It is not a probability.
    internal static int Preference(string stage,string boss,ISet<string> group)
    {
        if(group.Count!=5) return 0;
        int mask=0;
        foreach(string name in group)
        {
            int bit=Array.IndexOf(Table.Pacts,name);
            if(bit<0) return 0;
            mask|=1<<bit;
        }
        bool flipped=(mask&1)==0;
        int column=Array.IndexOf(Table.Masks,flipped ? mask^1023 : mask);
        string nameKey=boss.Replace(':','：');
        if(!Table.Values.TryGetValue(stage+"/"+nameKey,out var values) &&
           !Table.Values.TryGetValue(stage+"/",out values) &&
           !Table.Values.TryGetValue("/"+nameKey,out values))
            values=Table.Values["/"];
        return (flipped ? -1 : 1)*values[column];
    }

    // Preview-only classifier. The tactical engine independently checks the actual
    // board against all available maps before making its first placement.
    internal static string Preview(byte[] frame)
    {
        var bits=new int[8*16*3];
        for(int row=0;row<160;row++)
        for(int col=0;col<320;col++)
        {
            int index=3*((row+144)*1280+col+932), dest=3*((row/20)*16+col/20);
            for(int c=0;c<3;c++) bits[dest+c]+=frame[index+c];
        }
        var results=Samples.Select(k=>new { Id=k.Key, Error=k.Value
            .Select((v,i)=>Math.Abs(v-bits[i]/400)).Average() }).OrderBy(k=>k.Error).ToArray();
        return results[0].Error<3.0 && results[1].Error-results[0].Error>2 ? results[0].Id : "";
    }

    // Tier 1–4 preset anti-air options by core pact, from the regulation
    // chess table. Count 复奏 once when both of her pacts are available.
    internal static int AirCoverage(ISet<string> group) =>
        group.Sum(name=>name switch {
            "叙拉古"=>4, "谢拉格" or "乌萨斯" or "伊比利亚" or "莱塔尼亚"=>3,
            "维多利亚" or "阿戈尔"=>2, "萨尔贡" or "炎"=>1, _=>0
        }) - (group.Contains("叙拉古") && group.Contains("莱塔尼亚") ? 1 : 0);

    internal static bool Difficult(int level,string map,string effects,string boss,ISet<string> available)
    {
        // A single bad roll is never enough. Do not spend early levels rerolling.
        if(level<15 || available.Count!=5 || string.IsNullOrWhiteSpace(map)) return false;
        var traits=effects.Replace("特训敌人·","").Split('、');
        if(traits.Length!=2 || traits[0]==traits[1] || traits.Any(t=>t is not
            ("飞行" or "频次" or "元素" or "持续" or "隐匿" or "折射" or "致命" or "复苏"))) return false;
        if(boss.Replace(':','：') is not ("假想敌：铳" or "假想敌：胄" or "假想敌：管" or "假想敌：械"
           or "假想敌：鳍" or "假想敌：茧" or "盐风主教昆图斯" or "阿利斯泰尔，帝国余晖" or "“萨米的意志”" or "矩兽"))
            return false;
        bool air=traits.Contains("飞行");
        bool lethal=traits.Contains("致命");
        bool limited=AirCoverage(available)<=9;
        // Missing particular sustain pacts does not imply weak anti-air.
        // A lethal/flying Fin was cleared with all three of those pacts banned.
        bool hazard=map is "m06" or "m10";
        return air && (lethal && (limited || hazard)
            || boss.Contains("鳍") && (limited || hazard && effects.Contains("持续")));
    }
}

// The budget belongs to a played match, not to a trip through the menu.
internal sealed class RerollBudget
{
    bool spent;
    internal bool TryUse(bool difficult)
    {
        if(!difficult || spent) return false;
        spent=true;
        return true;
    }

    internal void Settled()=>spent=false;
}
