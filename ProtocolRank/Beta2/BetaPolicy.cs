using Newtonsoft.Json.Linq;
namespace ProtocolRank;

// Same automatic solo profile as AlphaArkBrain._candidate. Tap receipts,
// operator identity checks and exact slot prices still belong to the MAA driver.
internal static class BetaPolicy
{
    // Mirror the solo "finish" hook. Try a legal high-tier field action before
    // ending the round. Preserve original ranks for diagnostics and fall back
    // to end when no viable field layout can be executed.
    internal static IEnumerable<JObject> Ordered(JArray rows,JObject q,int? remaining,
        HashSet<string> highTier,Func<JObject,string?> reject,bool allowFill)
    {
        var candidates=rows.OfType<JObject>();
        if(!allowFill || remaining!=1 || q.Value<bool>("promo") || q.Value<int>("round")<8 ||
            q["board"]?.Count()+1!=q.Value<int>("cap") || q["unknown_bench"]?.Any()==true)
            return candidates;
        var first=candidates.FirstOrDefault(c=>reject(c)==null);
        if(first?.Value<string>("kind")!="end")return candidates;
        var reserve=q["bench"]!.Where(u=>highTier.Contains(u.Value<string>("name")??""))
            .Select(u=>u.Value<int>("uid")).ToHashSet();
        var fill=candidates.Where(c=>c.Value<string>("kind")=="field" &&
            reserve.Contains(c.Value<int>("uid")) && reject(c)==null).ToList();
        return fill.Concat(candidates.Where(c=>!fill.Contains(c)));
    }

    // Physical position and rejection receipts are external to the ONNX state.
    internal static string? Receipt(JObject q,JObject row,JObject? history)
    {
        if(history==null)return null;
        string? kind=row.Value<string>("kind");
        int id=row.Value<int>("uid");
        bool Locked(string k)=>history["locked"]?.Values<string>().Contains(k)==true;
        if(kind is "buy" or "offer"){
            int ix=row.Value<int>("idx");
            if(history["blockedShop"]?.Values<int>().Contains(ix)==true)return "卡位已屏蔽";
            var card=q["shop"]?.FirstOrDefault(c=>c.Value<int>("idx")==ix);
            if(Locked(card?.Value<string>("kind")=="operator"?"bench":"equip_bag"))return "商品区域锁定";
        }
        if(kind=="equip"){
            var item=q["bag"]?.FirstOrDefault(u=>u.Value<int>("uid")==row.Value<int>("item"));
            if(Locked("equip_bag") || history["rejected"]?.Any(pair=>
                pair[0]!.Value<int>()==item?.Value<int>("slot") &&
                (pair[1]!.Type==JTokenType.Null || pair[1]!.Value<int>()==row.Value<int>("target")))==true)
                return "装备已拒收";
        }
        if(kind is "sell" or "bench" or "field"){
            bool field=q["board"]!.Any(u=>u.Value<int>("uid")==id);
            if((Locked("board") && (field || kind=="field")) ||
               (Locked("bench") && (!field || kind=="bench")))return "名单未确认";
        }
        if(kind=="refresh" && Locked("shop") || kind=="level" && Locked("level") ||
            kind=="freeze" && Locked("frozen"))return "操作锁定";
        return null;
    }
    internal static string? Reject(JObject q,JObject row,int? remaining=null,bool full=false,
        Func<string,bool>? blocked=null,int? refreshCost=null,bool frozenKnown=true)
    {
        string? kind=(string?)row["kind"];
        bool promo=q.Value<bool>("promo");
        if(promo && kind!="offer")return "仅限晋升";
        bool Off(string key)=>blocked?.Invoke(key)==true;
        int Count(string key)=>q[key]?.Count()??0;
        int hand=Count("bench")+Count("unknown_bench");
        bool In(string list,string field)=>row[field]!=null && q[list]?.Any(x=>(int?)x["uid"]==(int?)row[field])==true;
        if(Off("refresh") && !promo){
            if(kind=="bench")return "刷新未确认";
            if(kind=="sell"){
                var unit=q["board"]!.Concat(q["bench"]!).FirstOrDefault(u=>u.Value<int>("uid")==row.Value<int>("uid"));
                bool field=unit?["cell"]!=null;
                string? name=unit?.Value<string>("name");
                bool replaces=(name is "伊桑" or "吉星") && !full;
                bool future=(name is "褐果" or "波登可") && !field && q.Value<int>("round")<14;
                if(!replaces && !future && (field || q.Value<int>("money")>=3))return "暂缓变卖";
            }
        }
        switch(kind)
        {
            case "buy":case "offer":
                var card=q["shop"]?.FirstOrDefault(x=>(int?)x["idx"]==(int?)row["idx"]);
                if(card==null || promo!=(kind=="offer"))return "未匹配商品";
                if(!promo && (string?)card["kind"]=="operator" && (hand>=10 || full))return "整备区已满";
                if(!promo && (string?)card["kind"]=="equipment" && Count("bag")+Count("unknown_bag")>=5)return "装备栏已满";
                if(!promo && (row.Value<int>("price")<0 || row.Value<int>("price")>q.Value<int>("money")))return "价格";
                break;
            case "refresh":
                if(Off("refresh") || q.Value<int>("money")<(q.Value<int>("free")>0?0:refreshCost??1))return "刷新不可用";
                break;
            case "level":
                if(Off("level")||q.Value<int>("level")>=6 || q.Value<int>("upgrade")>=999)return "升本不可用";
                break;
            case "freeze":
                if(Off("freeze")||!frozenKnown||q.Value<bool>("frozen"))return "冻结不可用";
                break;
            case "sell":
                if(!In("board","uid")&&!In("bench","uid"))return "出售身份不明";
                if(In("board","uid") && Count("board")<=1)return "场上最后一人";
                break;
            case "bench":
                if(!In("board","uid")||hand>=10)return "无法撤回";
                break;
            case "field":
                if(!In("bench","uid")||remaining==0 || Count("board")>=q.Value<int>("cap"))return "无法部署";
                break;
            case "equip":
                if(!In("bag","item")||(!In("board","target")&&!In("bench","target")))return "穿装身份不明";
                if(q["bag"]!.Any(p=>(int?)p["uid"]==(int?)row["item"] && (string?)p["name"]=="投机骰子"))return "禁止替换开局策略";
                break;
            case "link":
                if(!In("board","source")||!In("board","target") || q["links"]?.Any(l=>(int?)l[0]==(int?)row["source"]&&(int?)l[1]==(int?)row["target"])==true)return "无效关联";
                break;
            case "end":break;
            default:return "不支持";
        }
        return null;
    }
}
