using System.Text.Json;

internal static class EconomyRules
{
    private static readonly Lazy<HashSet<int>> Caches=new(()=>JsonSerializer.Deserialize<HashSet<int>>(
        File.ReadAllBytes(Path.Combine(AreaIndex.Folder,"caches.json")))!);

    private static bool Safe(Snapshot s,Point pos)=>!s.Dead && !s.Combat && s.Slots>0 &&
        QuestApproach.Assess(s,pos).Reason==null && !Passage.Unsafe(s,pos);

    // A catalog match cannot prove that an instance is available right now.
    public static Snapshot Filter(Snapshot s,IReadOnlyCollection<ulong> free)
    {
        if(s.Resources?.Any(r=>r.Cache)!=true) return s;
        return s with {Resources=s.Resources.Where(r=>!r.Cache || r.Id!=0 &&
            free.Contains(r.Id) && Caches.Value.Contains(r.Entry) &&
            s.Work?.Any(w=>w.Objects.Contains(r.Entry))==false && Safe(s,r.Pos)).ToArray()};
    }

    public static bool CanTake(Snapshot s,ActionPlan a)
    {
        if(a.Op!=Op.TakeLoot || a.Id==0 || s.Ui.Pane!=Pane.Loot || s.Ui.LootId!=a.Id) return false;
        if(s.Units.FirstOrDefault(u=>u.Id==a.Id) is { } body)
            return !s.Dead && !s.Combat && s.CanLoot(body) && !Passage.Unsafe(s,body.Pos);
        return s.Resources?.FirstOrDefault(r=>r.Id==a.Id) is {Reach:true} r && Safe(s,r.Pos) &&
            (r.Cache ? Caches.Value.Contains(r.Entry) && s.Work?.Any(w=>w.Objects.Contains(r.Entry))==false :
                s.Work?.Any(w=>s.Wants(w.Quest,r.Entry,true))==true);
    }
}

internal static class EconomyProof
{
    public static bool Issued(Snapshot before,Snapshot after,ActionPlan action)=>
        after.Seq>before.Seq && after.Map==before.Map && after.Time-before.Time is >=0 and <=3 &&
        after.Last is {Issued:true} r && r.Seq==before.Seq && r.Command==action &&
        r.At>=before.Time && r.At<=after.Time;


    public static bool Trade(Snapshot before,Snapshot after,ActionPlan a,BagItem[] items)
    {
        if(before.Camp is not { } prev || after.Camp is not { } town) return false;
        long delta=(long)town.Coins-prev.Coins;
        var pouch=town.Pouch;
        return a.Op switch
        {
            Op.Sell when a.Sale is { } sale=>prev.Junk.Contains(sale) &&
                !items.Any(i=>i.Stack.Guid==sale.Guid) && delta==(long)sale.Price*sale.Count &&
                after.Slots==before.Slots+1,
            Op.BuyBag when a.Pouch is {Owned:0} buy=>prev.Pouch==buy && delta==-buy.Price &&
                pouch is {Owned:1} && pouch.Item==buy.Item && after.Slots==before.Slots-1,
            Op.EquipBag when a.Pouch is { } fit=>prev.Pouch==fit && delta==0 &&
                pouch?.EquippedFrom(fit)==true &&
                after.Slots==before.Slots+1+fit.Capacity,
            Op.Equip when before.Bag?.Wear is { } u=>u.Item==a.Item && delta==0 &&
                before.Bag.Equipped?.ElementAtOrDefault(u.Slot-1)==u.Old &&
                after.Bag?.Equipped?.ElementAtOrDefault(u.Slot-1)==u.Item &&
                (u.Old==0 ? after.Slots==before.Slots+1 :
                    after.Slots==before.Slots && items.Any(i=>i.Stack.Item==u.Old)) &&
                !items.Any(i=>i.Stack.Guid==u.Guid),
            _=>false
        };
    }

    public static bool Loot(Snapshot before,Snapshot after,ActionPlan action,bool addedItem=false)=>
        EconomyRules.CanTake(before,action) && Issued(before,after,action) && after.Ui.Pane!=Pane.Loot &&
        !after.Units.Any(u=>u.Id==action.Id && u.OwnLoot) &&
        after.Resources?.Any(r=>r.Id==action.Id)==false &&
        after.Slots>=0 && !(after.Camp?.Coins<before.Camp?.Coins) &&
        (addedItem || LootEvidence.Owned(before,action) && LootEvidence.Read(before,after,action)=="loot_received" || after.Slots<before.Slots ||
            before.Bag?.Water>=0 && after.Bag?.Water>before.Bag.Water ||
            before.Camp?.Coins>=0 && after.Camp?.Coins>before.Camp.Coins);
}
