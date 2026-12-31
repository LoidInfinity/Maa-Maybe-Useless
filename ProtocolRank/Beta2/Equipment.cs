using Newtonsoft.Json.Linq;

namespace ProtocolRank;

internal sealed partial class MaaPlayer
{
    internal readonly record struct Attachment(string Name,bool Elite);
    sealed record Fusion(string Name,int Owner,HashSet<int> Before);
    Fusion? fusion;
    int gearReads;
    readonly HashSet<int> unconfirmedGear=[];
    readonly Dictionary<int,int> detailAttempts=[];

    // Inspect the same equipment detail image used for its name. Both gold
    // chevrons and the frame must agree. A dim/partial popup gives no grade.
    internal static bool? GearGrade(byte[]? image)
    {
        if(image==null || image.Length<1280*720*3)return null;
        int rim=0;
        for(int y=399;y<457;y++)
            foreach(int x in new[]{18,82})
            {
                int p=(y*1280+x)*3;
                if(Math.Min(image[p],Math.Min(image[p+1],image[p+2]))>=170)rim++;
            }
        if(rim<80)return null;
        int Gold(int left,int top,int w,int h)
        {
            int n=0;
            for(int y=top;y<top+h;y++)
            for(int x=left;x<left+w;x++)
            {
                int p=(y*1280+x)*3,b=image[p],g=image[p+1],r=image[p+2];
                if(r-b>38 && r-g>5 && g-b>18)n++;
            }
            return n;
        }
        int band=Gold(41,398,20,9),badge=Gold(58,442,22,15);
        if(band>=70 && badge>=170)return true;
        if(band<38 && badge<90)return false;
        return null;
    }

    // Two filled segments above a reserve portrait. The dark separator and
    // both outlines must be present, even when the portrait itself is bright.
    internal static bool ReserveEquipmentFull(byte[] frame,int slot,int offset)
    {
        if(frame.Length<1280*720*3 || slot is <0 or >9 || offset is not (0 or 40))return false;
        int cx=166+slot*81+offset;
        bool Dark(int x,int y)
        {
            int p=(1280*y+cx+x)*3;
            return Math.Max(frame[p],Math.Max(frame[p+1],frame[p+2]))<76;
        }
        for(int dx=-2;dx<=2;dx++)
        {
            bool Segment(int x)
            {
                int rim=0,bright=0;
                for(int a=x-5+dx;a<=x+5+dx;a++)
                {
                    if(Dark(a,392) && Dark(a,400))rim++;
                    for(int y=395;y<=397;y++)
                    {
                        int p=(1280*y+cx+a)*3;
                        if(frame[p+2]>=180 && frame[p+1]>=150)bright++;
                    }
                }
                return rim>=9 && bright>=29;
            }
            if(Dark(37+dx,395) && Dark(37+dx,397) && Segment(26) && Segment(48))return true;
        }
        return false;
    }

    bool WouldReplace(JObject row,byte[] frame)
    {
        if(bag.SingleOrDefault(g=>g.Id==row.Value<int?>("item"))?.Name!="拟态物质")return false;
        var owner=bench.SingleOrDefault(p=>p.Id==row.Value<int?>("target"));
        if(owner==null || !ReserveEquipmentFull(frame,owner.Slot,handOffset))return false;
        if(block.Add("gearFull"+owner.Id))log($"整备位 {owner.Slot+1} 已有两件装备，跳过会弹出替换框的拟态物质目标。");
        refused.Add($"equip {owner.Id} 整备位两格已满");
        return true;
    }

    void PrepareGearReceipt(string name)
    {
        fusion=null;
        var owners=board.Concat(bench).Where(u=>u.Items.Contains(new(name,false))).ToArray();
        if(ai.Upgradeable.Contains(name) && owners.Length==1 &&
            owners[0].Items.Count(t=>t.Name==name && !t.Elite)==1 &&
            !uncertain.Contains(owners[0].Id) && !recoveredUids.Contains(owners[0].Id) &&
            lastGear.SetEquals(bag.Select(g=>g.Slot)) && !bag.Any(g=>g.Name==name && !g.Elite))
            fusion=new(name,owners[0].Id,[..lastGear]);
        // Fusing two items already in the bag may leave the slot mask unchanged.
        foreach(int i in bag.Where(g=>g.Name==name && !g.Elite).Select(g=>g.Slot).ToArray())
        {
            bag.RemoveAll(g=>g.Slot==i);
            block.Remove("inspect"+i);detailAttempts.Remove(i);
        }
    }
    void RecordGear(int slot,string name,bool elite)
    {
        if(fusion is {} buy && buy.Name==name && !buy.Before.Contains(slot))
        {
            if(elite && board.Concat(bench).SingleOrDefault(u=>u.Id==buy.Owner) is {} owner &&
                owner.Items.Remove(new(name,false)))
                log($"已核对进阶装备 {name} 回到背包，移除 {owner.Name} 身上的普通件。");
            fusion=null;
        }
        if(returned.Remove(slot,out var prior) && prior.Items.Remove(new(name,elite)))
            log($"已核对精锐升级退回的装备 {name}。");
        bag.RemoveAll(g=>g.Slot==slot);
        bag.Add(new Unit(serial++,name,slot,elite));
        detailAttempts.Remove(slot);
        log($"确认{(elite?"进阶":"普通")}装备 {name}。");
    }

    void Promote(Unit u)
    {
        var units=u.At==null?bench:board;
        int i=units.IndexOf(u);
        if(i<0 || u.Elite)return;
        Invalidate(u.Id);RemovePortrait(u.Id);
        units[i]=u with {Elite=true};
        log($"博士投影生效，{u.Name} 晋升精锐。");
    }
    void ResolveProjections()
    {
        foreach(var u in board.Concat(bench).ToArray())
            if(u.Items.RemoveAll(t=>t.Name=="博士投影")>0)Promote(u);
    }
    void FinishGear(Unit gear,Unit owner,int remaining,byte[] frame)
    {
        if(gear.Name=="博士投影" && gear.Elite)Promote(owner);
        else if(ai.Consumables.Contains(gear.Name))
        {
            if(gear.Name=="人事部文档" && board.Count+remaining==9)capacity=9;
            if(gear.Name=="信标" && board.Count+remaining==capacity+1 &&
                owner.At is {} pos && Badge(frame,pos,handOffset)<120)Forget(owner);
            log("已消耗 "+gear.Name+"。");
        }
        else if(owner.Items.Count<EquipmentLimit)owner.Items.Add(new(gear.Name,gear.Elite));
    }
    void NewGearTurn()
    {
        detailAttempts.Clear();unconfirmedGear.Clear();fusion=null;gearReads=0;
    }
}