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
static class Input {
 internal static IEnumerable<string> ReadLines(this TextReader reader){
    while(reader.ReadLine() is {} line) yield return line;
 }
}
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
  using var advisor=new Advisor(Path.GetFullPath("../maamaybeuseless/protocolrank/Decision"));
  advisor.Connect();
  bool pipe=args[0]=="--pipe";
  using var fp=pipe?new StreamWriter(Console.OpenStandardOutput(),new System.Text.UTF8Encoding(false)){AutoFlush=true}:new StreamWriter(args[1]);
  if(pipe){Console.InputEncoding=System.Text.Encoding.UTF8;fp.WriteLine("READY");}
  foreach(var line in pipe?Console.In.ReadLines():File.ReadLines(args[0]))
  {
    var test=JObject.Parse(line);
    string op=(string)test["op"]!;
    var q=(JObject)test["q"]!;
    var item=new JObject {["game"]=test["i"],["index"]=test["ix"],["kind"]=test["kind"],["round"]=q["round"]};
    try{
      // Remap to arbitrary tracking IDs first. Expected output never enters the model.
      var roster=new Dictionary<int,int>();
      foreach(string key in new[]{"board","bench","bag"})
        if(q[key] is JArray units)
          foreach(var u in units){int id=(int)u["uid"]!;roster[id]=1000+id;u["uid"]=1000+id;}
      foreach(string key in new[]{"fielded","benched","linked"})
        if(q[key] is JArray ids)q[key]=new JArray(ids.Values<int>().Select(id=>1000+id));
      if(q["links"] is JArray links)foreach(var link in links.OfType<JArray>())for(int j=0;j<link.Count;j++)link[j]=(int)link[j]+1000;
      if(q["field_uid"]!=null)q["field_uid"]=(int)q["field_uid"]!+1000;
      var result=advisor.Query(op,q);
      var rows=(JArray)result[op=="layout"?"plan":"ranked"]!;
      if(op=="layout"){
        foreach(var u in rows)u["uid"]=(int)u["uid"]!-1000;
        if(pipe){item["plan"]=rows;fp.WriteLine(item.ToString(Formatting.None));continue;}
        item["ok"]=JToken.DeepEquals(rows,test["plan"]);
        if(!(bool)item["ok"]!){item["expected"]=test["plan"];item["got"]=rows;}
      }else{
        var ctx=test["context"] as JObject;
        if(ctx?["rejected"] is JArray rejected)foreach(var pair in rejected)
          if(pair[1]?.Type==JTokenType.Integer)pair[1]=pair[1]!.Value<int>()+1000;
        int? left=test.Value<int?>("remaining");
        string? Rejection(JObject row)=>BetaPolicy.Receipt(q,row,ctx) ??
          BetaPolicy.Reject(q,row,left,ctx?.Value<bool>("full")==true,
              blocked:key=>ctx?["blocked"]?.Values<string>().Contains(key)==true,
              refreshCost:ctx?.Value<int?>("refreshCost"));
        bool fill=ctx?.Value<bool>("filled")!=true && ctx?.Value<bool>("unknownBoard")!=true;
        var chosen=op=="card"?rows.First as JObject:BetaPolicy.Ordered(rows,q,left,advisor.HighTier,Rejection,fill).FirstOrDefault(c=>Rejection(c)==null);
        if(chosen!=null)foreach(string k in new[]{"uid","item","source","target"})if(chosen[k]!=null)chosen[k]=(int)chosen[k]!-1000;
        if(pipe){item["pick"]=chosen;fp.WriteLine(item.ToString(Formatting.None));continue;}
        var expected=(JObject)test["decision"]!;
        expected.Remove("logit");chosen?.Remove("logit");
        item["ok"]=JToken.DeepEquals(chosen,expected);
        if(!(bool)item["ok"]!){item["expected"]=expected;item["got"]=chosen;}
      }
    }catch(Exception ex){item["error"]=ex.Message;item["ok"]=false;}
    fp.WriteLine(item.ToString(Formatting.None));
  }
  return 0;
 }
}