namespace ProtocolRank;

internal sealed partial class MaaPlayer
{
    // Dropping on an occupied cell can exchange two people without changing
    // either count. Changes select the cells to inspect, never their identity.
    sealed record Exchange(Unit Incoming,Unit Outgoing,Place Target,int Offset,
        bool WaitingReserve=false,string? BenchTitle=null);
    Exchange? exchange;
    int? enteredCell;
    readonly Dictionary<int,byte[]> beforeField=[];
    byte[] beforeReserve=[];
    int beforeOffset;

    void BeforeField(byte[] frame,Unit reserve)
    {
        enteredCell=null;
        beforeField.Clear();beforeOffset=handOffset;
        beforeReserve=ReserveSample(frame,reserve.Slot,handOffset);
        foreach(var p in board)beforeField[p.Id]=Sample(frame,p.At!,handOffset);
    }
    bool UniqueArrival(Unit unit,Spot spot,Unit[] missing,int openCount)
    {
        // One newly fielded duplicate is the only unaccounted-for UID.
        // Never choose between two missing copies or transfer a loadout.
        if(enteredCell!=unit.Id || missing.Length!=1 || openCount!=1 || grid==null ||
            grid.Count!=board.Count || effectiveSlots+grid.Count!=capacity ||
            !fielded.Contains(unit.Id) || !uncertain.Contains(unit.Id) ||
            spot.Score<480 || spot.Delta<30 || beforeOffset!=handOffset ||
            !grid.Cells.Any(c=>c.Key==Address(unit.At!) && c.Delta<=18))return false;
        return board.Where(p=>p.Id!=unit.Id && p.Name==unit.Name).All(p=>
            grid.Has(Address(p.At!)) && beforeField.ContainsKey(p.Id) &&
            !uncertain.Contains(p.Id) && p.Elite==unit.Elite && p.Items.SequenceEqual(unit.Items));
    }
    void FindExchange(byte[] frame,Unit incoming,Place target)
    {
        if(beforeOffset!=handOffset || beforeReserve.Length==0 || !bench.Contains(incoming) ||
            Difference(beforeReserve,ReserveSample(frame,incoming.Slot,handOffset))<40)return;
        var candidate=board.Where(u=>beforeField.ContainsKey(u.Id) &&
                Math.Abs(u.At!.X-target.X)+Math.Abs(u.At.Y-target.Y)<=1)
            .Select(u=>(Unit:u,Change:Difference(beforeField[u.Id],Sample(frame,u.At!,handOffset))))
            .OrderByDescending(p=>p.Change).FirstOrDefault();
        if(candidate.Unit==null || candidate.Change<35 || candidate.Unit.Name==incoming.Name)return;
        exchange=new(incoming,candidate.Unit,target,handOffset);
        ResetEvidence();
        log($"疑似整备位与场上互换，核对 {incoming.Name} 和 {candidate.Unit.Name}。");
    }
    string? ReviewExchange(int remaining,HashSet<int> occupied)
    {
        var receipt=exchange!;
        var a=receipt.Incoming;var b=receipt.Outgoing;
        int key=Address(b.At!);
        if(handOffset==receipt.Offset && board.Count+remaining==capacity &&
           board.Contains(b) && bench.Contains(a) && occupied.Contains(a.Slot) && turn<88)
        {
            if(receipt.BenchTitle==null)
            {
                exchange=receipt with {WaitingReserve=true};
                return PointTask("InspectUnit"+a.Slot);
            }
            if(!readBack.ContainsKey(key) && RequestUnknown(key) is {} check)return check;
            var fieldTitle=readBack.GetValueOrDefault(key);
            if(fieldTitle==a.Name && receipt.BenchTitle==b.Name &&
                !uncertain.Contains(a.Id) && !uncertain.Contains(b.Id) &&
                !summons.ContainsValue(b.Id) && grid is {Reliable:true} && MatchesBoard())
            {
                var cell=b.At! with {Dir=receipt.Target.Dir};
                board[board.IndexOf(b)]=a with {At=cell};
                bench[bench.IndexOf(a)]=b with {At=null,Slot=a.Slot};
                Invalidate(b.Id);RemovePortrait(b.Id);Invalidate(a.Id);
                fielded.Remove(b.Id);benched.Remove(a.Id);fielded.Add(a.Id);benched.Add(b.Id);
                checkedCells[a.Id]=cell;trusted.Add(a.Id);shield.Add(a.Id);
                confirmed++;exchange=null;ResetEvidence();
                Repaired($"双方核名确认 {a.Name} 位于 ({cell.X},{cell.Y})，{b.Name} 回到整备位 {a.Slot+1}。");
                return null;
            }
            if(fieldTitle==b.Name && receipt.BenchTitle==a.Name)
            {
                exchange=null;ResetEvidence();return null;
            }
        }
        uncertain.Add(a.Id);uncertain.Add(b.Id);
        block.Add("field"+a.Id);exchange=null;ResetEvidence();
        log("整备与场上互换证据不足，保护两个身份。");
        return null;
    }
}
