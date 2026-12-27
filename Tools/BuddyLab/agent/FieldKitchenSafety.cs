// Shared by the field policy and the last-moment execution gate. Prices are
// base copper per unit and bundle sizes in the local item_template.
internal static class FieldKitchenSafety
{
    internal const int Portions=10;
    private const int MinimumBatch=3;
    private static readonly Dictionary<int,(int Level,int Unit,int Bundle)> basics=new()
    {
        [159]=(1,5,5),[1179]=(5,25,5),[2678]=(1,2,5),[30817]=(1,5,5)
    };
    internal static bool Staple(int item)=>basics.ContainsKey(item);
    internal static readonly string StapleLua=string.Join(" or ",basics.Keys.Select(i=>$"id=={i}"));

    private static bool Usable(Snapshot s,Dish dish)=>s.Work!=null && (dish.Bonus || dish.Trains) &&
        dish.Item>0 && dish.Index>0 && dish.Owned>=0 && dish.Owned<Portions &&
        dish.Needs is {Length:>0 and <=8} needs && needs.Length==dish.Materials.Length &&
        dish.Materials.SequenceEqual(needs.Select(m=>m.Item)) && dish.Materials.Distinct().Count()==needs.Length &&
        needs.All(m=>m.Item>0 && m.Required is >0 and <=20 && m.Owned>=0 && !s.Work.Any(w=>w.Item==m.Item) &&
            !(s.Camp?.Professions?.Committed?.GetValueOrDefault(m.Item)>0)) &&
        s.Work.All(w=>w.Item!=dish.Item);

    private static bool Supplied(Snapshot s,Dish d)=>Usable(s,d) &&
        (s.Slots>=1 || d.Owned>0) && d.Needs!.All(n=>n.Owned>=n.Required &&
            (Staple(n.Item) || s.Camp!.Ingredients?.Contains(n.Item)==true));

    internal static bool Cookable(Snapshot s,Dish d)=>d.Available>0 && Supplied(s,d);
    internal static bool Warm(Snapshot s,KitchenState k)=>k.Fires.Any(p=>p.Distance(s.Pos)<=8 && Math.Abs(p.Z-s.Pos.Z)<5);
    internal static bool StopForCooking(Snapshot s,KitchenState k)
    {
        if(s.Moving || !s.Calm || s.Guarding || s.Returning || s.Camp is not {} town ||
            s.Travel is {Grounded:false} or {Swimming:true} or {Mounted:true}) return false;
        var nearby=town.Shops.Where(v=>v.Pos.Distance(s.Pos)<=25 && Math.Abs(v.Pos.Z-s.Pos.Z)<6);
        if(s.Local is {City:>0} || nearby.Any(v=>v.Inn)) return true;
        return s.Travel is {Outdoors:true} && (Warm(s,k) || nearby.Any(v=>v.Vendor || v.Trainer));
    }

    // A closed book can only justify inspection. Confirm the actual yield before
    // spending a cooldown or crafting, then finish the batch down to its last unit.
    internal static bool Batch(Snapshot s,KitchenState k)
    {
        if(s.Work==null) return true;
        if(!k.Open && k.Dishes.Length==0)
            return s.Camp?.Stock?.Any(pair=>pair.Value>=MinimumBatch && !Staple(pair.Key) &&
                !s.Work.Any(w=>w.Item==pair.Key))==true;
        return k.Dishes.Any(d=>Supplied(s,d) && Portions-d.Owned>=MinimumBatch &&
            d.Needs!.All(m=>m.Owned/m.Required>=MinimumBatch) &&
            (!k.Open || !Warm(s,k) || d.Available>=MinimumBatch));
    }
    internal static bool CanReview(Snapshot s,KitchenState k)=>StopForCooking(s,k) &&
        (Batch(s,k) || k.Dishes.Any(d=>Missing(s,d)!=null));
    internal static bool CanPrepare(Snapshot s,KitchenState k)=>k.CampfireReady && !Warm(s,k) &&
        s.Camp?.Skills?.Contains(185)==true && s.Camp.Ingredients?.Any(m=>!Staple(m) &&
            s.Work?.Any(w=>w.Item==m)==false)==true;
    internal static bool CanLight(Snapshot s,KitchenState k)=>k.Open && k.Owned && CanPrepare(s,k) &&
        StopForCooking(s,k) && Batch(s,k);

    // Buy only against a known recipe and material already gathered. Never
    // speculate on a second missing reagent or on an unlearned recipe.
    internal static Material? Missing(Snapshot s,Dish d)
    {
        if(!Usable(s,d) || d.Needs!.Length<2 || s.Slots<2) return null;
        var have=d.Needs!;
        var field=have.Where(n=>!Staple(n.Item)).ToArray();
        if(field.Length==0 || field.Any(n=>s.Camp!.Ingredients?.Contains(n.Item)!=true)) return null;
        int batches=Math.Min(Portions-d.Owned,field.Min(n=>n.Owned/n.Required));
        if(batches<MinimumBatch) return null;
        var shortfall=have.Where(n=>n.Owned<batches*n.Required).ToArray();
        return shortfall.Length==1 && Staple(shortfall[0].Item)?shortfall[0]:null;
    }

    internal static bool Offer(Snapshot s,Dish dish,WaterPack pack)
    {
        if(Missing(s,dish) is not { } need || need.Item!=pack.Item ||
            !basics.TryGetValue(pack.Item,out var rule) || s.Camp is not { } town) return false;
        return pack.Slot>0 && pack.Quantity==rule.Bundle && pack.Price>0 && pack.Price<=rule.Unit*rule.Bundle &&
            pack.Price<=town.Coins && s.Level>=rule.Level && town.Reagents?.Contains(pack)==true;
    }

    internal static bool Allowed(Snapshot s,ActionPlan a)
    {
        if(s.Camp is not {Kitchen:{ } k} town || !s.Calm || s.Guarding || s.Returning || s.Moving ||
            s.Casting || s.Bag is not {Eating:false,Drinking:false} || s.Vitals?.Gcd!=false) return false;
        if(s.Ui.Pane==Pane.None && a.Op!=Op.VisitVendor)
            return a.Op switch
            {
                Op.CloseKitchen=>k.Owned && k.Open,
                Op.OpenKitchen=>!k.Open && town.Skills?.Contains(185)==true && CanReview(s,k) && (Warm(s,k) || CanPrepare(s,k)),
                Op.LightCampfire=>CanLight(s,k),
                Op.Cook=>k.Open && k.Owned && Warm(s,k) && StopForCooking(s,k) &&
                    k.Dishes.Any(d=>d.Item==a.Item && Cookable(s,d)),
                Op.EatBuff=>s.SpareMeal && a.Item==k.Food,
                _=>false
            };
        if(a.Id==0 || k.Open || !town.Shops.Any(v=>v.Id==a.Id && v.Reach && v.Vendor)) return false;
        return a.Op switch
        {
            Op.VisitVendor=>s.Ui.Pane==Pane.None && (k.Dishes.Any(d=>Missing(s,d)!=null) ||
                s.Bag.Water is >=0 and <=WaterPack.Target-5),
            Op.LeaveService=>s.Ui.Pane==Pane.Merchant || s.Ui.Pane==Pane.Gossip && !s.Ui.Greeting,
            Op.ChooseService=>s.Ui.Pane==Pane.Gossip && !s.Ui.Greeting,
            Op.StockWater=>s.Ui.Pane==Pane.Merchant && town.Loaded && a.Pack is { } p &&
                p.Item==a.Item && p.Fits(s) && town.Water?.Contains(p)==true,
            Op.StockReagent=>s.Ui.Pane==Pane.Merchant && town.Loaded && a.Pack is { } p &&
                a.Item==p.Item && k.Dishes.Any(d=>d.Item==a.Spell && Offer(s,d,p)),
            _=>false
        };
    }
}
