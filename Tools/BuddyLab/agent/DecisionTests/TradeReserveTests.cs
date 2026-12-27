internal static class TradeReserveTests
{
    private static readonly Shop shop=new(17,3016,default,true,true,false);
    private static readonly Recipe pattern=new(shop.Entry,default,6401,501,185,1,1,100,1,false,false,true);
    private static readonly WaterPack spice=new(2,2678,10,5);
    private static readonly WaterPack drink=new(3,159,25,5);

    private static Snapshot Market(int coins=200,int meat=3,int seasoning=2,int water=20)
    {
        var dish=new Dish(1,5525,Math.Min(meat,seasoning),0,true,true,[5503,2678],
            [new(5503,1,meat),new(2678,1,seasoning)]);
        var town=new CampFrame([shop],[],coins,[],true,[185],[pattern],[5503,2678],[drink],
            new(false,false,false,50,2683,1,[],[dish]),Reagents:[spice])
            {Stock=new(){[5503]=meat,[2678]=seasoning}};
        return new(1,1,shop.Pos,Stage.Unknown,Stage.Unknown,[],new(Pane.Merchant),Level:6,
            Camp:town,Bag:new(false,"",159,false,null,0,Equipped:new int[18],Water:water),
            Vitals:new(900,900,[],false,false,false,0,false),Work:[new(18,5503,1,1,[],[],[])])
            {ItemCounts=new(){[5503]=meat,[2678]=seasoning,[159]=water},InventoryTracked=true};
    }

    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException("Trade reserve: "+reason);
    }

    private static ActionPlan Offer(Snapshot s,ulong? owner=null)
    {
        var camp=new Camp();
        var visit=new ActionPlan(Op.VisitVendor,"test",Id:owner??shop.Id);
        camp.Dispatched(s,new(s.Seq,visit,nameof(Op.VisitVendor),s.Time));
        camp.Continue(s with {Time=s.Time+1,Seq=s.Seq+1});
        return camp.Continue(s with {Time=s.Time+2,Seq=s.Seq+2});
    }

    private static StudyPlan Review(Snapshot s,int[] spells)
    {
        var town=s.Camp!;
        return StudyPlan.Review(s.Level,town.Coins,spells,town.Skills!,[],0,town.Lessons,town.ClassReviewed);
    }

    // These are service transactions, not a travelled route. The existing
    // VillageWorld owns menus, stock, character book and every balance change.
    private sealed class Visit
    {
        private readonly TrialData data;
        private readonly VillageWorld world;
        private Dialog ui=new();
        private int coins,water,slots=10;
        private long seq;
        private int at;
        private Point pos;
        public int PaidLessons {get;private set;}
        public int Books {get;private set;}
        public int Packs {get;private set;}
        public int Coins=>coins;
        public int Water=>water;
        public VillageProfile Village=>data.Spec.Village!;
        public Snapshot Current {get;private set;}
        public StudyPlan Plan=>Review(Current,world.Spells);
        public TradeReserve Reserve=>TradeReserve.Review(Current,Plan);

        public Visit(TrialData data,int coins,int water)
        {
            this.data=data;
            this.coins=coins;
            this.water=water;
            world=new(data);
            Current=Read();
        }

        private Snapshot Read()
        {
            var town=new CampFrame([],[],coins,[],true);
            var bag=new Supplies(false,"",159,false,null,0,Water:water);
            world.Observe(pos,ui,ref bag,ref town);
            return new(++seq,seq*.25,pos,Stage.Unknown,Stage.Unknown,[],ui,Level:data.Spec.Level,Zone:Village.Zone,
                Slots:slots,Bag:bag,Camp:town,Work:[]);
        }

        private void Send(Op op,Lesson? lesson=null,Recipe? book=null,WaterPack? pack=null)
        {
            var before=Current;
            var action=new ActionPlan(op,"service",Id:(ulong)at,Training:lesson,Book:book,
                Item:book?.Item??pack?.Item??0,Pack:pack);
            string? effect=world.Dispatch(before,action,ref ui,ref coins,ref water,ref slots);
            Current=Read() with {Last=new(before.Seq,action,effect??"",before.Time)};
            Check(EconomyProof.Issued(before,Current,action),"unissued "+op);
            if(op is not (Op.Learn or Op.BuyRecipe or Op.StockWater)) return;
            Check(GrowthProof.Effect(before,Current,action,world.Spells),"no book or balance delta "+op);
            if(op==Op.Learn && lesson?.Trade==0) PaidLessons++;
            if(op==Op.BuyRecipe) Books++;
            if(op==Op.StockWater) Packs++;
        }

        private void Open(int entry,Op op)
        {
            if(ui.Pane!=Pane.None) Send(Op.LeaveService);
            at=entry;
            pos=data.Stops[Array.IndexOf(Village.Residents,entry)];
            Current=Read();
            Send(op);
        }

        internal void SetUpKitchen()
        {
            Open(Village.Teachers.Single(k=>k.Value==Village.Pattern.Skill).Key,Op.VisitTrainer);
            Send(Op.Learn,lesson:Current.Camp!.Lessons.Single());
            Send(Op.LeaveService);
            Send(Op.InspectBook,book:Village.Pattern);
            Open(Village.Pattern.Vendor,Op.VisitVendor);
        }

        internal void TryBook()
        {
            var action=Offer(Current,(ulong)at);
            Console.WriteLine($"M07-03 Camp.Continue coins={coins} book={Village.Pattern.Price} action={action.Op} reason={action.Reason}");
            if(action.Op==Op.BuyRecipe) Send(action.Op,book:action.Book);
            else Check(action.Op==Op.LeaveService,"expected a completed visit or a justified refusal");
        }

        internal void Lessons()
        {
            Open(Village.Teachers.Single(k=>k.Value==0).Key,Op.VisitTrainer);
            Check(Plan.ShouldReview && Plan.Due==200,"inspect even-level teacher");
            for(int i=0;i<2;i++)
            {
                var lesson=Plan.Next;
                Check(lesson is {Trade:0},"class menu lost");
                int due=Plan.Due;
                Send(Op.Learn,lesson);
                Check(Plan.Due==due-lesson!.Price,"recalculate after confirmed rank");
            }
            Check(Plan is {ShouldReview:false,Due:0,Future:400},"post-lesson review");
        }

        internal void Refill()
        {
            Open(Village.Inn,Op.VisitVendor);
            for(int i=0;i<5 && Reserve.Refill is { } pack;i++) Send(Op.StockWater,pack:pack);
        }
    }

    private static void Transactions()
    {
        var spec=VillageProfile.Load().Single(v=>v.Level==6);
        var data=new TrialData(spec,new([],[],[],[]),[],AreaIndex.Load(spec.Map));
        int setup=StudyCatalog.Offers(6,StudyCatalog.ClassThrough(5),[]).Single(l=>l.Trade==185).Price;
        var limited=new Visit(data,setup+200,20);
        limited.SetUpKitchen();
        Check(limited.Coins==200 && limited.Reserve.Training==600,"current and next class reserve");
        limited.TryBook();
        Check(limited.Books==0 && limited.Coins==200,"recipe spent lesson money");
        limited.Lessons();
        Check(limited.PaidLessons==2 && limited.Coins==0,"pay both class lessons instead");
        Console.WriteLine($"M07-03 VillageWorld coins=200 recipe={limited.Village.Pattern.Price} books={limited.Books} class={limited.PaidLessons}/2 balance={limited.Coins} future={limited.Plan.Future}");

        var rich=new Visit(data,setup+600+limited.Village.Pattern.Price,20);
        rich.SetUpKitchen();
        rich.TryBook();
        rich.TryBook();
        Check(rich.Books==1 && rich.Coins==600,"single surplus purchase");
        rich.Lessons();
        Check(rich.Coins==400 && rich.Reserve.Spendable==0,"preserve future money");
        Console.WriteLine($"M07-03 VillageWorld coins={600+rich.Village.Pattern.Price} books={rich.Books} class={rich.PaidLessons}/2 balance={rich.Coins} duplicate=0");

        foreach(var (coins,water,packs,end) in new[]{(25,0,1,5),(24,0,0,0),(700,0,4,20),(625,10,1,15),(600,5,0,5)})
        {
            var trial=new Visit(data,coins,water);
            trial.Refill();
            Check(trial.Packs==packs && trial.Water==end && trial.Coins==coins-packs*25,"water expense");
            Console.WriteLine($"M07-03 VillageWorld coins={coins} water={water}->{trial.Water} packs={trial.Packs} balance={trial.Coins}");
        }
    }

    private static TradeClaim ForMeal(Snapshot s,int batches=2)
    {
        var dish=s.Camp!.Kitchen!.Dishes.Single();
        return new(dish.Item,batches,dish.Needs!);
    }

    private static void Balance()
    {
        var s=Market(620,3,0);
        var town=s.Camp!;
        var spells=StudyCatalog.ClassThrough(4);
        var menu=StudyCatalog.Offers(s.Level,spells,[185]).Where(l=>l.Trade==0).ToArray();
        StudyPlan Current(params Lesson[] rows)=>Review(s with {Camp=town with {Lessons=rows}},spells);
        var plan=Current(menu);
        Check(plan is {Due:200,Future:400,ShouldReview:true},"next even level");
        var promoted=Current(menu[0] with {Price=120},menu[1]);
        Check(promoted.Due==220 && !TradeReserve.Review(s,promoted).CanSpend(1),"higher menu price");
        var discount=Current(menu[0] with {Price=90},menu[1]);
        Check(discount.Due==190 && TradeReserve.Review(s,discount).Spendable==30,"lower menu price");
        var opaque=new Lesson(1,menu[0].Token,"opaque",1);
        Check(Current(opaque).Due==200 && Current(opaque).Next==null,"opaque ID collision");
        var after=Review(s,StudyCatalog.ClassThrough(6));
        Check(after.Due==0 && after.Future==400 && TradeReserve.Review(s,after).CanSpend(220),"already paid");
        Check(!TradeReserve.Review(s,null).CanSpend(0),"no projected costs");
        Check(!TradeReserve.Review(s,plan with {Due=int.MaxValue}).CanSpend(1),"no wrapped reserve");
        var zero=TradeReserve.Review(Market(200),plan);
        Check(!zero.CanSpend(pattern.Price) && zero.Training==600,"original hundred-copper book");
        var thirst=Market(25,3,0,0) with {Work=[]};
        Check(Offer(thirst).Op==Op.StockWater,"normal camp protects emergency water");
        var emergency=TradeReserve.Review(thirst,plan,ForMeal(thirst));
        Check(emergency.CriticalWater && emergency.Refill==drink && emergency.Purchase(5525)==null,
            "water before seasoning");
        Check(TradeReserve.Review(thirst with {Slots=0},plan).Refill==null,"no slot for water");
        var split=Market(630,water:14);
        var three=new WaterPack(4,159,15,3);
        split=split with {Camp=split.Camp! with {Water=[drink,three]}};
        var exact=TradeReserve.Review(split,plan);
        Check(exact is {WaterCost:30,Spendable:0} && exact.Refill==three,"two bundles of three cover six");
        var stale=split with {Ui=new()};
        Check(TradeReserve.Review(stale,plan) is {WaterCost:null,Refill:null,Spendable:0},"closed merchant");
        var pack=ForMeal(s);
        var quoted=TradeReserve.Review(s,plan,pack);
        Check(!quoted.Ready(5525) && quoted.Purchase(5525)==spice && quoted.Missing(5525,2678)==2 &&
            quoted.ReagentCost==10 && quoted.CanSpend(10) && !quoted.CanSpend(11),"one bundle pays two portions");
        var low=TradeReserve.Review(Market(609,3,0),plan,pack);
        Check(low.Purchase(5525)==null && low.Reject(5525)=="budget","one copper short");
        Check(TradeReserve.Review(s with {Slots=1},plan,pack).Reject(5525)=="slots","ingredient and product slots");
        Check(TradeReserve.Review(s with {Combat=true},plan,pack).Reject(5525)=="unsafe","defence before purchase");
        Check(TradeReserve.Review(s with {Camp=town with {Reagents=[spice,spice]}},plan,pack)
            .Purchase(5525)==null,"ambiguous vendor slot");
        var paid=Market(610,3,5);
        var order=new ActionPlan(Op.StockReagent,"spice",Id:shop.Id,Spell:5525,Item:2678,Pack:spice);
        Check(ServiceEvidence.Confirmed(s,paid,order) &&
            !ServiceEvidence.Confirmed(s,paid with {Camp=paid.Camp! with {Coins=620}},order) &&
            !ServiceEvidence.Confirmed(s,s with {Camp=town with {Coins=610}},order),"both count and price must change");
        var done=TradeReserve.Review(paid,plan,ForMeal(paid));
        Check(done.Ready(5525) && done.Purchase(5525)==null && done.ReagentCost==0 && done.Spendable==10,
            "rebuild after receipt, never double-charge a confirmed pack");
        Console.WriteLine($"M07-03 quotes due=200 changed={promoted.Due}/{discount.Due} future={plan.Future} spice=0->5 paid=10 held={done.Held(5525,2678)} spare={done.Spendable} emergency=StockWater");
    }

    private static void Shared()
    {
        var s=Market(640);
        var first=ForMeal(s);
        var other=new TradeClaim(777,1,[new(5503,1,3)]);
        var plan=Review(s,StudyCatalog.ClassThrough(4));
        var ledger=TradeReserve.Review(s,plan,first,other);
        Check(ledger.Quest(5503)==1 && ledger.Ready(5525) && ledger.Held(5525,5503)==2 &&
            ledger.Held(777,5503)==0 && ledger.Missing(777,5503)==1 && !ledger.Ready(777),
            "one stack: quest first and two recipes cannot both spend it");
        var reversed=TradeReserve.Review(s,plan,other,first);
        Check(reversed.Ready(777) && !reversed.Ready(5525) && reversed.Held(5525,5503)==1,
            "reverse priority");
        var half=Market(640,2,1);
        var tail=TradeReserve.Review(half,plan,ForMeal(half,1));
        Check(tail.Ready(5525) && tail.Held(5525,5503)==1 && tail.Quest(5503)==1,"resume one portion");
        var cooked=Market(640,1,0);
        var empty=TradeReserve.Review(cooked,plan,ForMeal(cooked,1));
        Check(!empty.Ready(5525) && empty.Held(5525,5503)==0 && empty.Quest(5503)==1,"last quest unit survives");
        var released=TradeReserve.Review(s,plan,other);
        Check(released.Ready(777) && released.Held(5525,5503)==0,"release an unexecuted recipe");
        var more=Market(710,5,2);
        var work=new QuestPart(19,5503,1,2,[],[],[]);
        var shared=more with {Work=[..more.Work!,work,work]};
        var both=TradeReserve.Review(shared,plan,ForMeal(shared));
        Check(both.Quest(5503)==3 && both.Ready(5525),"two quests, repeated source is a single obligation");
        var saved=shared with {Camp=shared.Camp! with {Professions=new(){Committed=new(){[5503]=1}}}};
        var closed=TradeReserve.Review(saved,plan,ForMeal(saved));
        Check(closed.Quest(5503)==3 && closed.Ready(5525),"completed objective counted once");
        var awaiting=saved with {Work=[work]};
        var protectedStock=TradeReserve.Review(awaiting,plan,ForMeal(awaiting));
        Check(protectedStock.Quest(5503)==3 && protectedStock.Held(5525,5503)==2,
            "committed items remain reserved after the objective vanishes from Work");
        var handed=Market(720,3,2);
        var next=TradeReserve.Review(handed,plan,ForMeal(handed));
        Check(next.Quest(5503)==1 && next.Held(5525,5503)==2 && next.Spendable==120,
            "hand-in removes two real units and releases their obligation");
        var missing=s with {InventoryTracked=true,ItemCounts=null};
        Check(TradeReserve.Review(missing,plan,first).Reject(5525)=="inventory","missing stock is not zero");
        Check(TradeReserve.Review(s with {Work=null},plan,first).Reject(5525)=="inventory","missing quest journal");
        Check(TradeReserve.Review(s,plan,first,first).Reject(5525)=="duplicate_recipe","duplicate recipe");
        Check(TradeReserve.Review(s,plan,new TradeClaim(1,int.MaxValue,[new(5503,2,3)])).Reject(1)=="invalid_claim",
            "overflowing batch");
        Check(TradeReserve.Review(s,plan,new TradeClaim(1,1,[new(5503,1,4)])).Reject(1)=="inventory",
            "differing inventory readbacks");
        Console.WriteLine($"M07-05 stock=3 quest={ledger.Quest(5503)} held={ledger.Held(5525,5503)} other={ledger.Held(777,5503)} resume={tail.Held(5525,5503)} left={empty.Quest(5503)} concurrentQuests={both.Quest(5503)}");
    }

    private static void Protection()
    {
        var s=Market(620,3,3) with {Work=[]};
        var plan=Review(s,StudyCatalog.ClassThrough(4));
        var ledger=TradeReserve.Review(s,plan,ForMeal(s));
        var extra=new BagItem(new(5,5503,0,1,1,10),Evaluated:true);
        var kept=new BagItem(new(6,5503,0,2,2,10),Evaluated:true);
        BagItem[] items=[extra,kept];
        Check(ItemPolicy.Reject(s,items,extra.Stack,ledger)==null &&
            ItemPolicy.Reject(s,items,kept.Stack,ledger)=="reagent","whole-stack sale only beyond held amount");
        Check(ItemPolicy.Reject(s with {Seq=2},items,extra.Stack,ledger)=="reagent","cannot reuse old surplus");
        Check(ItemPolicy.Reject(s,items,extra.Stack)=="reagent","no reserve: normal mode protects ingredients");
        foreach(var blocked in new[]{extra with {Protected=true},extra with {Quest=true},extra with {Reagent=true},
            extra with {WouldImprove=true},extra with {Equipped=true},extra with {Special=true},extra with {Evaluated=false}})
            Check(ItemPolicy.Reject(s,[blocked,kept],extra.Stack,ledger)!=null,"surplus never overrides item protection");
        var tool=s with {Camp=s.Camp! with {Professions=new(Tools:[5503],Equipment:[2678])}};
        var gear=TradeReserve.Review(tool,plan,ForMeal(tool));
        Check(!gear.Ready(5525) && gear.Held(5525,5503)==0 && gear.Held(5525,2678)==0 &&
            ItemPolicy.Reject(tool,items,extra.Stack,gear)!=null,"tools and equipment");
        var assignment=s with {Camp=s.Camp! with {Professions=new(){Committed=new(){[5503]=1}}}};
        Check(ItemPolicy.Reject(assignment,items,extra.Stack,TradeReserve.Review(assignment,plan,ForMeal(assignment)))=="quest",
            "pending hand-in is protected even without an active work row");
        var meal=s with {ItemCounts=new(){[2683]=1},Camp=s.Camp! with {Ingredients=[],Stock=new(){[2683]=1}}};
        var last=new BagItem(new(7,2683,0,3,1,1),true);
        var keep=TradeReserve.Review(meal,plan,new TradeClaim(1,1,[new(2683,1,1)]));
        Check(keep.Held(1,2683)==0 && ItemPolicy.Reject(meal,[last],last.Stack,keep)!=null,"last bonus meal");

        var pouch=new BagState(4498,8,2500,20,0,0,16,3,2500);
        var counter=s with {Camp=s.Camp! with {Pouch=pouch,Coins=3110,Lessons=[new(1,2,"optional",800,182)]}};
        var funds=new BagFunds(true,600,10);
        Check(BagBudget.Reject(counter,funds,pouch)==null &&
            BagBudget.Reject(counter with {Camp=counter.Camp! with {Coins=3109}},funds,pouch)=="budget",
            "class funds exclude an optional trade lesson, include paid supplies once");
        Console.WriteLine("M07-05 protected=quest,unknown,flagged,gear,upgrade,tool,meal permittedSurplus=1/3 held=2/3 eligibleProtectedSales=0");
    }

    private static void CompetingOrders()
    {
        var s=Market(610,3,0);
        var plan=Review(s,StudyCatalog.ClassThrough(4));
        var flour=new WaterPack(7,30817,25,5);
        s=s with {Camp=s.Camp! with {Reagents=[spice,flour]}};
        var first=ForMeal(s);
        var duplicate=new TradeClaim(2,2,[new(2678,1,0)]);
        var second=new TradeClaim(3,1,[new(30817,1,0)]);
        var exact=TradeReserve.Review(s,plan,first,duplicate,second);
        Check(exact.Purchase(5525)==spice && exact.Purchase(2)==null && exact.Purchase(3)==null &&
            exact.ReagentCost==10 && exact.Spendable==0,"never promise the same bundle or coins twice");
        var funded=TradeReserve.Review(s with {Camp=s.Camp! with {Coins=635}},plan,first,duplicate,second);
        Check(funded.Purchase(5525)==spice && funded.Purchase(2)==null && funded.Purchase(3)==flour &&
            funded.ReagentCost==35 && !funded.CanSpend(1),"two distinct commitments");
        var full=TradeReserve.Review(s,plan,new TradeClaim(4,3,[new(2678,2,0)]));
        Check(full.Purchase(4)==null && full.Missing(4,2678)==6 && full.Reject(4)=="budget",
            "first pack affordable but the whole batch is not");
        Console.WriteLine("M07-03 outstanding packs=10+25 reserved once sameItemDuplicate=0 insufficientWholeBatch=declined");
    }

    private static void MerchantBudget()
    {
        var s=Market();
        var skills=new ProfessionFrame(Book:StudyCatalog.ClassThrough(4)){DruidTrial=true};
        var town=s.Camp! with {Professions=skills};
        var known=s with {Camp=town};
        var recipe=Offer(known);
        var thirst=Offer(Market(25,3,0,0) with {Work=[]});
        Console.WriteLine($"M07-03 Camp.Continue coins=200 recipe=100 offered={recipe.Op} reason={recipe.Reason} water=0 coins=25 offered={thirst.Op}");
        Check(recipe.Op==Op.LeaveService && recipe.Reason.Contains("резерв") && thirst.Op==Op.StockWater,
            "initial Camp.Continue regression");
        var full=Offer(s with {Camp=town with {Coins=700}});
        var shortfall=Offer(s with {Camp=town with {Coins=699}});
        Check(full is {Op:Op.BuyRecipe,Book.Price:100},"buy when fully funded");
        Check(shortfall.Op==Op.LeaveService,"one copper below reserve");
        Check(Offer(s with {Camp=town with {Coins=700,Skills=[]}}).Op==Op.LeaveService,"missing required skill");
        Check(Offer(s with {Camp=town with {Coins=700,Recipes=[pattern with {Price=0}]}}).Op==Op.LeaveService,
            "unknown book price");
        foreach(var unknown in new[]{town with {Professions=null},town with {Skills=null},
            town with {Professions=skills with {Book=null}},town with {Professions=skills with {DruidTrial=false}}})
        {
            var deferred=Offer(s with {Camp=unknown with {Coins=1000}});
            Check(deferred.Op==Op.LeaveService && deferred.Reason.Contains("отложен"),
                "no discretionary spending on unknown or field curriculum");
        }
        var empty=s with {Bag=s.Bag! with {Water=-1},Camp=town with {Coins=1000}};
        Check(Offer(empty) is {Op:Op.LeaveService} water && water.Reason.Contains("вод"),
            "unknown refill must not fund a recipe");
        Console.WriteLine($"M07-03 Camp.Continue recipe=100 coins=699 action={shortfall.Op} coins=700 action={full.Op} unverified=deferred");
    }

    private static void WaterIngredient()
    {
        var s=Market(625);
        var plan=Review(s,StudyCatalog.ClassThrough(4));
        Snapshot Water(int first,int second,int coins)=>s with
        {
            Bag=s.Bag! with {Water=first+second,Drink=1179},
            Camp=s.Camp! with {Coins=coins,Stock=new(){[159]=first,[1179]=second},Reagents=[drink]},
            ItemCounts=new(){[159]=first,[1179]=second}
        };
        TradeClaim Serving(int have)=>new(6499,2,[new(159,1,have)]);
        var before=TradeReserve.Review(Water(0,20,625),plan,Serving(0));
        Check(before.Purchase(6499)==drink && before.Held(6499,159)==0 && before.ReagentCost==25 &&
            !before.CanSpend(1),"buy a cooking pack without borrowing drinking water");
        var after=TradeReserve.Review(Water(5,20,600),plan,Serving(5),new(1,4,[new(1179,1,20)]));
        Check(after.Ready(6499) && after.Held(6499,159)==2 && after.Held(1,1179)==3 && !after.Ready(1),
            "one drinking reserve across grades");
        foreach(int n in new[]{1,15,20})
            Check(TradeReserve.Review(Water(n,0,600),plan,Serving(n)).Held(6499,159)==0,"protect drinking stock");
        Console.WriteLine($"M07-05 drinking stock=20 extra=5 meal={after.Held(6499,159)} second={after.Held(1,1179)} protected=20");
    }

    public static void Run()
    {
        Pilot.UseLocalIndex();
        MerchantBudget();
        Transactions();
        Balance();
        Shared();
        WaterIngredient();
        Protection();
        CompetingOrders();
    }
}
