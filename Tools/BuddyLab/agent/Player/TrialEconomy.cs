using System.Text.Json;

// TrialWorld applies commands synchronously. The next observation must prove
// each trade before the controller can send another irreversible command.
internal sealed class TrialEconomy(TrialInventory stock)
{
    private sealed record Pending(Snapshot Before,ActionPlan Action,int Received);
    private Pending? pending;
    private readonly List<object> ledger=[];
    private readonly Dictionary<string,int> protectedItems=[];
    private readonly Dictionary<string,int> rejected=[];
    private readonly Dictionary<string,int> confirmed=[];
    private readonly HashSet<ulong> visited=[];
    private readonly Dictionary<ulong,string> outstanding=[];
    private int empty,failures;
    private ulong opened;
    private int coins;

    public Snapshot Prepare(Snapshot raw,IReadOnlyCollection<ulong> free)
    {
        var town=raw.Camp!;
        coins=town.Coins;
        if(pending!=null)
        {
            Verify(pending,raw);
            pending=null;
        }
        if(raw.Ui.Pane!=Pane.Loot) opened=0;
        foreach(var body in raw.Units)
        {
            if(!body.Dead || !body.OwnLoot) continue;
            outstanding[body.Id]=raw.Slots<=0?"full":raw.Combat?"combat":
                !body.Reach?"distance":raw.Hp<85 || raw.Mana<45?"recover":
                Passage.Unsafe(raw,body.Pos) || QuestApproach.Assess(raw,body.Pos).Reason!=null?"threat":"reachable";
        }
        var s=EconomyRules.Filter(raw,free);
        if(stock.Items.Length>0)
        {
            var bag=s.Bag! with {Wear=ItemPolicy.Best(s,stock.Items)};
            var sales=new List<Junk>();
            foreach(var stack in town.Junk)
            {
                if(ItemPolicy.Reject(s,stock.Items,stack) is { } why)
                    protectedItems[why]=stack.Item;
                else sales.Add(stack);
            }
            town=town with {Junk=sales.ToArray()};
            s=s with {Bag=bag,Camp=town};
        }
        if(town.Pouch is {Owned:0,Equipped:0} pouch &&
            BagBudget.Reject(s,stock.Funds(s.Zone),pouch) is { } reason)
        {
            if(s.Ui.Pane==Pane.Merchant) rejected[reason]=town.Coins;
            s=s with {Camp=town with {Pouch=null}};
        }
        return s;
    }

    public ActionPlan? AtShop(Snapshot s,Travel travel,Camp camp)
    {
        if(s.Camp is not { } town) return null;
        var here=town.Shops.FirstOrDefault(v=>v.Reach && v.Vendor);
        if(here!=null && !visited.Contains(here.Id) && s.Calm)
        {
            travel.Complete();
            return new(s.Moving?Op.Halt:Op.VisitVendor,"сверить товары и цены",Id:here.Id);
        }
        return town.Pouch!=null?camp.Plan(s,travel,true,true,null,null):null;
    }

    public ActionPlan Check(Snapshot s,ActionPlan a)
    {
        if(failures!=0) return new(Op.Stop,"нет подтверждения изменения инвентаря");
        if(a.Op==Op.TakeLoot && (a.Id!=opened || !EconomyRules.CanTake(s,a)))
            return new(Op.Close,"изменились права или безопасность сбора",Id:s.Ui.LootId);
        if(a.Op==Op.Gather || a.Op==Op.Interact && s.Units.Any(u=>u.Id==a.Id && u.Dead))
        {
            pending=new(s,a,stock.Received);
            return a;
        }
        if(a.Op is not (Op.TakeLoot or Op.Sell or Op.BuyBag or Op.EquipBag or Op.Equip or Op.VisitVendor))
            return a;
        bool allowed=a.Op switch
        {
            Op.Sell=>a.Sale is { } sale && a.Item==sale.Item && s.Ui.Pane==Pane.Merchant &&
                s.Camp!.Junk.Contains(sale) && ItemPolicy.Reject(s,stock.Items,sale)==null,
            Op.BuyBag=>a.Pouch is { } bag && a.Item==bag.Item &&
                BagBudget.Reject(s,stock.Funds(s.Zone),bag)==null,
            Op.EquipBag=>a.Pouch is {Owned:>0,Equipped:0} fit && fit==s.Camp?.Pouch && fit.Item==a.Item,
            Op.Equip=>s.Bag?.Wear is { } u && u.Item==a.Item && u==ItemPolicy.Best(s,stock.Items),
            _=>true
        };
        if(!allowed)
        {
            failures++;
            return new(Op.Stop,"предмет или условия сделки изменились");
        }
        pending=new(s,a,stock.Received);
        return a;
    }

    private void Verify(Pending request,Snapshot after)
    {
        var (before,a,count)=request;
        bool issued=EconomyProof.Issued(before,after,a);
        if(a.Op is Op.Gather or Op.Interact)
        {
            opened=issued && after.Ui.Pane==Pane.Loot && after.Ui.LootId==a.Id?a.Id:0;
            return;
        }
        if(a.Op==Op.VisitVendor)
        {
            if(issued && after.Ui.Pane==Pane.Merchant) visited.Add(a.Id);
            return;
        }
        string kind=a.Op.ToString();
        bool ok;
        if(a.Op==Op.TakeLoot)
        {
            kind=before.Resources?.FirstOrDefault(r=>r.Id==a.Id) switch
            {
                {Cache:true}=>"Cache",null=>"Body",_=>"Quest"
            };
            ok=EconomyProof.Loot(before,after,a,stock.Received>count);
            if(kind=="Body" && ok) outstanding.Remove(a.Id);
            else if(kind=="Body" && issued) outstanding[a.Id]="unknown";
            if(!ok && kind=="Body" && issued && after.Ui.Pane==Pane.None &&
                after.Units.Any(u=>u.Id==a.Id && u.Dead && u.Exhausted && !u.OwnLoot)) empty++;
            else if(!ok) failures++;
        }
        else
        {
            ok=issued && EconomyProof.Trade(before,after,a,stock.Items);
            if(!ok) failures++;
        }
        if(ok) confirmed[kind]=confirmed.GetValueOrDefault(kind)+1;
        ledger.Add(new{before.Seq,kind,a.Id,a.Item,quality=a.Sale?.Quality,ok,coins,
            slots=after.Slots,received=stock.Received-count,storage=after.Camp?.Pouch?.Storage});
    }

    public bool Complete(int caches)=>pending==null && failures==0 && stock.Matches(coins) &&
        !outstanding.ContainsValue("reachable") && confirmed.GetValueOrDefault("Cache")==caches;

    public void Finish(string path)=>File.WriteAllText(path,JsonSerializer.Serialize(new{
        confirmed,empty,outstanding,failures,coins,protectedItems,rejected,pending=pending!=null,ledger}));
}
