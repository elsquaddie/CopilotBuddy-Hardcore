internal static class RecipeTripTests
{
    private static readonly Point Here=new(-2265.6f,-324.433f,-9.29644f);
    private static readonly Shop Shop=new(31,3081,Here,true,true,false);
    private static readonly Recipe Book=new(3081,Here,5484,6414,185,35,39,240,0,false,false,true);
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException("Recipe trip: "+why);
    }

    // Reduced pre-open observations at 7983 and 10336, without client IDs.
    private static Snapshot Sample(int level)=>new(level==7?7983:10336,level*100,Here,
        Stage.Absent,Stage.Absent,[],new(),Level:level,Slots:level==7?16:17,
        Bag:new(false,"",1179,false,null,0,Water:18),Work:[],Journal:[],
        Camp:new CampFrame([Shop,new(32,3080,Here,false,true,false)],[],1127,[],false,
            [129,185,356],[Book]){Professions=new(Book:[5176,5185])});

    private static ActionPlan AtMerchant(Snapshot s)
    {
        var camp=new Camp();
        var open=new ActionPlan(Op.VisitVendor,"market",Id:Shop.Id);
        camp.Dispatched(s,new(s.Seq,open,nameof(Op.VisitVendor),s.Time));
        var seen=s with {Ui=new(Pane.Merchant),Camp=s.Camp! with {Loaded=true,
            Recipes=[Book with {Price=228,Slot=9}]}};
        camp.Continue(seen with {Seq=s.Seq+1,Time=s.Time+1});
        return camp.Continue(seen with {Seq=s.Seq+2,Time=s.Time+2});
    }

    public static void Run()
    {
        var camp=new Camp{KeepVisits=true};
        var travel=new Travel(true);
        var seven=Sample(7);
        var eight=Sample(8);
        foreach(var s in new[]{seven,eight})
        {
            camp.ObserveLevel(s);
            Check(camp.Recipes(s,travel,s.Camp!,false,Here)==null && travel.Focus==null &&
                !camp.Committed,"opened or routed to an unpriced recipe");
            Check(AtMerchant(s).Op==Op.LeaveService,"unreviewed purchase");
        }
        Check(camp.NeedsTraining(eight),"new even level lost its lesson check");
        var reviewed=eight with {Camp=eight.Camp! with {ClassReviewed=8,Water=[new(1,1179,125,5)]}};
        camp.ObserveLevel(reviewed);
        Check(!camp.NeedsTraining(reviewed),"training repeated after confirmed review");
        var unknown=reviewed with {Camp=reviewed.Camp! with {Water=[]}};
        Check(camp.Recipes(unknown,travel,unknown.Camp!,false,Here)==null,"unknown refill price");
        Check(AtMerchant(reviewed with {Camp=reviewed.Camp! with {Coins=352}}).Op==Op.LeaveService &&
            AtMerchant(reviewed with {Camp=reviewed.Camp! with {Coins=353}}).Op==Op.BuyRecipe,
            "one full pack reserved when two servings are missing");
        var full=reviewed with {Bag=reviewed.Bag! with {Water=20}};
        Check(camp.Recipes(full,travel,full.Camp!,false,Here)?.Op==Op.VisitVendor && camp.Committed,
            "funded recipe blocked after review");
        Check(camp.Resume(eight,travel)?.Op==Op.Wait && !camp.Committed && travel.Focus==null,
            "lost proof must invalidate a reserved recipe trip");
        Check(AtMerchant(eight with {Camp=eight.Camp! with {Junk=[new(41,111,0,1,1,1)]}}).Op==Op.Sell,
            "sale was blocked");
        Check(AtMerchant(eight with {Bag=eight.Bag! with {Water=0},
            Camp=eight.Camp! with {Water=[new(1,1179,125,5)]}}).Op==Op.StockWater,"water was blocked");
        var owned=eight with {Camp=eight.Camp! with {Recipes=[Book with {Owned=true}]}};
        Check(camp.Recipes(owned,travel,owned.Camp!,false,Here)?.Op==Op.StudyRecipe,
            "already paid book cannot be studied");
    }
}
