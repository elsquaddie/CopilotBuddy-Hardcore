internal static class GrowthTests
{
    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var dish=new Dish(1,6888,2,2,true,true,[6889]);
        var table=new KitchenState(false,false,false,1,dish.Item,2,[new(1,0,0)],[dish]);
        var book=new Recipe(1,default,6325,7751,185,1,1,40,1,true,false,true);
        var lesson=new Lesson(1,5177,"rank",100){TeachingSpell=5177};
        var camp=new CampFrame([],[],200,[lesson],true,Skills:[],Recipes:[book],Kitchen:table);
        var s=new Snapshot(1,1,default,Stage.Unknown,Stage.Unknown,[],new(),Camp:camp,
            Bag:new(false,"",159,false,null,0,Water:15),Work:[],Sources:[],Journal:[],Completed:[],Resources:[]);
        bool Proof(ActionPlan a,CampFrame after,params int[] spells)=>
            GrowthProof.Effect(s,s with {Seq=2,Time=1.1,Camp=after},a,spells);
        var spells=StudyCatalog.ClassThrough(7);
        var review=StudyPlan.Review(8,2310,spells,[],[171,182],0,[]);
        var merchant=camp with {Coins=2310,Recipes=[],Water=[new(1,159,25,5),new(2,1179,125,5)]};
        var buyer=s with {Level=8,Camp=merchant,Bag=s.Bag! with {Water=10}};
        Check(review.Refill(buyer,spells,book)?.Price==25,"cover both water packs and lessons");
        Check(review.Refill(buyer with {Camp=merchant with {Coins=2510}},spells,book)?.Price==125,
            "better drink when funded");
        Check(review.Refill(buyer with {Camp=merchant with {Coins=24}},spells,book)==null,
            "never borrow for water");
        var interrupt=new ActionPlan(Op.Stomp,"interrupt");
        Check(GrowthProof.Guard(s with {Combat=true},interrupt,true,"timeout")==interrupt,
            "pending service must not suppress defence");
        Check(GrowthProof.Guard(s,new(Op.Stop,"manual"),true,null)?.Op==Op.Stop,"manual stop");
        Check(GrowthProof.Guard(s,new(Op.StockWater,"retry"),true,null)?.Op==Op.Wait,
            "do not repeat a purchase without evidence");
        Check(GrowthProof.Guard(s,new(Op.Learn,"retry"),false,"timeout")?.Op==Op.Stop,
            "missing proof stops further spending");
        var learned=new ActionPlan(Op.Learn,"lesson",Training:lesson);
        Check(!Proof(learned,camp with {Coins=100,Lessons=[]}),"menu removal cannot prove training");
        Check(Proof(learned,camp with {Coins=100,Lessons=[]},5177),"spell and money");
        var study=new ActionPlan(Op.StudyRecipe,"study",Book:book,Item:book.Item);
        var used=book with {Owned=false};
        Check(!Proof(study,camp with {Recipes=[used]}),"lost book without knowledge");
        Check(Proof(study,camp with {Recipes=[used with {Known=true}]}),"recipe confirmed");
        var cook=new ActionPlan(Op.Cook,"cook",Item:dish.Item);
        Check(!Proof(cook,camp with {Kitchen=table with {Skill=2}}),"skill gain without product");
        Check(!Proof(cook,camp with {Kitchen=table with {Dishes=[dish with {Owned=3}]}}),"product without debit");
        Check(Proof(cook,camp with {Kitchen=table with {Dishes=[dish with {Owned=3,Available=1}]}}),"product gain");
        var eat=new ActionPlan(Op.EatBuff,"eat",Item:dish.Item);
        Check(!Proof(eat,camp with {Kitchen=table with {Count=1}}),"consumption without aura");
        Check(!Proof(eat,camp with {Kitchen=table with {Count=0,Fed=true}}),"last portion spent");
        Check(Proof(eat,camp with {Kitchen=table with {Count=1,Fed=true}}),"aura and reserve");
        Check(GrowthProof.PendingLocal(s),"unread recipe is local work");
        s=s with {Camp=camp with {Recipes=[]}};
        Check(!GrowthProof.PendingLocal(s) && GrowthProof.PendingLocal(s with {Sources=null}) &&
            GrowthProof.PendingLocal(s with {Sources=[new(1,4,default,false,true,true,false,false)]}),
            "depart only after checking local opportunities");
    }
}
