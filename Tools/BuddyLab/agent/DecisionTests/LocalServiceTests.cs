internal static class LocalServiceTests
{
    private static readonly LocalCourse lesson=new(77,32,10,1000);
    private static readonly LocalSite stop=new(1,1,5,5,0,0,0,0,27,[]);
    private static readonly LocalSite master=new(2,1,9,10,9,0,0,0,0,[lesson]);

    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidDataException("Local service: "+message);
    }

    private static Snapshot Start(LocalSite site)
    {
        var npc=new LocalNpc(50,site.Entry,site.Pos,true,site.Node,[]);
        var local=new LocalFrame(site.City,2000,1000,[],[],[npc]);
        return new(1,1,site.Pos,Stage.Unknown,Stage.Unknown,[],new(),Level:24,Map:site.Map,
            Zone:site.Zone,Local:local);
    }

    private static Snapshot Next(Snapshot s,ActionPlan issued,LocalFrame local,string? effect=null)=>
        s with {Seq=s.Seq+1,Time=s.Time+.1,Local=local,Last=new(s.Seq,issued,effect??issued.Op.ToString(),s.Time)};

    public static void Run()
    {
        var sites=LocalServiceCatalog.Sites;
        Check(sites.Count(p=>p.Node>0)>=2 && sites.Count(p=>p.Lessons.Length>0)>=2,"catalog");
        foreach(var site in sites)
            Check(LocalServiceCatalog.Contains(site.Map,site.Zone,site.Pos,site.City),"bounds");
        foreach(var city in sites.Where(p=>p.City>0).GroupBy(p=>(p.Map,p.City)))
        foreach(var origin in city)
        foreach(var destination in city)
        {
            Check(destination.Near(origin.Map,origin.Zone,origin.Pos,origin.City),"cross-city visit");
            Check(!destination.Near(origin.Map,origin.Zone,origin.Pos,0),"unconfirmed city");
        }
        Flight();
        Study();
        ChangedMenu();
        Interrupted();
        LatePayment();
        Stale();
        AreaExit();
        ServiceRoutes();
        foreach(var site in sites.Where(p=>p.Node>0))
        {
            var step=new LocalServicePlan().Step(Start(site),new Travel(true));
            Check(step?.Op==Op.DiscoverFlight && step.Node==site.Node,"indexed location");
        }
        foreach(var site in sites.Where(p=>p.Lessons.Length>0)) AllCourses(site);
    }

    private static void AllCourses(LocalSite site)
    {
        var plan=new LocalServicePlan();
        var travel=new Travel(true);
        var s=Start(site);
        var local=s.Local! with {Coins=1000+site.Lessons.Sum(c=>c.Cost)};
        s=s with {Local=local};
        var visit=plan.Step(s,travel)!;
        Check(visit is {Op:Op.VisitMaster,Id:50},"indexed city");
        local=SimulatedTrainer.Menu(local with {Menu=visit.Id,Npcs=[local.Npcs[0] with {Lessons=site.Lessons}]},1);
        s=Next(s,visit,local);
        foreach(var expected in site.Lessons.OrderBy(c=>c.Cost).ThenBy(c=>c.Skill))
        {
            var purchase=plan.Step(s,travel)!;
            int row=Array.IndexOf(site.Lessons,expected)+1;
            Check(purchase.Op==Op.StudySkill && purchase.Course==expected with {Index=row,Menu=local.Trainer},
                "distinct available skills");
            local=local with {Skills=[..local.Skills,expected.Skill],Coins=local.Coins-expected.Cost};
            s=Next(s,purchase,local);
        }
        Check(plan.Step(s,travel)?.Op==Op.LeaveMaster && plan.ConfirmedSkills==site.Lessons.Length &&
            local.Coins==local.Reserve,"all location lessons with exact reserve");
    }

    private static void Flight()
    {
        var plan=new LocalServicePlan([stop]);
        var travel=new Travel(true);
        var s=Start(stop);
        var f=s.Local!;
        Check(plan.Step(s with {Local=null},travel)==null,"no local input");
        Check(plan.Step(s with {Combat=true},travel)==null,"combat");
        Check(plan.Step(s with {Local=f with {Nodes=[stop.Node]}},travel)==null,"known node");
        Check(plan.Step(s with {Pos=new(200,0,0),Local=f with {Npcs=[]}},travel)==null,"distant camp");
        var open=plan.Step(s,travel)!;
        Check(open?.Op==Op.DiscoverFlight && open.Id==50 && open.Node==stop.Node,"contact");
        var sent=Next(s,open!,f);
        Check(plan.Step(sent,travel)?.Op==Op.Wait && plan.ConfirmedFlights==0,"receipt only");
        var done=sent with {Seq=3,Time=1.3,Local=f with {Nodes=[stop.Node]}};
        Check(plan.Step(done,travel)==null && plan.ConfirmedFlights==1,"observed");
        Check(plan.Step(done,travel)==null && plan.ConfirmedFlights==1,"once");
        var wrong=f.Npcs[0] with {Node=stop.Node+1};
        Check(plan.Step(done with {Seq=4,Time=2,Local=f with {Npcs=[wrong]}},travel)?.Op!=Op.DiscoverFlight,
            "mismatched flight master");
    }

    private static Snapshot Visit(LocalServicePlan plan,Travel travel,params LocalCourse[] menu)
    {
        var s=Start(master);
        var visit=plan.Step(s,travel)!;
        Check(visit?.Op==Op.VisitMaster,"approach master");
        var f=s.Local!;
        return Next(s,visit!,SimulatedTrainer.Menu(f with {Menu=50,Npcs=[f.Npcs[0] with {Lessons=menu}]},1));
    }

    private static void Study()
    {
        var plan=new LocalServicePlan([master]);
        var travel=new Travel(true);
        var s=Start(master);
        var f=s.Local!;
        Check(plan.Step(s with {Local=f with {City=0}},travel)==null,"not in city");
        Check(plan.Step(s with {Level=9},travel)==null,"low level");
        Check(plan.Step(s with {Local=f with {Coins=1999}},travel)==null,"reserve");
        Check(plan.Step(s with {Local=f with {Skills=[lesson.Skill]}},travel)==null,"known skill");
        var discount=lesson with {Cost=900};
        var menu=Visit(plan,travel,discount);
        var paid=plan.Step(menu,travel)!;
        Check(paid?.Op==Op.StudySkill && paid.Course==discount with {Index=1,Menu=menu.Local!.Trainer},"actual discount");
        var state=menu.Local! with {Coins=1100};
        var sent=Next(menu,paid!,state);
        Check(plan.Step(sent,travel)?.Op==Op.Wait && plan.ConfirmedSkills==0,"debit alone");
        var after=sent with {Seq=4,Time=1.4,Local=state with {Skills=[discount.Skill]}};
        var close=plan.Step(after,travel)!;
        Check(close?.Op==Op.LeaveMaster && plan.ConfirmedSkills==1,"skill and coins");
        Check(plan.Step(Next(after,close!,after.Local! with {Menu=0}),travel)==null && !plan.Pending,"closed");
    }

    private static void ChangedMenu()
    {
        foreach(var choices in new LocalCourse[][]{[],[lesson with {Cost=1001}],[lesson with {Cost=-1}],
            [lesson with {Spell=34}],[lesson with {Level=1}],[lesson,lesson]})
        {
            var plan=new LocalServicePlan([master]);
            var travel=new Travel(true);
            var menu=Visit(plan,travel,choices);
            Check(plan.Step(menu,travel)?.Op==Op.LeaveMaster,"changed menu");
            Check(plan.ConfirmedSkills==0,"no imaginary lesson");
        }
        var busy=new LocalServicePlan([master]);
        var route=new Travel(true);
        var changed=Visit(busy,route,lesson);
        Check(busy.Step(changed with {Local=changed.Local! with {Menu=999}},route)?.Op!=Op.StudySkill,
            "different menu");
    }

    private static void Interrupted()
    {
        var plan=new LocalServicePlan([master]);
        var travel=new Travel(true);
        var s=Visit(plan,travel,lesson);
        var buy=plan.Step(s,travel)!;
        var interrupted=Next(s,buy,s.Local! with {Coins=1000});
        Check(plan.Step(interrupted with {Combat=true},travel)==null,"defense first");
        var late=interrupted with {Time=9,Seq=4,Local=s.Local! with {Menu=0}};
        Check(plan.Step(late,travel)==null && plan.Unconfirmed==1,"unknown outcome");
        Check(plan.Step(late with {Seq=5,Time=100},travel)==null,"no second payment");
        var flight=new LocalServicePlan([stop]);
        var at=Start(stop);
        var rejected=Next(at,flight.Step(at,travel)!,at.Local!,"held");
        Check(flight.Step(rejected,travel)?.Op!=Op.DiscoverFlight && flight.Rejected==1 &&
            flight.ConfirmedFlights==0,"declined dispatch");
    }

    private static void Stale()
    {
        var plan=new LocalServicePlan([master]);
        var travel=new Travel(true);
        var menu=Visit(plan,travel,lesson);
        var old=plan.Step(menu,travel)!;
        var revised=lesson with {Cost=900};
        var frame=menu.Local!;
        var updated=Next(menu,old,SimulatedTrainer.Menu(frame with {Npcs=[frame.Npcs[0] with {Lessons=[revised]}]},2),"stale");
        var fresh=plan.Step(updated,travel);
        Check(fresh?.Op==Op.StudySkill && fresh.Course==revised with {Index=1,Menu=updated.Local!.Trainer},
            "recheck price after stale");
        var stale=Next(updated,fresh!,updated.Local!,"stale");
        Check(plan.Step(stale,travel)?.Op!=Op.StudySkill && plan.Unconfirmed==0 && plan.ConfirmedSkills==0 &&
            plan.Rejected==0 && plan.Dropped==2,
            "bounded stale dispatch");
        var flight=new LocalServicePlan([stop]);
        var at=Start(stop);
        var known=Next(at,flight.Step(at,travel)!,at.Local! with {Nodes=[stop.Node]},"stale");
        Check(flight.Step(known,travel)==null && flight.ConfirmedFlights==0,
            "fresh state without attributing outside discovery");
    }

    private static void LatePayment()
    {
        var other=new LocalCourse(78,33,10,500);
        var site=master with {Lessons=[lesson,other]};
        var plan=new LocalServicePlan([site]);
        var route=new Travel(true);
        var first=Visit(plan,route,lesson);
        var paid=plan.Step(first,route)!;
        Check(paid.Op==Op.StudySkill,"late debit fixture");
        var f=first.Local!;
        var lost=Next(first,paid,f with {Menu=0,Trainer=null}) with {Time=6};
        Check(plan.Step(lost,route)==null && plan.Unconfirmed==1,"unconfirmed weapon lesson");
        var late=lost with {Seq=lost.Seq+1,Time=48,Local=f with {Menu=0,Trainer=null,Coins=2000}};
        Check(plan.Step(late,route)==null && plan.ConfirmedSkills==0,"other lesson before reconciliation");
        var proof=late with {Seq=late.Seq+1,Time=49,Local=late.Local! with {Skills=[lesson.Skill],Coins=1000}};
        Check(plan.Step(proof,route)==null && plan.ConfirmedSkills==1,"late payment not settled");
        var funded=proof with {Seq=proof.Seq+1,Time=50,Local=proof.Local! with {Coins=1500}};
        Check(plan.Step(funded,route)?.Op==Op.VisitMaster && plan.ConfirmedSkills==1,"different lesson after proof");
    }

    private static void AreaExit()
    {
        var plan=new LocalServicePlan([master]);
        var travel=new Travel(true);
        var visit=Visit(plan,travel,lesson);
        var purchase=plan.Step(visit,travel)!;
        var sent=Next(visit,purchase,visit.Local!);
        var retreat=sent with {Combat=true,Local=null};
        plan.Observe(retreat,travel);
        Check(!plan.Pending && plan.Unconfirmed==1 && plan.ConfirmedSkills==0,"retreat after purchase");
        Check(plan.Step(sent with {Seq=4,Time=50,Local=visit.Local! with {Menu=0}},travel)==null,
            "no repeat after interrupted purchase");

        var flight=new LocalServicePlan([stop]);
        var at=Start(stop);
        var changed=Next(at,flight.Step(at,travel)!,at.Local! with {Nodes=[stop.Node]}) with {Map=2};
        flight.Observe(changed,travel);
        Check(!flight.Pending && flight.Unconfirmed==1 && flight.ConfirmedFlights==0,"different map");

        var defended=new LocalServicePlan([master]);
        var route=new Travel(true);
        var menu=Visit(defended,route,lesson);
        var buy=defended.Step(menu,route)!;
        var effect=Next(menu,buy,menu.Local! with {Menu=0,Skills=[lesson.Skill],Coins=1000}) with {Combat=true};
        defended.Observe(effect,route);
        Check(!defended.Pending && defended.ConfirmedSkills==1 && defended.Unconfirmed==0,
            "effect observed before defense");
    }

    private static void ServiceRoutes()
    {
        var travel=new Travel(true);
        var plan=new LocalServicePlan([stop]);
        var s=Start(stop);
        const string other="service/2";
        travel.Arrive(new(Job.Vendor,0,s.Pos,2,other,3));
        Check(plan.Step(s with {Local=s.Local! with {Nodes=[stop.Node]}},travel)==null &&
            travel.ActiveKey==other,"retain campaign vendor");
        travel.Arrive(new(Job.Trainer,0,s.Pos,1,stop.Key,3));
        plan.Observe(s with {Local=null},travel);
        Check(travel.ActiveKey==null,"release local route on area exit");
    }
}
