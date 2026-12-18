internal static class StudyPlanTests
{
    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidOperationException("Study: "+reason);
    }

    public static void Run()
    {
        // Full druid trainer (33), ordinary rate, no bonus points, bear quest or talent spells.
        foreach(var (level,due,future,count) in new[]{
            (6,200,400,2),(10,1500,2400,5),(16,12300,11400,5),(20,18000,15000,9),(30,42000,40000,7)})
        {
            var book=StudyCatalog.ClassThrough(level-1);
            var menu=StudyCatalog.Offers(level,book,[]);
            var plan=StudyPlan.Review(level,due,book,[],[],null,menu,level-2);
            Check(plan is {ShouldReview:true,Next.Trade:0} && plan.Due==due && plan.Future==future &&
                plan.Reserve==due+future && menu.Count(x=>x.Trade==0)==count,"druid level "+level);
        }
        ClassReview();
        FormsAndTalents();
        Professions();
    }

    private static void ClassReview()
    {
        var book=StudyCatalog.ClassThrough(4);
        var menu=StudyCatalog.Offers(6,book,[]).Where(x=>x.Trade==0).ToArray();
        var thorns=menu.Single(x=>x.Token==467);
        StudyPlan Review(int coins,params Lesson[] offers)=>StudyPlan.Review(7,coins,book,[],[],0,offers,4);
        Check(Review(100,thorns) is {ShouldReview:true,Next.Token:467,Due:200},"missed even level");
        Check(Review(99,thorns).Next==null && Review(100).Next==null,"no money or no current offer");
        Check(Review(90,thorns with {Price=90}) is {Due:190,Next.Price:90},"confirmed discount");
        Check(Review(100,thorns with {Price=-1},thorns with {Token=774},thorns with {Token=768},
            thorns with {Trade=171},thorns with {Token=5487},thorns with {Token=-1}).Next==null,"invalid or stale menu");
        Check(StudyPlan.Review(7,100,[..book,467],[],[],0,menu,6) is {Due:100,Next.Token:5177},
            "fresh spellbook overrides stale offer and incomplete previous review");
        Check(!StudyPlan.Review(7,100,StudyCatalog.ClassThrough(6),[],[],0,menu,6).ShouldReview,
            "paid and reviewed on the previous even level");
        Check(!StudyCatalog.Offers(6,[1126],[]).Any(x=>x.Token==5177),"rank requires prerequisite");
        var before18=StudyCatalog.ClassThrough(16);
        Check(!StudyCatalog.Offers(18,before18,[]).Any(x=>x.Token==16810),"both prerequisites required");
        Check(StudyPlan.Review(18,0,before18,[],[],0,[]) is {Due:11400,Future:18000},"include chained rank once");
        Check(StudyPlan.Review(18,0,[..before18,6807],[],[],0,[]).Due==13300,"quest rank unlock");
        Check(StudyPlan.Review(30,0,[..StudyCatalog.ClassThrough(28),5570],[],[],0,[]).Due==48000,"talent rank unlock");
    }

    private static void FormsAndTalents()
    {
        StudyPlan Review(int level,int? points,params int[] book)=>StudyPlan.Review(level,100000,book,[],[],points,
            StudyCatalog.Offers(level,book,[]));
        Check(Review(9,0) is {Talents:"locked",MissingForms.Length:0},"before first talent");
        Check(Review(10,null) is {Talents:"unknown",MissingForms:[5487],QuestForms:[5487]},"quest check only");
        Check(Review(10,1,5487) is {Talents:"unspent",MissingForms.Length:0},"known quest form");
        Check(Review(10,2).Talents=="invalid" && Review(10,-1).Talents=="invalid","contradictory points");
        Check(Review(16,0,5487) is {Talents:"spent",QuestForms.Length:0} p &&
            p.MissingForms.Order().SequenceEqual([783,1066]),"both trained forms at 16");
        Check(Review(20,11,5487,783,1066) is {MissingForms:[768],Next.Token:768},"cat form");
    }

    private static void Professions()
    {
        var book=StudyCatalog.ClassThrough(6);
        StudyPlan Review(int money,int[] known,int[] chosen)=>StudyPlan.Review(6,money,book,known,chosen,0,
            StudyCatalog.Offers(6,book,known),6);
        Check(Review(500,[],[]).MissingTrades.Order().SequenceEqual([129,185,356]),"all secondary");
        Check(Review(499,[],[]).Next==null && Review(500,[],[]).Next?.Price==100,"protect next class level");
        int[] secondary=[129,185,356];
        Check(Review(410,secondary,[]).Next==null,"no default primary");
        Check(Review(410,secondary,[182,171]) is {Next.Trade:182,MissingTrades:[182,171]},"chosen order");
        Check(Review(410,[..secondary,164],[182,182,171]) is {MissingTrades:[182]},"one spare slot");
        Check(Review(410,[..secondary,164,186],[171]).Next==null,"two occupied slots");
        Check(Review(410,secondary,[185,-1,9999,171]) is {Next.Trade:171},"only supported primary");
        Check(!StudyCatalog.Offers(4,[],[]).Any(x=>x.Trade is 356 or 171 or 182),"level gate");
    }
}
