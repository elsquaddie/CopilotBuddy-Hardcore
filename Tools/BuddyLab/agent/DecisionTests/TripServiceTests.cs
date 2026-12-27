internal static class TripServiceTests
{
    private static readonly Point At=new(-2598.6f,-711.51f,-6.49f);
    private static readonly Shop Vendor=new(10,430,At,true,true,false);
    private static readonly WaterPack Pack=new(1,159,25,5);

    private static Snapshot Frame(int water=15,int coins=125)=>new(1,1,At,Stage.Absent,Stage.Absent,[],new(),
        Level:5,Vitals:new(200,200,[],false,false,false,0,false,Mark:true),Sources:[],Journal:[],Work:[],Completed:[71001],
        Bag:new(false,"",159,false,null,0,Water:water),Camp:new([Vendor],[],coins,[],true,[],Water:[Pack]),Form:0);

    private static TrialData Fixture()
    {
        var spec=new TrialSpec("trip-services",1,215,5,200,200,[71001],[71001],[],8,4,Start:At);
        var desk=new Contact(78000,false,At);
        return new(spec,new([],[],[],[]),[],new([]),placements:[new(1,71001,5,0,desk,desk,215,215)]);
    }

    private static void Check(bool ok,string detail)
    {
        if(!ok) throw new InvalidDataException("M06 supply "+detail);
    }

    private static ExpeditionPlanner Planner(TrialData data,int reserve=100)
    {
        var plan=new ExpeditionPlanner(TripMethods.Trial(data),geometry:_=>(a,b)=>new(a.Distance(b),0,0,0,true));
        plan.SetServices([],reserve);
        return plan;
    }

    private static Director Owner(TrialData data,ExpeditionPlanner plan,Func<Snapshot,TripService?>? extra=null)=>
        new(1,data.Contacts,data.Map,new(),CombatExperience.Empty(),null,
            trialRules:new([new(71001,5,1)],1u<<10,1u<<5))
        {FieldQuests=true,Expedition=plan,ProfessionRequest=extra};

    private static void Offers(TrialData data)
    {
        using var plan=Planner(data);
        var s=Frame();
        var other=new TripService(171,TripKind.Profession,new(100,At,true),70,3,1,0,1,50,"external");
        plan.SetServices([other],100);
        var d=Owner(data,plan,frame=>other with {Key=182,ValidUntil=frame.Time+10});
        d.RefreshTripServices(s,plan);
        var order=plan.Requests.Single(r=>r.Kind==TripKind.Supply);
        Check(plan.Requests.Count==3 && plan.Requests.Contains(other) && order.Cost==25 &&
            order.Site.Entry==Vendor.Entry && plan.Reserve==100,"extra requests or reserve");
        long stable=plan.Version;
        for(int tick=2;tick<=10;tick++) d.RefreshTripServices(s with {Seq=tick,Time=tick},plan);
        Check(stable==plan.Version,"continuous replanning");
        d.RefreshTripServices(s with {Seq=31,Time=32},plan);
        Check(plan.Version>stable && plan.Requests.Single(x=>x.Kind==TripKind.Supply).ValidUntil>32,"expiry");
        d.RefreshTripServices(Frame(10,150),plan);
        Check(plan.Requests.Single(x=>x.Kind==TripKind.Supply).Cost==50,"two-pack price");
        foreach(var frame in new[]{Frame(15,124),Frame(20),Frame(-1),s with {Slots=1},
            s with {Camp=s.Camp! with {Shops=[]}},s with {Camp=s.Camp! with {Water=[Pack with {Price=26}]}}})
        {
            d.RefreshTripServices(frame,plan);
            Check(plan.Requests.All(r=>r.Kind!=TripKind.Supply),"unavailable purchase planned");
        }
        var alias=Vendor with {Id=Vendor.Id+2};
        d.RefreshTripServices(s,plan);
        _=plan.Suggest(s,0,_=>false,true,0);
        plan.Calculation!.GetAwaiter().GetResult();
        var active=plan.Suggest(s,0,_=>false,true,0)?.Leg;
        Check(active!=null && active.Site.Actor==Vendor.Id,"lost provider identity");
        var replaced=s with {Seq=2,Time=2,Camp=s.Camp! with {Shops=[alias]}};
        d.RefreshTripServices(replaced,plan);
        Check(plan.Active==null && d.TripServiceStep(replaced,plan,active!)?.Op!=Op.VisitVendor,
            "paid previous provider after replacement");
        Console.WriteLine("M06 supply stock=15 cost=25 reserve=100 exact=125 short=124 stock=10 cost=50 extras=2 stable=9 refreshed=1 provider_change=rejected");
    }

    private static Snapshot ClassMenu(out Lesson offer,out int reserved)
    {
        int[] known=StudyCatalog.ClassThrough(5);
        var menu=StudyCatalog.Offers(6,known,[]).Where(l=>l.Trade==0).ToArray();
        var review=StudyPlan.Review(6,5000,known,[],[],null,menu);
        offer=review.Next??throw new InvalidDataException("missing class lesson");
        reserved=100+review.Reserve-offer.Price;
        var s=Frame(20,reserved+offer.Price);
        var tutor=Vendor with {Id=11,Entry=431,Trainer=true,Vendor=false};
        return s with {Level=6,Camp=s.Camp! with {Shops=[tutor],Water=[],Lessons=[],
            Professions=new(Book:known){DruidTrial=true},KnownLessonTokens=[]}};
    }

    private static void Visit(TrialData data,string scene,bool repeat=false,bool disableOnClose=false)
    {
        bool lesson=scene=="lesson";
        bool two=scene is "refill" or "disable-paid";
        var s=Frame(two?10:15,two?150:125);
        int reserve=100;
        Lesson? course=null;
        if(lesson) s=ClassMenu(out course,out reserve);
        if(scene=="changed") s=s with {Camp=s.Camp! with {Water=[Pack with {Price=20}]}};
        using var plan=Planner(data);
        var director=Owner(data,plan);
        var timer=new DecisionTiming();
        var start=s;
        double peak=0;
        string slowest="";
        int sent=0,debited=0,approved=0;
        bool opened=false,closed=false;
        Snapshot? before=null;
        ActionPlan? pending=null;
        for(int tick=0;tick<120;tick++)
        {
            s=s with {Time=1+tick*.25,Seq=tick+1};
            if(before!=null && pending!=null)
            {
                double elapsed=s.Time-before.Time;
                if(elapsed>=.5 && debited<sent)
                {
                    int amount=pending.Pack?.Price??pending.Training!.Price;
                    s=s with {Camp=s.Camp! with {Coins=s.Camp.Coins-amount}};
                    debited++;
                }
                if(elapsed>=1.25 && scene!="missing")
                {
                    s=lesson?s with {Camp=s.Camp! with {Lessons=[],KnownLessonTokens=[..s.Camp.KnownLessonTokens!,course!.Token],
                        Professions=s.Camp.Professions! with {Book=[..s.Camp.Professions.Book!,course.TeachingSpell!.Value]}}}:
                        s with {Bag=s.Bag! with {Water=s.Bag.Water+pending.Pack!.Quantity}};
                    Check(ServiceEvidence.Confirmed(before,s,pending),scene+" service readback");
                    before=null;
                    pending=null;
                    approved++;
                }
                else Check(!ServiceEvidence.Confirmed(before,s,pending),"receipt or debit alone");
            }
            long began=System.Diagnostics.Stopwatch.GetTimestamp();
            var action=timer.Decide(director,s);
            double ms=System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds;
            if(ms>peak){peak=ms;slowest=$"{tick}/{s.Ui.Pane}/{action.Op}";}
            if(plan.Calculation is {} calculation && !calculation.Wait(TimeSpan.FromSeconds(3)))
                throw new InvalidDataException("supply search timeout");
            if(tick==0) Console.WriteLine($"M06 supply {scene} reserve={plan.Reserve} requests={plan.Requests.Count} initial={action.Op}");
            Check(director.ConfirmedTripSupplies==approved,scene+" premature confirmation");
            if(scene=="stop" && opened)
            {
                Check(action.Op==Op.Stop && sent==0,"purchase after stop");
                closed=true;
                break;
            }
            if(closed)
            {
                if(scene=="missing")
                {
                    Console.WriteLine($"M06 supply after unresolved payment enabled={plan.Enabled} decision={action.Op} ms={ms:F3} background={director.AreaSurvey!=null} reason={action.Reason}");
                    if(director.AreaSurvey is {} survey) Check(survey.Wait(TimeSpan.FromSeconds(15)),"area ranking");
                }
                Check(action.Op is not (Op.Learn or Op.StockWater or Op.VisitVendor or Op.VisitTrainer),
                    "second service after closure "+scene);
                break;
            }
            Check(FieldSafety.Allowed(s,action),scene+" unsafe "+action.Op);
            s=s with {Last=null};
            if(action.Op==Op.Wait) continue;
            if(action.Op==(lesson?Op.VisitTrainer:Op.VisitVendor))
            {
                Check(!opened && plan.Active?.Leaf.Kind==TripKind.Supply && plan.Reserve==reserve,
                    scene+" was not nominated by the planner");
                opened=true;
                s=s with {Ui=new(lesson?Pane.Trainer:Pane.Merchant)};
                if(lesson)
                {
                    var menu=new TrainerMenu(action.Id,s.Camp!.Shops.Single().Entry,tick+1);
                    course=course! with {Menu=menu};
                    s=s with {Camp=s.Camp with {Menu=menu,Lessons=[course]}};
                }
                if(scene=="changed") s=s with {Camp=s.Camp! with {Water=[Pack]}};
                if(scene=="level") s=s with {Level=s.Level+1};
                if(scene=="reserve") plan.SetServices(plan.Requests,101);
                if(scene=="stop") plan.Stop();
                if(scene=="disable") plan.SetEnabled(false);
            }
            else if(action.Op is Op.StockWater or Op.Learn)
            {
                Check(opened && pending==null && scene is "refill" or "lesson" or "exact" or "missing" or "disable-paid",
                    scene+" repeated or forbidden payment");
                Check(lesson?action.Training==course:action.Pack==Pack,"wrong price");
                before=s;
                pending=action;
                sent++;
                if(scene=="disable-paid") plan.SetEnabled(false);
            }
            else if(action.Op==Op.LeaveService)
            {
                Check(opened && (pending==null || scene=="missing" && s.Time-before!.Time>=3),"left before evidence");
                closed=true;
                s=s with {Ui=new()};
                if(disableOnClose) plan.SetEnabled(false);
            }
            else throw new InvalidDataException($"M06 supply {scene} unexpected {action.Op} {action.Reason}");
            timer.Applied(s,action,action.Op.ToString());
            s=s with {Last=new(s.Seq,action,action.Op.ToString(),s.Time)};
        }
        int expected=scene switch {"refill"=>2,"lesson" or "exact" or "disable-paid"=>1,_=>0};
        Check(closed && opened && sent==(scene=="missing"?1:expected) && debited==sent && approved==expected,
            scene+" lost visit or repeated payment");
        Check(expected==0 || s.Camp!.Coins>=reserve && (lesson?s.Camp.KnownLessonTokens!.Contains(course!.Token):
            s.Bag!.Water==start.Bag!.Water+expected*Pack.Quantity),
            scene+" missing final effect");
        Console.WriteLine($"M06 supply {scene} repeat={repeat} seconds={s.Time-1:F2} yards=0 Work=0 Reward=0 empty_returns=0 minHP=100 sent={sent} proved={approved} spent={start.Camp!.Coins-s.Camp!.Coins} water={s.Bag!.Water} peak_tick_pane_op={slowest} {timer.Report()}");
    }

    private static void Village()
    {
        var loading=System.Diagnostics.Stopwatch.StartNew();
        _=WorldCompiler.TripDrinks.GetAwaiter().GetResult();
        Console.WriteLine($"M06 water catalog preloaded outside decisions ms={loading.ElapsedMilliseconds}");
        var spec=VillageProfile.Load().First(v=>v.Water is >=5 and <=15);
        var data=new TrialData(spec,new([],[],[],[]),[],AreaIndex.Load(spec.Map));
        var village=new VillageWorld(data);
        var start=spec.Village!.Cases.Single(x=>x.Level==spec.Level);
        var here=village.Inn.Pos;
        int coins=start.Coins,water=start.Water,slots=10,charges=0;
        var ui=new Dialog();
        using var plan=Planner(data);
        var director=Owner(data,plan);
        var timer=new DecisionTiming();
        Receipt? receipt=null;
        int estimate=0,ticks=0;
        bool closed=false;
        for(int tick=1;tick<=60;tick++)
        {
            ticks=tick;
            var bag=Frame(water).Bag!;
            var town=new CampFrame([],[],coins,[],true,[]);
            village.Observe(here,ui,ref bag,ref town);
            var s=Frame() with {Seq=tick,Time=tick*.25,Level=spec.Level,Zone=spec.Zone,Pos=here,Slots=slots,
                Completed=[],Camp=town,Bag=bag,Ui=ui,Last=receipt};
            var action=timer.Decide(director,s);
            if(plan.Calculation is {} query && !query.Wait(TimeSpan.FromSeconds(3)))
                throw new InvalidDataException("village search timeout");
            if(tick==1)
            {
                Check(town.Water?.Length==0,"premature merchant menu");
                var request=plan.Requests.SingleOrDefault(x=>x.Kind==TripKind.Supply && x.Site.Entry==spec.Village.Inn);
                Check(request!=null && request.Cost>0,"no forecast before real menu");
                estimate=request!.Cost;
            }
            if(closed) break;
            receipt=null;
            if(action.Op==Op.Wait) continue;
            Check(FieldSafety.Allowed(s,action) && action.Op is Op.VisitVendor or Op.StockWater or Op.LeaveService,
                "village rejected "+action.Op+" "+action.Reason);
            if(action.Op==Op.VisitVendor) Check(plan.Active?.Leaf.Kind==TripKind.Supply,"village not via HTN");
            if(action.Op==Op.StockWater) charges++;
            var effect=village.Dispatch(s,action,ref ui,ref coins,ref water,ref slots);
            Check(effect==action.Op.ToString(),"village dispatch "+effect);
            timer.Applied(s,action,effect!);
            receipt=new(s.Seq,action,effect!,s.Time);
            closed=action.Op==Op.LeaveService;
        }
        Check(closed && charges>0 && director.ConfirmedTripSupplies==charges && water==WaterPack.Target &&
            start.Coins-coins==estimate && coins>=plan.Reserve,"village forecast or supply not verified");
        Console.WriteLine($"M06 supply village menu_initial=0 estimate={estimate} spent={start.Coins-coins} water={start.Water}->{water} payments={charges} proved={director.ConfirmedTripSupplies} seconds={(ticks-1)*.25:F2} yards=0 Work=0 Reward=0 empty_returns=0 minHP=100 {timer.Report()}");
    }

    internal static void Run()
    {
        System.Globalization.CultureInfo.CurrentCulture=System.Globalization.CultureInfo.InvariantCulture;
        Pilot.UseLocalIndex();
        var data=Fixture();
        Offers(data);
        foreach(string scene in new[]{"exact","refill","lesson","changed","level","reserve","disable","disable-paid","missing","stop"}) Visit(data,scene);
        Visit(data,"exact",true);
        Visit(data,"missing",true);
        Visit(data,"missing",true,true);
        Village();
    }
}
