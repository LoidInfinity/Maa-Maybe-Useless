namespace ProtocolRank;

internal sealed partial class MaaPlayer
{
    const int EquipmentLimit=2;
    const int GearCapacity=5;
    sealed record GearReturn(string Owner,int Expected,int Tries=0,int Mask=-1);
    GearReturn? returnCheck;

    internal static bool CanBuyNow(bool gear,int occupied,string banner,bool blocked)
        =>!blocked && (!gear || occupied<GearCapacity && !banner.Contains("装备已满"));

    internal static bool CanReturnGear(int count,HashSet<int> occupied)
        =>count>=0 && occupied.All(slot=>slot is >=0 and <GearCapacity) &&
          count+occupied.Count<=GearCapacity;

    // The game can move or fuse a returned item into an occupied slot.
    // Forget all pre-sale item IDs instead of guessing their new owners.
    void SaleConfirmed(Unit unit)
    {
        Forget(unit);sells++;confirmed++;
        if(unit.Items.Count==0)return;
        returnCheck=new(unit.Name,unit.Items.Count);
        bag.Clear();returned.Clear();
        block.RemoveWhere(k=>k.StartsWith("inspect",StringComparison.Ordinal));
        log($"出售 {unit.Name} 后重新核对装备区，原登记 {unit.Items.Count} 件。");
    }

    bool WaitForReturns(HashSet<int> gear)
    {
        if(returnCheck is not {} receipt)return false;
        int mask=gear.Aggregate(0,(m,i)=>m|(1<<i));
        // At least one new screenshot, also when the badge has not yet appeared.
        if(receipt.Tries<3 && (mask!=receipt.Mask || mask==0))
        {
            returnCheck=receipt with {Mask=mask,Tries=receipt.Tries+1};
            return true;
        }
        returnCheck=null;
        log($"已复查 {receipt.Owner} 出售后的装备区，当前 {gear.Count} 个占用位，按详情重新登记。");
        return false;
    }

    // Reserve targets use the same expanded camera as recalls. No action is
    // generated from a slot index supplied by the model.
    string? Wear(int? itemId,int? ownerId,HashSet<int> gearSlots,HashSet<int> occupied)
    {
        string? Reject(string reason){refused.Add($"equip {itemId} {reason}");return null;}
        var item=bag.SingleOrDefault(g=>g.Id==itemId);
        var owner=board.Concat(bench).SingleOrDefault(u=>u.Id==ownerId);
        if(item==null || !gearSlots.Contains(item.Slot))return Reject("装备位未确认");
        if(owner==null || uncertain.Contains(owner.Id) || recoveredUids.Contains(owner.Id) || unsure)
            return Reject("目标未确认");
        if(block.Contains("gearFull"+owner.Id))return Reject("装备替换已取消");
        if(owner.At==null && (!occupied.Contains(owner.Slot) || summons.ContainsKey(owner.Slot)))
            return Reject("整备位未确认");
        if(owner.Items.Count>=EquipmentLimit && !ai.Consumables.Contains(item.Name))
            return Reject("装备已满");
        if(!block.Add("equip"+item.Id))return Reject("穿戴未确认");
        gearReads=0;worn=(item,owner);
        log($"尝试穿戴 {item.Name} → {owner.Name}。");
        return PointTask(owner.At is {} at?$"Equip{item.Slot}{at.X}{at.Y}":$"EquipReserve{item.Slot}{owner.Slot}");
    }
}
