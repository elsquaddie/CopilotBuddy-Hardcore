// At most twenty servings. The cheapest exact refill is not always obtained
// by repeatedly choosing the cheapest bundle or the strongest drink.
internal static class TradeWater
{
    internal static (int? Cost,WaterPack? Next) Quote(Snapshot s,int? training,bool critical)
    {
        if(s.Bag is not {Water:>=0} bag) return (null,null);
        if(bag.Water>=WaterPack.Target) return (0,null);
        if(s.Ui.Pane!=Pane.Merchant || s.Camp is not {Loaded:true,Coins:>=0,Water:{Length:>0} packs} town ||
            !town.Shops.Any(v=>v.Reach && v.Vendor)) return (null,null);
        int gap=WaterPack.Target-bag.Water;
        var legal=packs.Where(p=>p.Fits(s) && packs.Count(row=>row.Slot==p.Slot)==1).ToArray();
        var cost=Enumerable.Repeat(int.MaxValue,gap+1).ToArray();
        var next=new WaterPack?[gap+1];
        cost[0]=0;
        for(int n=1;n<=gap;n++)
        foreach(var pack in legal)
        {
            if(pack.Quantity>n || cost[n-pack.Quantity]==int.MaxValue) continue;
            int price=pack.Price+cost[n-pack.Quantity];
            if(price>=cost[n]) continue;
            cost[n]=price;
            next[n]=pack;
        }
        int? full=next[gap]==null?null:cost[gap];
        int available=training==null?0:Math.Max(0,town.Coins-training.Value);
        for(int n=gap;n>0;n--)
            if(next[n]!=null && cost[n]<=available && (!critical || n+bag.Water>=5))
                return (full,next[n]);
        // In a shortage buy one affordable pack and inspect the new balance
        // before considering another. No fallback may displace a class lesson
        // once five servings are present.
        return (full,critical?legal.MinBy(p=>p.Price):null);
    }
}
