using Newtonsoft.Json.Linq;
using System.Text;

namespace ProtocolRank;

internal sealed partial class MaaPlayer
{
    readonly Dictionary<int,int> links=[];
    readonly Dictionary<string,int> activeLayers=[];
    int visibleIcons,missedCounters;
    readonly HashSet<int> missingCards=[];
    string? shopRetry;

    static string CleanTitle(string s)
    {
        string name=s.Trim().Normalize(NormalizationForm.FormKC)
            .TrimEnd('.','。',':','·','•','‧','…','、',',','!','|').TrimEnd();
        return name=="w"?"W":name;
    }

    internal string CardName(byte[] frame,int column,string text,int price,bool offer)
    {
        bool Known(string n)=>ai.Names.Contains(n)||ai.Gear.Contains(n);
        var name=CleanTitle(text);
        if(Known(name))return name;
        if(reader==null || price<0)return "";
        // Re-read the same physical column with a different left margin and line height.
        // Require two votes and an independently compatible price for a correction.
        var votes=new Dictionary<string,int>();
        void Vote(string raw)
        {
            var s=CleanTitle(raw);
            if(!Known(s))
            {
                if(offer)return;
                s=s switch {
                    "青积"=>"青枳","列夏"=>"烈夏","瑰黄"=>"瑰盐",
                    "幽灵"=>"幽灵鲨",_=>""
                };
                if(!ai.Names.Contains(s))return;
            }
            if(!offer && ai.Prices.TryGetValue(s,out int expected) && expected!=price &&
                !(ai.VisionDiscount.Contains(s) && price<expected && price>=expected-2))return;
            votes[s]=votes.GetValueOrDefault(s)+1;
        }
        if(text.Length>0)Vote(text);
        foreach(var word in reader.CardLines(frame,column))Vote(word);
        if(!offer && (Text("LockText").Contains("解冻") || Text("LockText").Contains("取消")) &&
           !votes.Values.Any(n=>n>=2))
            foreach(var word in reader.FrozenLines(frame,column))
                if(word.Length>=name.Length)Vote(word);
        return votes.Count==1 && votes.First().Value>=2?votes.First().Key:"";
    }

    void ReadCounters(byte[] frame)
    {
        if(reader==null)return;
        var observed=reader.ReadBar(frame,ai.LayerNames);
        activeLayers.Clear();
        visibleIcons=observed.Lit;missedCounters=observed.Missing;
        foreach(var (name,n) in observed.Active)
        {
            activeLayers[name]=n;
            // A lit zero may be a newly activated tier during a transition.
            // Preserve accumulated positive values for the adviser across swaps.
            if(n>0)layers[name]=n;
        }
    }
    void ForgetLink(int uid)
    {
        links.Remove(uid);
        foreach(int s in links.Where(p=>p.Value==uid).Select(p=>p.Key).ToArray())links.Remove(s);
    }
    static void WriteLinks(JObject q,Dictionary<int,int> current)
    {
        q.Remove("no_link");
        q["linked"]=new JArray(current.Keys.Order());
        q["links"]=new JArray(current.OrderBy(p=>p.Key).Select(p=>new JArray(p.Key,p.Value)));
    }
    // A link is a policy action, not a swipe. Re-rank the same verified frame.
    internal static JObject RankWithLinks(Advisor engine,JObject q,Dictionary<int,int> current,
        Action<string>? log=null,Func<JObject,bool>? eligible=null)
    {
        var ids=q["board"]!.Select(p=>(int)p["uid"]!).ToHashSet();
        foreach(var k in current.Where(x=>!ids.Contains(x.Key)||!ids.Contains(x.Value)).Select(x=>x.Key).ToList())
            current.Remove(k);
        WriteLinks(q,current);
        for(int i=0;;i++)
        {
            var result=engine.Query("rank",q);
            if(q.Value<bool>("promo") || result["ranked"]?.OfType<JObject>().FirstOrDefault(r=>eligible?.Invoke(r)??true) is not JObject first ||
                (string?)first["kind"]!="link")return result;
            if(i>=ids.Count || first.Value<int?>("source") is not int src ||
                first.Value<int?>("target") is not int dst || src==dst ||
                !ids.Contains(src) || !ids.Contains(dst) || current.GetValueOrDefault(src,-1)==dst)
            {
                // Do not persist the fallback flag to the next frame.
                var bounded=(JObject)q.DeepClone();
                bounded["no_link"]=true;
                return engine.Query("rank",bounded);
            }
            current[src]=dst;
            q["steps"]=q.Value<int>("steps")+1;
            q["seed"]=q.Value<int>("seed")+1;
            WriteLinks(q,current);
            log?.Invoke($"AlphaArk 关联 #{src} → #{dst}，按原画面继续决策。");
        }
    }
}