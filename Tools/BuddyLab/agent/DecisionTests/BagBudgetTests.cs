internal static class BagBudgetTests
{
    public static void Run()
    {
        // db_world: Tand (3016) offers the ordinary eight-slot satchel 4498.
        var bag=new BagState(4498,8,2500,20,0,0,16,3,2500);
        var shop=new Shop(26635,3016,new(-1088.24f,4.67573f,140.681f),true,true,false);
        var town=new CampFrame([shop],[],2500,[],true,ClassReviewed:6,Pouch:bag);
        var supplies=new Supplies(false,"",159,false,null,0,Water:20);
        var s=new Snapshot(1,1,shop.Pos,Stage.Unknown,Stage.Unknown,[],new(Pane.Merchant),
            Level:6,Zone:1638,Bag:supplies,Camp:town);
        var paid=new BagFunds(true,0,0);

        void Check(string? reason,Snapshot frame,BagFunds? funds=null)
        {
            var actual=BagBudget.Reject(frame,funds??paid,frame.Camp?.Pouch??bag);
            if(actual!=reason)
                throw new InvalidOperationException($"Bag budget: expected {reason??"buy"}, got {actual??"buy"}");
        }
        void Offer(string? reason,BagState pouch)=>Check(reason,s with {Camp=town with {Pouch=pouch}});

        Check(null,s);
        Check("outside_town",s,paid with {InTown=false});
        Check("merchant",s with {Ui=new()});
        Check("merchant",s with {Camp=town with {Loaded=false}});
        Check("merchant",s with {Camp=town with {Shops=[shop with {Reach=false}]}});
        Check("merchant",s with {Camp=town with {Shops=[shop with {Vendor=false}]}});
        Check("merchant",s with {Camp=town with {Pouch=null}});
        Check("unavailable",s with {Combat=true});
        Check("unavailable",s with {Slots=0});
        Offer("unavailable",bag with {Owned=1});
        Offer("unavailable",bag with {Equipped=1});
        Offer("unavailable",bag with {EmptySlot=0});
        Offer("unavailable",bag with {MerchantSlot=0});
        Offer("unavailable",bag with {Price=0});
        Offer("unavailable",bag with {Price=1999});
        Offer(null,bag with {Price=2000});
        Offer("unavailable",bag with {ListPrice=2499});
        Offer("unavailable",bag with {Capacity=7});
        Offer(null,bag with {Capacity=10,Price=2375});

        Check("training",s,paid with {Training=null});
        Check("training",s,paid with {Training=-1});
        Check("training",s with {Camp=town with {ClassReviewed=4}});
        Check("training",s with {Camp=town with {Lessons=[new(1,2,"A",-1)]}});
        Check("consumables",s,paid with {Consumables=null});
        Check("consumables",s,paid with {Consumables=-1});
        Check("budget",s with {Camp=town with {Coins=int.MaxValue}},new(true,int.MaxValue,1));

        var costs=new BagFunds(true,100,30);
        var lessons=town with {ClassReviewed=4,Coins=2630,Lessons=[new(1,1,"A",40),new(2,2,"B",60)]};
        Check(null,s with {Camp=lessons},costs);
        Check(null,s with {Level=7,Camp=lessons},costs);
        Check("training",s with {Level=7,Camp=lessons},paid);
        Check("training",s with {Level=7,Camp=town with {ClassReviewed=4}});
        Check(null,s with {Level=7});
        Check("training",s with {Camp=lessons},costs with {Training=99});
        Check("budget",s with {Camp=lessons with {Coins=2629}},costs);

        // Synthetic mixed merchant. The bridge cannot buy five for a shortage of four.
        var water=new WaterPack(1,159,25,5);
        var refill=s with {Bag=supplies with {Water=16},Camp=town with {Water=[water],Coins=2650}};
        Check("water",refill,costs);
        Check("water",s with {Bag=supplies with {Water=-1}});
        Check("water",s with {Bag=supplies with {Water=19}});
        var mixed=town with {Water=[water,new(2,159,10,2)],Coins=2665};
        var shortfall=s with {Bag=supplies with {Water=13},Camp=mixed};
        Check(null,shortfall,costs);
        Check("budget",shortfall with {Camp=mixed with {Coins=2664}},costs);
        Check("water",shortfall with {Camp=mixed with {Water=[water,new(2,159,11,2)]}},costs);
        Check("water",shortfall with {Camp=mixed with {Water=[water,new(2,1205,10,2)]}},costs);
    }
}
