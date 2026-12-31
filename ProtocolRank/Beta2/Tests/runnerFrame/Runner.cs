using System.Reflection;
using System.Collections;
using Newtonsoft.Json.Linq;
using System.IO;
using System.Runtime.Loader;
using System.Runtime.InteropServices;
using System.Buffers;
using Newtonsoft.Json;
using MaaWpfGui.Models;
using MaaWpfGui.Main;
using MaaWpfGui.Constants.Enums;
using ProtocolRank;
class Runner
{
 const string dll="MaaCore.dll";
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool SetDllDirectory(string dir);
 static int Main(string[] args){
  string host=Path.GetFullPath("../MaybeQA/MAA-6.23.5"), ext=Path.GetFullPath("../externals");
  AssemblyLoadContext.Default.Resolving+=(c,n)=>File.Exists(Path.Combine(ext,n.Name+".dll"))?c.LoadFromAssemblyPath(Path.Combine(ext,n.Name+".dll")):null;
  string lab=Path.GetFullPath("tools/local/protocol-rank");
  SetDllDirectory(host);NativeLibrary.Load(Path.Combine(host,dll));
  return Test(host,lab,args);
 }
 static int Test(string host,string lab,string[] args){
  string plugin=Path.GetFullPath("../maamaybeuseless/protocolrank");
  using var ai=new Advisor(Path.Combine(plugin,"Decision"));
  using var reader=ShopReader.Create(host,Path.Combine(plugin,"Native/RankReader.dll"),Console.Error.WriteLine)!;
  if(args[0]=="--face"){
    foreach(var file in args.Skip(1))
    {
      byte[] b=File.ReadAllBytes(file.Substring(1));
      if(reader.DirectionPrompt(b)!=(file[0]=='+'))throw new Exception(file);
    }
    Console.WriteLine($"Verified {args.Length-1} direction screens and controls");
    return 0;
  }
  // Load the boss dictionary before resolving the first briefing ID.
  ai.Connect();
  using var player=new MaaPlayer(ai,_=>{},reader);
  bool pipe=args[0]=="--pipe";
  using var output=pipe?new StreamWriter(Console.OpenStandardOutput(),new System.Text.UTF8Encoding(false)){AutoFlush=true}:new StreamWriter(args[1]);
  if(pipe){Console.InputEncoding=System.Text.Encoding.UTF8;output.WriteLine("READY");}
  IEnumerable<string> Lines(){while(Console.ReadLine() is {} line)yield return line;}
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(MaaPlayer);
        object Get(string k)=>type.GetField(k,flags)!.GetValue(player)!;
        void Set(string k,object value)=>type.GetField(k,flags)!.SetValue(player,value);
        void Do(string k,params object[] values)=>type.GetMethod(k,flags)!.Invoke(player,values);
        var unit=type.GetNestedType("Unit",BindingFlags.NonPublic)!;
        var report=new JArray();
        foreach(var ln in pipe?Lines():File.ReadLines(args[0]))
        {
            var d=JObject.Parse(ln);
            var path=(string)d["source"]!;

            var q=(JObject)d["before"]!;
            if(string.IsNullOrEmpty(q.Value<string>("map")))q["map"]=d["briefingMap"];
            var boss=ai.Bosses.SingleOrDefault(e=>e.Value==(string?)q["boss"]).Key??"";
            player.Begin(new Plan(true,(string)q["map"]!,"band_bonus",string.Join(',',q["bans"]!.Values<string>()),boss,"",false,""));
            foreach(var side in new[]{"board","bench","bag"})
            {

                foreach(var u in q[side]!)
                {
                    var pos=u["cell"] is {} c?new MaaPlayer.Place((int)c[0]!, (int)c[1]!, (string)u["dir"]!):null;
                    var v=Activator.CreateInstance(unit,(int)u["uid"]!, (string)u["name"]!,u.Value<int>("slot"),(bool)u["elite"]!,pos)!;
                    var items=(List<MaaPlayer.Attachment>)unit.GetProperty("Items",flags)!.GetValue(v)!;
                    foreach(var g in u["items"]??new JArray())items.Add(new((string)g["name"]!,g.Value<bool>("elite")));
                    ((IList)Get(side)).Add(v);
                }
            }
            // Only associate unknown slots with visible summoners for this partial-state replay.
            var owners=q["board"]!.Where(x=>ai.Summoners.Contains((string)x["name"]!)).Select(x=>(int)x["uid"]!).ToArray();
            foreach(var (slot,id) in q["unknown_bench"]!.Values<int>().Zip(owners))
                ((Dictionary<int,int>)Get("summons"))[slot]=id;
            foreach(var k in new[]{"buys","sells","refreshes","level","round"})Set(k,(int)q[k]!);
            foreach(var k in new[]{"fielded","benched"})((HashSet<int>)Get(k)).UnionWith(q[k]!.Values<int>());
            Set("confirmed",(int)q["steps"]!);Set("capacity",(int)q["cap"]!);Set("turn",1);Set("previousHp",(int)q["hp"]!);

            if(d["gridReplay"] is JArray frames){
                var bg=File.ReadAllBytes(Path.Combine(lab,(string)d["background"]!));
                var scanner=(MaaPlayer.GridScanner)Get("scanner");
                scanner.CaptureEmpty(bg,ai.Tiles[(string)q["map"]!],0);
                var actions=new JArray();bool prompted=false,accepted=false;
                foreach(var path2 in frames.Values<string>()){
                    var screen=File.ReadAllBytes(Path.Combine(lab,path2!));
                    string next=player.Quick(screen)??"";
                    actions.Add(next);
                    var picked=Get("grid") as MaaPlayer.ScanResult;
                    if(picked is {Reliable:true,Count:8} && picked.Has(3))accepted=true;
                    if(next.StartsWith("InspectCell30")){
                        prompted=true;
                        player.OnScreen("BoardName",(JObject)d["title"]!,false);
                    }
                    if(accepted || next=="")break;
                }
                output.WriteLine(new JObject{["prompt"]=prompted,["ok"]=accepted,["actions"]=actions}.ToString(Formatting.None));
                if(!prompted || accepted!=d.Value<bool>("want"))throw new Exception("Grid recovery failed");
                continue;
            }
            var pixels=File.ReadAllBytes(Path.Combine(lab,path));
            Set("froze",q.Value<bool>("froze"));
            foreach(var link in q["links"]!)((Dictionary<int,int>)Get("links"))[(int)link[0]!]=(int)link[1]!;
            foreach(var pair in (JObject)d["history"]!)((Dictionary<string,int>)Get("layers"))[pair.Key]=(int)pair.Value!;
            Do("ReadCounters",pixels);
            player.DecisionContext=d["context"] as JObject;
            var trace=new JArray();
            JObject? step=null;
            ai.ObserveQuery=(req,res)=>trace.Add(new JObject{["q"]=req,["rows"]=res["ranked"]??res["plan"]});
            player.ObserveStep=(snap,_)=>step=snap;
            string action;var extra=new JArray();
            try{
                action=player.Quick(pixels)??"Null";
                // When a roster/remaining count disagrees, the real driver
                // requires another observation. Preserve the wait as well as
                // the subsequent proposal, with the same immutable screenshot.
                for(int wait=0;wait<2 && action=="Look" && trace.Count==0 && step?.Value<int>("effectiveSlots")>=0;wait++){
                    extra.Add(action);
                    action=player.Quick(pixels)??"Null";
                }
                // An inspection is a real extra task. Keep it visible. A subsequent
                // no-result cycle is only a diagnostic, never a successful match.
                for(int it=0;it<15 && player.PromotionPreview==null && (action.StartsWith("InspectGear")||action.StartsWith("InspectUnit"));it++){
                    extra.Add(action);
                    // The worker has no controller. Keep the actual probe in
                    // extra and predict the economic action conditional on no
                    // additional identity information. Never fabricate a receipt.
                    Set("inspecting",-1);Set("inspectingUnit",-1);
                    action=player.Quick(pixels)??"Null";
                }
            }catch(Exception ex){action="Error "+ex.Message;}
            ai.ObserveQuery=null;
            var ranks=trace.OfType<JObject>().Where(t=>t["q"]?.Value<string>("op")=="rank").ToArray();
            JToken? selected=null;
            if(ranks.Length>1){
                var first=ranks[0]["q"]!["links"]!;
                var next=ranks[1]["q"]!["links"]!;
                var added=next.FirstOrDefault(z=>!first.Any(y=>JToken.DeepEquals(z,y)));
                if(added!=null)selected=ranks[0]["rows"]!.FirstOrDefault(row=>
                    row.Value<string>("kind")=="link" && (int?)row["source"]==(int?)added[0] &&
                    (int?)row["target"]==(int?)added[1]);
            }
            int rank=step?.Value<int>("rank")??0;
            if(selected==null && rank>0 && ranks.Length>0)selected=ranks[^1]["rows"]!.ElementAtOrDefault(rank-1);
            var field=selected?.Value<string>("kind")=="field" ?
                trace.LastOrDefault(x=>x["q"]?.Value<string>("op")=="layout" &&
                    (int?)x["q"]?["field_uid"]==(int?)selected["uid"])?["rows"]?.FirstOrDefault() : null;
            output.WriteLine(new JObject{["pick"]=selected,["placement"]=field,["action"]=action,["index"]=d["index"],["game"]=d["game"],["step"]=step,["extra"]=extra,["trace"]=trace}.ToString(Formatting.None));
        }
        return 0;
    }
}
