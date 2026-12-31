using Newtonsoft.Json.Linq;
using ProtocolRank;

internal static class ReceiptTests
{
    internal static void Run(Action<bool,string> check)
    {
        var q=JObject.Parse("""{"round":10,"money":5,"cap":2,"board":[{"uid":21,"name":"甲"}],"bench":[{"uid":12,"name":"乙"}],"bag":[{"uid":31,"slot":2,"name":"丙"}],"shop":[{"idx":0,"kind":"operator"}],"unknown_bench":[]}""");
        var rows=JArray.Parse("""[{"kind":"end"},{"kind":"field","uid":12}]""");
        bool Fill(int slots=1,bool allow=true,bool reject=false)
        {
            var list=BetaPolicy.Ordered(rows,q,slots,["乙"],r=>reject && r.Value<string>("kind")=="field"?"no":null,allow);
            return list.First().Value<string>("kind")=="field";
        }
        check(Fill(),"end may fill last available slot");
        check(!Fill(0) && !Fill(2) && !Fill(allow:false),"no repeated or over-cap fill");
        check(!Fill(reject:true),"blocked deploy respects end");
        check(rows[0]!.Value<string>("kind")=="end","preserve original rank order");
        q["round"]=7;
        check(!Fill(),"no early fill");
        q["round"]=8;
        q["unknown_bench"]=new JArray(4);
        check(!Fill(),"unresolved bench suppresses fill");
        var ctx=JObject.Parse("""{"blockedShop":[0],"rejected":[[2,21]]}""");
        var item=JObject.Parse("""{"kind":"equip","item":31,"target":21}""");
        check(BetaPolicy.Receipt(q,item,ctx)!=null,"reject prior unsuccessful pair");
        item["target"]=12;
        check(BetaPolicy.Receipt(q,item,ctx)==null,"same item may target another operator");
        var buy=JObject.Parse("""{"kind":"buy","idx":0,"price":1}""");
        check(BetaPolicy.Receipt(q,buy,ctx)!=null && BetaPolicy.Receipt(q,buy,null)==null,"negative receipt scoped to shop");
        check(BetaPolicy.Reject(q,buy,1,full:true)!=null && BetaPolicy.Reject(q,buy,1)==null,"summon capacity is separate from known roster");
        var sell=JObject.Parse("""{"kind":"sell","uid":12}""");
        check(BetaPolicy.Reject(q,sell,1,blocked:k=>k=="refresh")!=null,"hold ordinary sale while refresh blocked");
        q["bench"]![0]!["name"]="伊桑";
        check(BetaPolicy.Reject(q,sell,1,blocked:k=>k=="refresh")==null,"permit replacement recruitment on sale");
    }
}
