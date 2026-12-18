internal static class CampaignLootTests
{
    private sealed class Fixed(double chance,bool high=false):Random
    {
        public override double NextDouble()=>chance/100;
        public override int Next(int minValue,int maxValue)=>high?maxValue-1:minValue;
    }

    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException(message);
    }

    private static void Inventory(CampaignDrop drop)
    {
        var stock=new TrialInventory();
        int slots=2,coins=15;
        stock.Store(CampaignDrop.None,ref slots);
        stock.Store(drop with {Copper=5},ref slots);
        var first=stock.Items.Single().Stack;
        Check(first.Count==3 && slots==1 && stock.Received==3 && first.Slot>0,"first stack consumes one slot");
        stock.Store(drop,ref slots);
        var full=stock.Items[0].Stack;
        var tail=stock.Items[1].Stack;
        Check(full.Count==5 && full.Guid==first.Guid && tail.Count==1 && tail.Guid!=first.Guid &&
            tail.Slot!=first.Slot && slots==0 && stock.Received==6,"merge and split into distinct stacks");
        stock.Store(drop,ref slots);
        stock.Store(drop,ref slots);
        Check(stock.Received==10 && slots==0 && stock.Items[1].Stack.Count==5,"only storable units count");
        var bag=new Supplies(false,"",0,false,null,0);
        var town=new CampFrame([],[],coins,[]);
        stock.Observe(default,new(),ref bag,ref town);
        Check(town.Junk.Length==2 && town.Junk.Contains(full),"observation preserves the actual drops");
        foreach(var stale in new[]{first,tail,full with {Price=9},full with {Slot=9},full with {Guid=7}})
            Check(!stock.Sell(stale,ref slots,ref coins) && slots==0 && coins==15,"reject stale or forged sale");
        Check(stock.Sell(full,ref slots,ref coins) && slots==1 && coins==45 && stock.Items.Length==1,
            "credit vendor price exactly once");
        stock.Store(drop,ref slots);
        var replacement=stock.Items.Single(i=>i.Stack.Count==3).Stack;
        Check(replacement.Guid!=full.Guid && replacement.Slot==full.Slot &&
            !stock.Sell(full,ref slots,ref coins) && slots==0 && coins==45 && stock.Received==13,
            "slot reuse cannot replay a sale");
    }

    public static void Run()
    {
        var loot=CampaignLoot.Load([43,2955,2958,2961,2966,2975,2975,3247,4111]);
        Inventory(loot.Roll(43,new Fixed(65,true)));
        Check(loot.Roll(0,new Fixed(0))==CampaignDrop.None && loot.Roll(2956,new Fixed(0))==CampaignDrop.None,
            "unknown and unloaded creatures have no default loot");
        Check(loot.Roll(2975,new Fixed(99))==new CampaignDrop(1,0,0,0,0) &&
            loot.Roll(2975,new Fixed(99,true)).Copper==7 &&
            loot.Roll(4111,new Fixed(99,true)).Copper==125,"inclusive creature money limits");
        Check(loot.Roll(2958,new Fixed(11.4))==new CampaignDrop(0,3299,1,48,10) &&
            loot.Roll(2958,new Fixed(11.41))==CampaignDrop.None,
            "wolf fang chance, no sale of quest requirements or meat");
        Check(loot.Roll(3247,new Fixed(38))==new CampaignDrop(0,6444,1,228,5) &&
            loot.Roll(3247,new Fixed(38.1))==CampaignDrop.None,"Barrens vendor price and gray items only");
        Check(loot.Roll(43,new Fixed(65,true))==new CampaignDrop(0,1476,3,6,5) &&
            loot.Roll(43,new Fixed(66))==CampaignDrop.None,"actual stack count and strict cutoff");
        Check(loot.Roll(2955,new Fixed(29))==new CampaignDrop(0,4757,1,4,5) &&
            loot.Roll(2955,new Fixed(30))==new CampaignDrop(0,7096,1,5,5) &&
            loot.Roll(2955,new Fixed(71))==CampaignDrop.None,"reference group leaves room for food");
        Check(loot.Roll(2966,new Fixed(10))==CampaignDrop.None &&
            loot.Roll(2966,new Fixed(20))==new CampaignDrop(0,4865,1,5,5) &&
            loot.Roll(2961,new Fixed(90))==new CampaignDrop(0,7074,1,4,5),
            "boar and cougar use their own loot groups without rerolling non-gray choices");
    }
}
