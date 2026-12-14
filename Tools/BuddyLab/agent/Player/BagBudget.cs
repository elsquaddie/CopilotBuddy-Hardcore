// Confirmed outstanding costs in copper. Consumables excludes the water refill.
// Zero means paid or unnecessary. A missing estimate cannot release funds.
internal sealed record BagFunds(bool InTown,int? Training,int? Consumables);

internal static class BagBudget
{
    public static string? Reject(Snapshot s,BagFunds funds,BagState pouch)
    {
        if(!funds.InTown) return "outside_town";
        if(s.Ui.Pane!=Pane.Merchant || s.Camp is not {Loaded:true} town || town.Pouch!=pouch ||
            !town.Shops.Any(shop=>shop.Vendor && shop.Reach)) return "merchant";
        // Camp plans for at most the ordinary 20% reputation discount.
        if(pouch.Capacity<8 || !pouch.CanBuy(s) || pouch.Price<pouch.ListPrice*4L/5) return "unavailable";
        if(funds.Training is not int training || !TrainingCovered(s.Level,town,training)) return "training";
        if(funds.Consumables is not int supplies || supplies<0) return "consumables";
        if(Refill(s,town) is not int water) return "water";
        return (long)pouch.Price+training+supplies+water<=town.Coins?null:"budget";
    }

    private static bool TrainingCovered(int level,CampFrame town,int reserve)
    {
        if(reserve<0 || level<1) return false;
        // An odd level does not clear the previous even level's outstanding lessons.
        if(reserve==0 && (town.ClassReviewed<level-level%2 || town.ClassReviewed>level)) return false;
        foreach(var lesson in town.Lessons)
        {
            if(lesson.Price<0 || lesson.Price>reserve) return false;
            reserve-=lesson.Price;
        }
        return true;
    }

    private static int? Refill(Snapshot s,CampFrame town)
    {
        if(s.Bag is not {Water:>=0} bag) return null;
        // Replay the same legal packs as Camp. A final overfill is refused by the bridge.
        int coins=town.Coins;
        while(bag.Water<WaterPack.Target)
        {
            var pack=WaterPack.Choose(s with {Bag=bag,Camp=town with {Coins=coins}});
            if(pack==null) return null;
            coins-=pack.Price;
            bag=bag with {Water=bag.Water+pack.Quantity};
        }
        return town.Coins-coins;
    }
}
