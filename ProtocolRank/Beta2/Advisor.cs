using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ProtocolRank;

// This process receives observations only. All addresses, interactions and
// image recognition belong to the MaaCore session that owns this task.
internal sealed class Advisor(string root) : IDisposable
{
    readonly object gate=new();
    Process? engine;
    bool closed;
    internal HashSet<string> Names {get;}=new();
    internal HashSet<string> Gear {get;}=new();
    internal readonly Dictionary<string,int[][]> Tiles=[];
    internal readonly Dictionary<string,HashSet<(int X,int Y)>> LowerGround=[];
    internal readonly HashSet<string> Blockers=[];
    internal readonly HashSet<string> Aggregation=[];
    internal readonly Dictionary<string,(bool Air,bool Heal,int[][] Grid)> Reach=[];
    internal readonly Dictionary<int,HashSet<(int X,int Y)>> LowerFlights=[];

    void ReadOpenings()
    {
        // Use only level-20 rounds with a single confirmed lower entrance.
        // Ignore random slots: a possible flyer is not a confirmed spawn.
        string source=FileAt("data/waves.json");
        if(!File.Exists(source))return;
        foreach(var wave in JObject.Parse(File.ReadAllText(source)).Values().OfType<JObject>())
        {
            if(wave["usedBy"] is not JArray uses || wave["routes"] is not JArray routes)continue;
            var rounds=uses.OfType<JObject>().Where(u=>u.Value<string>("modeId")=="mode_single_20")
                .Select(u=>u.Value<int>("round")).Where(r=>r is >=1 and <=3).ToArray();
            if(rounds.Length==0 || routes.Count==0 || !routes.All(r=>r["start"] is JArray start &&
                start.Count==2 && (int)start[0]! ==9 && (int)start[1]! ==10 && r["end"] is JArray end &&
                end.Count==2 && (int)end[0]! ==9 && (int)end[1]! ==2))continue;
            if(!routes.Any(r=>r.Value<string>("motion")=="WALK") ||
               routes.Any(r=>r.Value<string>("motion")=="WALK" && r["checkpoints"] is JArray {Count:>0}))continue;
            HashSet<(int,int)> air=[];
            foreach(var r in routes.Where(r=>r.Value<string>("motion")=="FLY"))
            {
                (int x,int y) last=(7,3);
                foreach(var p in (r["checkpoints"]??new JArray()).Append(r["end"]!))
                {
                    int x=(int)p[1]!-3,y=12-(int)p[0]!;
                    int n=Math.Max(Math.Abs(x-last.x),Math.Abs(y-last.y));
                    if(x!=last.x && y!=last.y || n>12)break;
                    for(int i=1;i<=n;i++)air.Add((last.x+(x-last.x)*i/n,last.y+(y-last.y)*i/n));
                    last=(x,y);
                }
            }
            foreach(int r in rounds)LowerFlights[r]=air;
        }
    }
    internal readonly Dictionary<string,int> Prices=[];
    internal readonly List<JObject> Cards=[];
    internal readonly Dictionary<string,string> Bosses=[];
    internal readonly HashSet<string> LayerNames=[];
    internal readonly HashSet<string> VisionDiscount=[];
    internal readonly HashSet<string> HighTier=[];
    internal readonly HashSet<string> Consumables=[],Upgradeable=[];
    internal readonly HashSet<string> Summoners=[],HighGround=[];
    internal Action<JObject,JObject>? ObserveQuery {get;set;}
    internal const string Digest="DC607E265491861572E44CC4A417C68198462B1D2C2D5D1FE8597ACC6DB99D33";
    string FileAt(string file)=>Path.Combine(root,file);

    public bool Ready() => File.Exists(FileAt("alphaark_cpu.exe")) &&
        File.Exists(FileAt("data/stages.json")) && File.Exists(FileAt("econ-v0.3.2"));

    internal void Connect()
    {
        lock(gate)
        {
            if(closed) throw new OperationCanceledException();
            if(engine!=null) return;
            using(var file=File.OpenRead(FileAt("alphaark_cpu.exe")))
                if(Convert.ToHexString(SHA256.HashData(file))!=Digest)
                    throw new InvalidDataException("AlphaArk 文件与发布包不符。");
            foreach(var area in JObject.Parse(File.ReadAllText(FileAt("data/stages.json"))).Properties())
            {
                string mid=area.Name.Split('_').Last();
                if(area.Value["deployTiles"]?["normal"] is not JObject grid)continue;
                var cells=new List<int[]>();
                foreach(var kind in new[]{"melee","rangedOnly"})
                foreach(var tile in grid[kind]??new JArray())
                {
                    int x=(int)tile[1]!-3,y=12-(int)tile[0]!;
                    if(x is >=0 and <=6 && y is >=0 and <4)
                        cells.Add([x,y,kind=="melee"?0:1]);
                }
                Tiles[mid]=cells.ToArray();
                if(area.Value["groundPathsWithDevices"]?["9,10->9,2"] is JArray path)
                    LowerGround[mid]=path.Select(p=>((int)p[1]!-3,12-(int)p[0]!)).ToHashSet();
            }
            ReadOpenings();
            foreach(var boss in JObject.Parse(File.ReadAllText(FileAt("data/bosses.json"))).Properties())
                if(boss.Value.Value<bool?>("hidden")==false && boss.Value.Value<string>("name") is {} label)
                    Bosses[label]=boss.Name;
            foreach(var bond in JObject.Parse(File.ReadAllText(FileAt("data/bonds.json"))).Properties())
                if(bond.Value.Value<string>("name") is {} label)LayerNames.Add(label);
            foreach(var obj in JObject.Parse(File.ReadAllText(FileAt("data/items.json"))).Properties())
                if(obj.Value.Value<bool?>("isGolden")==false && obj.Value.Value<string>("name") is {} item &&
                   obj.Value.Value<string>("desc") is {} detail &&
                   (detail.Contains("装备时销毁") || detail.Contains("本装备销毁")))
                    Consumables.Add(item);
            foreach(var op in JObject.Parse(File.ReadAllText(FileAt("data/chess.json"))).Properties())
                if(op.Value.Value<string>("name") is {} name && op.Value.Value<int?>("price") is int amount &&
                   op.Value.Value<bool?>("isGolden")!=true)
                {
                    Prices[name]=amount;
                    if(op.Value.Value<int?>("tier")>=5)HighTier.Add(name);
                    if((string?)op.Value["position"]=="RANGED" || name is "歌蕾蒂娅" or "温蒂" or "崖心" or "见行者")
                        HighGround.Add(name);
                    if(op.Value["bonds"]?.Values<string>().Contains("docShip")==true)Aggregation.Add(name);
                    if((string?)op.Value["position"]=="MELEE" && (int?)op.Value["stats"]?["blockCnt"]>0 &&
                       (string?)op.Value["attackKind"]!="heal")Blockers.Add(name);
                    if(op.Value["rangeGrid"] is JArray range)
                        Reach[name]=((bool?)op.Value["canHitFly"]==true,(string?)op.Value["attackKind"]=="heal",
                            range.Select(p=>new[]{(int)p[0]!, (int)p[1]!}).ToArray());
                    if(op.Value["tokens"] is JArray { Count:>0 })Summoners.Add(name);
                    if(op.Value.ToString().Contains("visiShip"))VisionDiscount.Add(name);
                }
            foreach(var item in JObject.Parse(File.ReadAllText(FileAt("data/items.json"))).Values())
                if(item.Value<bool>("isGolden") && item.Value<string>("name") is {} gearName)Upgradeable.Add(gearName);
            var choices=JObject.Parse(File.ReadAllText(FileAt("data/choices.json")));
            foreach(var kind in new[]{"bounty","tactic"})
                Cards.AddRange(choices["cards"]![kind]!.OfType<JObject>());
            var start=new ProcessStartInfo(FileAt("alphaark_cpu.exe")){
                WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,
                StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8
            };
            start.Environment.Clear();
            foreach(string key in new[]{"SystemRoot","WINDIR","TEMP","TMP","NUMBER_OF_PROCESSORS","PROCESSOR_ARCHITECTURE"})
                if(Environment.GetEnvironmentVariable(key) is string value)start.Environment[key]=value;
            engine=Process.Start(start)??throw new IOException("无法启动 AlphaArk。");
        }
        var status=Query("status",new JObject());
        if(status.Value<string>("econ")!="0.3.2" || status.Value<string>("placement")!="0.2.0")
            throw new InvalidDataException("AlphaArk 版本与适配器不符。");
        var names=Query("catalog",new JObject());
        Names.UnionWith(names["operators"]!.ToObject<string[]>()!);
        Gear.UnionWith(names["items"]!.ToObject<string[]>()!);
    }

    // Exactly one in-flight request per player. On timeout never consume a
    // delayed answer as the decision for a different physical board.
    internal JObject Query(string operation,JObject state)
    {
        if(operation is not ("status" or "catalog" or "rank" or "layout" or "card"))
            throw new ArgumentException(nameof(operation));
        Process proc;
        lock(gate)proc=engine??throw new OperationCanceledException();
        var payload=(JObject)state.DeepClone();
        var address=operation is "rank" or "layout" or "card" ? BetaAddress.Encode(payload) : null;
        payload["op"]=operation;
        payload["api"]=1;
        string request=payload.ToString(Formatting.None);
        if(Encoding.UTF8.GetByteCount(request)>262140)throw new InvalidDataException("局面数据超长。");
        proc.StandardInput.WriteLine(request);
        proc.StandardInput.Flush();
        string? raw=proc.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(18)).GetAwaiter().GetResult();
        if(raw==null || raw.Length>1_048_576)throw new IOException("决策程序没有正确返回结果。");
        var frame=JObject.Parse(raw);
        if(frame.Value<int>("api")!=1 || frame["result"] is not JObject value)
            throw new InvalidDataException("AlphaArk 无法处理本次局面。"+frame.Value<string>("error"));
        if(operation is "rank" or "layout" or "card") ObserveQuery?.Invoke(payload,(JObject)value.DeepClone());
        return address?.Decode(value) ?? value;
    }
    public void Dispose()
    {
        lock(gate)
        {
            closed=true;
            if(engine==null)return;
            try { engine.StandardInput.Close();if(!engine.WaitForExit(350)) engine.Kill(); }
            catch(InvalidOperationException) {}
            finally { engine.Dispose(); engine=null; }
        }
    }
}
