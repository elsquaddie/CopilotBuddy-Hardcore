// Needs are per batch. Owned is the whole observed stack, never the part
// remaining after another recipe. The caller orders claims by trip priority.
internal sealed record TradeClaim(int Recipe,int Batches,Material[] Needs);

// An offline decision on one observation. No pending purchase or hoped-for
// quest reward credits this balance. Rebuild after every confirmed change.
internal sealed class TradeReserve
{
    private sealed record Allocation(int Held,int Missing);
    private sealed record Offer(string? Reason,WaterPack? Pack=null);
    private readonly Snapshot frame;
    private readonly Dictionary<int,int> quest=[],free=[],counts=[];
    private readonly Dictionary<(int Recipe,int Item),Allocation> allocations=[];
    private readonly Dictionary<int,Offer> decisions=[];
    private readonly HashSet<int> pending=[];
    private int spareWater;
    public int? Training {get;}
    public int? WaterCost {get;}
    public WaterPack? Refill {get;}
    public bool CriticalWater=>frame.Bag?.Water is >=0 and <=4;
    public int Spendable {get;private set;}
    public int ReagentCost {get;private set;}

    // StudyPlan is supplied by the simulator. This code never interprets
    // Lesson.Token or attempts to reconstruct a book from opaque menu rows.
    private TradeReserve(Snapshot s,StudyPlan? study)
    {
        frame=s;
        spareWater=s.Bag is {Water:>WaterPack.Target} bag?bag.Water-WaterPack.Target:0;
        if(study is {Due:>=0,Future:>=0} && (long)study.Due+study.Future<=int.MaxValue)
            Training=study.Reserve;
        (WaterCost,Refill)=TradeWater.Quote(s,Training,CriticalWater);
        if(s.Camp is {Coins:>=0} town && Training is int training && WaterCost is int water)
            Spendable=(int)Math.Max(0,(long)town.Coins-training-water);
    }

    public static TradeReserve Review(Snapshot s,StudyPlan? study,params TradeClaim[] claims)
    {
        var result=new TradeReserve(s,study);
        var repeated=claims.GroupBy(c=>c.Recipe).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
        foreach(var claim in claims)
            result.decisions[claim.Recipe]=repeated.Contains(claim.Recipe)?new("duplicate_recipe"):result.Allocate(claim);
        return result;
    }

    internal static string? DeferRecipe(Snapshot s,Recipe offer)
    {
        // A live trainer closes a verified empty class menu. This only clears
        // the current level's tuition, never grants the simulator's curriculum.
        var study=TradePlanning.Class(s);
        if(study==null && !(s.Level>0 && s.Camp is {Professions:{DruidTrial:false,Book:{Length:>0} book}} c &&
            c.ClassReviewed==s.Level && book.All(id=>id>0) && !c.Lessons.Any(l=>l.Trade==0)))
            return "рецепт отложен · нет подтверждённой оценки классовых уроков";
        if(offer.Price<=0 || s.Camp?.Skills?.Contains(offer.Skill)!=true)
            return "рецепт отложен · не подтверждены навык или цена";
        int reserve=study?.Reserve??0;
        var water=TradeWater.Quote(s,reserve,false).Cost;
        if(study==null && water==null && s.Bag is {Water:>15 and <WaterPack.Target} bag &&
            s.Camp.Water is {Length:>0} packs)
        {
            // Budget a whole known pack even when buying it now would exceed
            // the cap. This quote is never passed to the purchase executor.
            var room=s with {Bag=bag with {Water=WaterPack.Target-5}};
            water=packs.Where(p=>p.Quantity>WaterPack.Target-bag.Water && p.Fits(room) &&
                packs.Count(other=>other.Slot==p.Slot)==1).Min(p=>(int?)p.Price);
        }
        if(water==null || s.Bag is not {Water:>4})
            return "рецепт отложен · требуется проверить запас воды";
        return (long)s.Camp.Coins>=reserve+(long)water.Value+offer.Price?null:
            "рецепт отложен · сохраняю резерв на уроки и воду";
    }

    public bool CanSpend(int price)=>price>=0 && !CriticalWater && Training is int training && WaterCost is int water &&
        frame.Camp is {Coins:>=0} town && (long)training+water<=town.Coins && price<=Spendable;
    public int Quest(int item)=>quest.GetValueOrDefault(item);
    public int Held(int recipe,int item)=>allocations.GetValueOrDefault((recipe,item))?.Held??0;
    public int Missing(int recipe,int item)=>allocations.GetValueOrDefault((recipe,item))?.Missing??0;
    public string? Reject(int recipe)=>decisions.TryGetValue(recipe,out var decision)?decision.Reason:"unknown_recipe";
    public bool Ready(int recipe)=>decisions.GetValueOrDefault(recipe) is {Reason:null,Pack:null};
    public WaterPack? Purchase(int recipe)=>decisions.GetValueOrDefault(recipe)?.Pack;

    // Whole-stack sale only. A reserve from a different snapshot cannot clear
    // the ingredient protection used by the ordinary inventory policy.
    internal bool Covers(int item)=>free.ContainsKey(item);
    internal bool Surplus(Snapshot s,Junk sale)=>ReferenceEquals(frame,s) &&
        free.TryGetValue(sale.Item,out int left) && sale.Count>0 && sale.Count<=left;

    private Offer Allocate(TradeClaim claim)
    {
        if(claim.Recipe<1 || claim.Batches<1 || claim.Needs is not {Length:>0} needs ||
            needs.Any(m=>m.Item<1 || m.Required<1 || (long)m.Required*claim.Batches>int.MaxValue) ||
            needs.Select(m=>m.Item).Distinct().Count()!=needs.Length) return new("invalid_claim");
        if(frame.Work==null || needs.Any(m=>!Observed(m))) return new("inventory");
        foreach(var material in needs)
        {
            int required=material.Required*claim.Batches;
            if(!free.TryGetValue(material.Item,out int available))
                available=Uncommitted(material);
            int held=Math.Min(required,available);
            if(WaterPack.Standard(material.Item))
            {
                held=Math.Min(held,spareWater);
                spareWater-=held;
            }
            allocations[(claim.Recipe,material.Item)]=new(held,required-held);
            free[material.Item]=available-held;
        }
        var missing=needs.Where(m=>Missing(claim.Recipe,m.Item)>0).ToArray();
        if(missing.Length==0) return new(null);
        bool waiting=missing.Any(m=>pending.Contains(m.Item));
        pending.UnionWith(missing.Select(m=>m.Item));
        if(missing.Length!=1 || waiting) return new("materials");
        return Quote(missing[0].Item,Missing(claim.Recipe,missing[0].Item));
    }

    private bool Observed(Material material)
    {
        int item=material.Item;
        if(material.Owned<0 || frame.Camp?.Professions?.Committed?.GetValueOrDefault(item)<0) return false;
        if(frame.InventoryTracked && frame.ItemCounts==null) return false;
        if(counts.TryGetValue(item,out int seen) && seen!=material.Owned) return false;
        if(frame.ItemUnits(item) is int units && units!=material.Owned) return false;
        return frame.Camp?.Stock?.TryGetValue(item,out int owned)!=true || owned==material.Owned;
    }

    private int Uncommitted(Material material)
    {
        int item=material.Item;
        counts[item]=material.Owned;
        quest[item]=(int)Math.Min(material.Owned,TradeEvidence.QuestDemand(frame,item));
        if(frame.Bag?.Drink==item && !WaterPack.Standard(item) || frame.Bag?.Wear?.Item==item ||
            ItemPolicy.IsEquipment(frame,item))
            return 0;
        int meal=frame.Camp?.Kitchen?.Food==item || frame.Bag?.Food==item?1:0;
        return Math.Max(0,material.Owned-quest[item]-meal);
    }

    private Offer Quote(int item,int missing)
    {
        if(!frame.Calm || frame.Returning || frame.Guarding || frame.Moving || frame.Casting) return new("unsafe");
        if(frame.Slots<2) return new("slots");
        if(CriticalWater) return new("water");
        if(frame.Ui.Pane!=Pane.Merchant || frame.Camp is not {Loaded:true,Reagents:{ } offers} town ||
            !town.Shops.Any(v=>v.Reach && v.Vendor)) return new("merchant");
        var quote=offers.Where(p=>p.Item==item && p.Price>0 && p.Quantity>0 && p.Slot>0 &&
                offers.Count(row=>row.Slot==p.Slot)==1)
            .Select(p=>(Pack:p,Cost:((missing-1L)/p.Quantity+1)*p.Price))
            .OrderBy(x=>x.Cost).ThenBy(x=>x.Pack.Quantity).FirstOrDefault();
        if(quote.Pack==null) return new("materials");
        if(Training==null) return new("training");
        if(WaterCost==null) return new("water");
        if(quote.Cost>Spendable) return new("budget");
        Spendable-=(int)quote.Cost;
        ReagentCost+=(int)quote.Cost;
        return new(null,quote.Pack);
    }
}
