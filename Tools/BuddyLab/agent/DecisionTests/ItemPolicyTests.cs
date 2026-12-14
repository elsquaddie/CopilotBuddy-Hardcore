internal static class ItemPolicyTests
{
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidOperationException(why);
    }

    private static readonly Snapshot frame=new(1,1,default,Stage.Active,Stage.Unknown,[],new(),
        Bag:new(false,"",159,false,null,0,Food:117,Equipped:new int[18]),
        Camp:new([],[],500,[],Ingredients:[300]),Work:[new(1,301,1,2,[],[],[])]);
    private static readonly BagItem trash=new(new(10,100,0,1,2,15),Evaluated:true);

    private static void Sales()
    {
        bool Sell(BagItem item)=>ItemPolicy.Reject(frame,[item],item.Stack)==null;
        Check(Sell(trash),"a known gray stack may be sold");
        var green=new BagItem(new(11,102,1,2,1,40,2,"incompatible-armor"),Evaluated:true,IncompatibleArmor:true);
        var blue=green with {Stack=green.Stack with {Quality=3}};
        Check(Sell(green) && Sell(blue),"permit confirmed surplus green and blue armor");
        foreach(var item in new[]{green with {IncompatibleArmor=false},blue with {Special=true},
            blue with {Equipped=true},green with {Evaluated=false},blue with {WouldImprove=true},
            green with {Quest=true},blue with {Protected=true},green with {Reagent=true},
            blue with {Stack=blue.Stack with {Quality=4}},trash with {Stack=trash.Stack with {Kind="unknown"}}})
            Check(!Sell(item),"a sale category never overrides protection");
        foreach(int id in new[]{300,301,6948,159,117})
            Check(!Sell(trash with {Stack=trash.Stack with {Item=id}}),"protect ingredients, quest work and reserves");
        var worn=frame with {Bag=frame.Bag! with {Equipped=[100]}};
        Check(ItemPolicy.Reject(worn,[trash],trash.Stack)!=null,"worn gear is protected even if tagged as junk");
    }

    private static void Identity()
    {
        var stack=trash.Stack;
        foreach(var changed in new[]{stack with {Guid=11},stack with {Bag=1},stack with {Slot=2},
            stack with {Item=101},stack with {Count=1},stack with {Price=14},stack with {Quality=1},
            stack with {Kind="spare"}})
        {
            var other=trash with {Stack=changed};
            Check(ItemPolicy.Reject(frame,[other],stack)!=null,"sale requires a fresh matching stack");
            Check(ItemPolicy.Reject(frame,[trash,other],stack)!=null,"ambiguous slot or GUID");
        }
        foreach(var invalid in new[]{stack with {Guid=0},stack with {Slot=0},stack with {Bag=5},
            stack with {Count=0},stack with {Price=0}})
            Check(ItemPolicy.Reject(frame,[trash with {Stack=invalid}],invalid)!=null,"invalid merchandise");
    }

    private static void Gear()
    {
        var helm=new BagItem(new(20,400,0,2,1,30,1,"spare"),Evaluated:true,Upgrade:new(400,1,0,20,3));
        var chest=new BagItem(new(21,401,0,3,1,40,2,"spare"),Evaluated:true,Upgrade:new(401,5,0,21,5));
        var copy=helm with {Stack=helm.Stack with {Guid=22,Slot=4},Upgrade=null};
        BagItem[] items=[helm,copy,chest,trash];
        Check(ItemPolicy.Best(frame,items)==chest.Upgrade,"select the greatest eligible improvement");
        foreach(var gear in new[]{helm,copy,chest})
            Check(ItemPolicy.Reject(frame,items,gear.Stack)!=null,"protect all upgrades and matching copies");
        Check(ItemPolicy.Reject(frame,items,trash.Stack)==null,"unrelated junk remains sellable");
        var bound=chest with {Upgrade=null,WouldImprove=true};
        Check(ItemPolicy.Best(frame,[helm,bound])==helm.Upgrade &&
            ItemPolicy.Reject(frame,[bound],bound.Stack)!=null,"manual binding keeps the item out of sales");
        foreach(var blocked in new[]{helm with {Special=true},helm with {Protected=true},
            helm with {WouldImprove=true},helm with {Reagent=true}})
            Check(ItemPolicy.Best(frame,[blocked])==null,"do not auto-equip reserved or manual items");
        var u=helm.Upgrade!;
        foreach(var invalid in new[]{u with {Gain=.25f},u with {Gain=float.NaN},u with {Gain=float.PositiveInfinity},
            u with {Old=12},u with {Guid=21},u with {Slot=4},u with {Slot=0},u with {Item=401}})
            Check(ItemPolicy.Best(frame,[helm with {Upgrade=invalid}])==null,"invalid or stale swap");
        Check(ItemPolicy.Best(frame with {Combat=true},items)==null &&
            ItemPolicy.Best(frame with {Casting=true},items)==null,"do not swap during combat or casting");
        Check(ItemPolicy.Best(frame,[helm,copy with {Stack=copy.Stack with {Slot=2}}])==null,
            "two items cannot occupy the same bag slot");
    }

    public static void Run()
    {
        Sales();
        Identity();
        Gear();
    }
}
