using System.Text.Json;

// These are observations of the offline world. The director cannot access its
// mutation methods, the test oracle or the drop table.
internal sealed record MarketSpec(int Zone,int StartCoins,int Training,int Consumables,
    ulong[] Sold,int Worn,int EndCoins,bool Bought);

internal sealed class TrialInventory
{
    private readonly MarketSpec? market;
    private readonly Point counter;
    private readonly int vendor;
    private readonly BagModel? offer;
    private readonly BagItem?[] equipment=new BagItem?[18];
    private readonly int[] worn=new int[18];
    private readonly BagItem[] initial;
    private readonly Dictionary<int,int> questItems=[];
    private int owned,equipped;
    public BagItem[] Items {get;private set;}
    public int Received=>questItems.Values.Sum();
    public BagFunds Funds(int zone)=>market==null ? new(false,null,null) :
        new(zone==market.Zone,market.Training,market.Consumables);

    public TrialInventory(TrialData data)
    {
        market=data.Spec.Market;
        if(market!=null)
        {
            counter=data.Stops[0];
            vendor=data.Spec.Tour!.Residents[0];
            offer=data.Offer;
            if(offer==null || data.Spec.Merchant)
                throw new InvalidDataException("Conflicting merchant inventory");
            initial=JsonSerializer.Deserialize<BagItem[]>(File.ReadAllBytes(
                Path.Combine(Paths.Root,"scenarios","market-stock.json")))!;
        }
        else initial=data.Spec.Merchant?[new(new(7,8,0,1,1,15),Evaluated:true)]:[];
        foreach(var gear in initial.Where(i=>i.Equipped))
        {
            int slot=gear.Stack.Slot-1;
            equipment[slot]=gear;
            worn[slot]=gear.Stack.Item;
        }
        Items=initial.Where(i=>!i.Equipped).ToArray();
    }

    private readonly Dictionary<Junk,int> stored=[];
    private ulong nextGuid;

    // An empty backpack without a market fixture.
    internal TrialInventory()=>Items=initial=[];

    public void Receive(int item,int count=1)
    {
        questItems[item]=questItems.GetValueOrDefault(item)+count;
    }

    public void Store(CampaignDrop drop,ref int slots)
    {
        if(drop is not {Item:>0,Count:>0,UnitPrice:>0,StackSize:>0}) return;
        int left=drop.Count;
        for(int i=0;i<Items.Length && left>0;i++)
        {
            var old=Items[i].Stack;
            if(old.Item!=drop.Item || old.Price!=drop.UnitPrice || old.Count>=drop.StackSize ||
                !stored.TryGetValue(old,out int limit) || limit!=drop.StackSize) continue;
            int count=Math.Min(left,limit-old.Count);
            var merged=old with {Count=old.Count+count};
            stored.Remove(old);
            stored.Add(merged,limit);
            Items[i]=Items[i] with {Stack=merged};
            left-=count;
        }
        while(left>0 && slots>0)
        {
            int slot=Enumerable.Range(1,16).FirstOrDefault(n=>!Items.Any(i=>i.Stack.Bag==0 && i.Stack.Slot==n));
            if(slot==0) break;
            do nextGuid++; while(initial.Any(i=>i.Stack.Guid==nextGuid));
            int count=Math.Min(left,drop.StackSize);
            var stack=new Junk(nextGuid,drop.Item,0,slot,count,drop.UnitPrice);
            stored.Add(stack,drop.StackSize);
            Items=[..Items,new BagItem(stack,Evaluated:true)];
            slots--;
            left-=count;
        }
        if(left<drop.Count) Receive(drop.Item,drop.Count-left);
    }

    // Only the exact stack last issued by Store can be sold. Reusing a
    // backpack slot never authorizes a stale sale or a market fixture.
    public bool Sell(Junk sale,ref int slots,ref int coins)
    {
        if(!stored.ContainsKey(sale) || !Items.Contains(new BagItem(sale,Evaluated:true))) return false;
        long balance=coins+(long)sale.Count*sale.Price;
        if(balance>int.MaxValue) return false;
        stored.Remove(sale);
        Items=Items.Where(i=>i.Stack!=sale).ToArray();
        coins=(int)balance;
        slots++;
        return true;
    }

    public void Observe(Point pos,Dialog ui,ref Supplies bag,ref CampFrame town)
    {
        if(offer==null)
        {
            if(town.Junk.Length==0 && initial.Length>0)
                Items=Items.Where(i=>stored.ContainsKey(i.Stack)).ToArray();
            town=town with {Junk=Items.Select(x=>x.Stack).ToArray()};
            return;
        }
        bool near=counter.Distance(pos)<=4.2f;
        bool visible=near && ui.Pane==Pane.Merchant;
        var pouch=new BagState(offer.Item,offer.Capacity,offer.Price,20+equipped,equipped,owned,
            16+equipped*offer.Capacity,visible?1:0,visible?offer.Price:0);
        town=town with {Shops=near?[new((ulong)vendor,vendor,counter,true,true,false)]:[],
            Junk=Items.Select(x=>x.Stack).ToArray(),Pouch=pouch};
        bag=bag with {Equipped=(int[])worn.Clone()};
    }

    public string Trade(Snapshot s,ActionPlan a,ref Dialog ui,ref int coins,ref int slots)
    {
        if(offer==null) return "missing-market";
        if(a.Op==Op.Equip && ui.Pane==Pane.None && s.Bag?.Wear is { } u && a.Item==u.Item &&
            Items.FirstOrDefault(i=>i.Upgrade==u) is { } gear && worn[u.Slot-1]==u.Old)
        {
            Items=Items.Where(i=>i!=gear).ToArray();
            if(equipment[u.Slot-1] is { } previous)
            {
                var moved=previous.Stack with {Bag=gear.Stack.Bag,Slot=gear.Stack.Slot};
                // Re-evaluate the displaced piece before offering it for sale.
                Items=[..Items,previous with {Equipped=false,Evaluated=false,Stack=moved}];
            }
            else slots++;
            equipment[u.Slot-1]=gear;
            worn[u.Slot-1]=u.Item;
            return "Equip";
        }
        if(a.Op==Op.EquipBag && ui.Pane==Pane.None && owned==1 && equipped==0 && a.Item==offer.Item)
        {
            owned--;equipped++;slots+=1+offer.Capacity;
            return "EquipBag";
        }
        if(a.Id!=(ulong)vendor || counter.Distance(s.Pos)>4.2f) return "merchant-changed";
        if(a.Op==Op.VisitVendor && ui.Pane==Pane.None)
        {
            ui=new(Pane.Merchant);
            return "VisitVendor";
        }
        if(ui.Pane!=Pane.Merchant) return "missing-window";
        if(a.Op==Op.Sell && a.Sale is { } sale && Items.Any(i=>i.Stack==sale))
        {
            Items=Items.Where(i=>i.Stack.Guid!=sale.Guid).ToArray();
            coins=checked(coins+sale.Count*sale.Price);
            slots++;
            return "Sell";
        }
        if(a.Op==Op.BuyBag && a.Item==offer.Item && owned+equipped==0 &&
            slots>0 && coins>=offer.Price && a.Pouch?.Price==offer.Price)
        {
            coins-=offer.Price;owned++;slots--;
            return "BuyBag";
        }
        return "stock-changed";
    }

    public bool Matches(int coins)
    {
        if(market==null) return true;
        var kept=initial.Where(i=>!market.Sold.Contains(i.Stack.Guid));
        var actual=Items.Concat(equipment.OfType<BagItem>());
        static (ulong,int,int) Key(BagItem i)=>(i.Stack.Guid,i.Stack.Item,i.Stack.Count);
        return actual.Select(Key).Order().SequenceEqual(kept.Select(Key).Order()) &&
            worn.Contains(market.Worn) && coins==market.EndCoins &&
            equipped==(market.Bought?1:0) && owned==0;
    }
}
