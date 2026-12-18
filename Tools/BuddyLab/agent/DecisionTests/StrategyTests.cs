internal static class StrategyTests
{
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException("Strategy: "+why);
    }

    private static void ReturnToTrainer(Point here)
    {
        int entry=System.Text.Json.JsonSerializer.Deserialize<Campaign.Settings>(
            File.ReadAllBytes(Path.Combine(Paths.Root,"scenarios","campaign.json")))!.Trainers.First();
        var trainer=AreaIndex.Load(1).Sources(entry).Single(s=>!s.Optional && Pilot.Inside(1,s.Pos));
        var travel=new Travel(true);
        var goal=new Goal(Job.Trainer,0,trainer.Pos,(ulong)entry,"service/"+entry,3);
        var floor=new Pathfinder().Map(here,trainer.Pos);
        var frame=new Snapshot(1,0,here,Stage.Absent,Stage.Absent,[],new(),Level:14,Zone:17,Work:[]);
        for(int i=0;i<6000 && here.Distance(trainer.Pos)>4.2f;i++)
        {
            var action=travel.Go(frame with {Seq=i+1,Time=i*.1,Pos=here},[goal],rehearse:true);
            if(action.Op==Op.Walk && action.Point is { } end)
                here=floor.WalkSurface(here,here.Toward(end,.7f));
            if(action.Op==Op.Stop) throw new InvalidDataException(action.Reason);
        }
        Check(here.Distance(trainer.Pos)<=4.2f,$"training trip stalled at {here}");
    }

    private static void CompetingQuests(CampaignStrategy plan,Point here)
    {
        var planner=new IntentPlanner(false,false);
        var travel=new Travel(true);
        var near=new Resource(101,11,here with {X=here.X+5},true);
        var far=new Resource(102,12,here with {X=here.X+54},true);
        var frame=new Snapshot(1,0,here,Stage.Absent,Stage.Absent,[],new(),
            Journal:[new(1,Stage.Active),new(2,Stage.Active)],
            Work:[new(1,1,0,4,[],[11],[]),new(2,2,3,4,[],[12],[])],Resources:[near,far]);
        Check(QuestRanking.Choose(frame,[1,2],travel,planner).quest==1,"rules prefer shorter trip");
        Check(QuestRanking.Choose(frame,[1,2],travel,planner,plan).quest==2,"last pickup outweighs extra travel");
        var unsafeTrip=frame with {Units=[new Actor(33,13,far.Pos,10,Hostile:true)]};
        Check(QuestRanking.Choose(unsafeTrip,[1,2],travel,planner,plan).quest==1,"danger overrides progress");
    }

    public static void Run()
    {
        var data=Enumerable.Range(1,4).Select(i=>new PaceSample(i,215,77,0,10)).ToArray();
        var pace=new CampaignPace(data);
        Check(pace.Predict(215,11,0)==null,"exclude training region");
        Check(pace.Predict(17,77,0)==null,"exclude training species");
        Check(pace.Predict(17,12,0)==10,"known cost");
        Check(new CampaignPace(data[..2]).Predict(17,12,0)==null,"insufficient evidence");
        Check(new CampaignPace(data.Select(x=>x with {Seed=1})).Predict(17,12,0)==null,"no duplicate starts");
        var plan=new CampaignStrategy(pace);
        var point=new Point(-2310,-527,-8);
        CompetingQuests(plan,point);
        var actor=new Spawn(12,point,9,10,5,false,false,270);
        Check(plan.Cost(215,"camp",actor,10,50)==50,"no evidence fallback");
        Check(plan.Cost(17,"camp",actor,10,50)<plan.Cost(17,"camp",actor,10,100),"travel time");
        Check(plan.Cost(17,"camp",actor,10,50)<plan.Cost(17,"camp",actor with {Low=5,High=5},10,50),"gray target");
        plan.Credit("camp");
        plan.Depart();
        Check(plan.Cost(17,"camp",actor,10,50)<plan.Cost(17,"other",actor,10,50),"return after service");
        plan.Credit("other");
        Check(plan.Cost(17,"camp",actor,10,50)==plan.Cost(17,"other",actor,10,50),"old intent cleared");
        Check(plan.QuestCost(40,1,4)<plan.QuestCost(40,4,4),"finish near-complete tasks first");
        Lesson first=new(1,10,"one",80),second=new(2,11,"two",60);
        Check(plan.Training([first,second],70)==second,"affordable permitted lesson");
        Check(plan.Training([first,second],140)==first && plan.Reserve==140,"reserve all planned lessons");
        Check(plan.Training([],100)==null && plan.Reserve==0,"clear reserve");
        var veto=new CampaignVeto();
        var gray=new Actor(11,actor.Entry,point,4);
        Check(veto.Unrewarding(actor,gray,10),"gray opponent");
        veto.Progress();
        Check(veto.Blocked(actor,[]) && veto.Blocked(actor,[gray]),"gray memory across travel and kills");
        var fresh=gray with {Id=12,Level=9};
        Check(!veto.Blocked(actor,[fresh]) && !veto.Unrewarding(actor,fresh,10),"different rewarding occupant");
        Check(!veto.Blocked(actor,[]),"cleared after replacement");
        var cohort=actor with {Entry=13,Low=21,High=23};
        Check(veto.Unrewarding(cohort,gray with {Entry=13,Level=22},29) &&
            veto.Blocked(cohort,[]) && !veto.Blocked(actor,[]),"separate sites and level thresholds");
        var areas=CampaignAreas.Load(1,AreaIndex.Load(1));
        var here=new Point(-2223.03f,-1133.4316f,3.0994277f);
        var threats=areas.Spawns.Where(a=>a.Pos.Distance(here)<90 && a.Hostile(5))
            .Select((a,i)=>new Actor((ulong)i+11,a.Entry,a.Pos,a.Low,Hostile:true)).ToArray();
        var move=areas.Choose(here,13,new(),p=>p.Low<=13,threats);
        Check(move!=null,"emigrate to next district");

        foreach(var origin in new[]{new Point(-3437.43f,-2244.6611f,91.74732f),new Point(-3394.8599f,-2253.8271f,91.79954f),new Point(-3437.165f,-2244.6296f,91.74667f)})
        {
            var nearby=areas.Spawns.Where(a=>a.Pos.Distance(origin)<90 && a.Hostile(5))
                .Select((a,i)=>new Actor((ulong)i+11,a.Entry,a.Pos,a.Low,Hostile:true)).ToArray();
            var remote=areas.Choose(origin,29,new(),p=>p.Low>22,nearby);
            Check(remote!=null,"relocate when nearby opponents no longer give XP at "+origin);
        }
        var model=CampaignPace.Load(areas);
        Check(model.Predict(17,3459,1)>0 && model.Predict(215,2958,1)>0,"held-out forecasts");
        ReturnToTrainer(new(-715.9194f,-2179.2036f,160.65959f));
        ReturnToTrainer(new(-612.6701f,-2201.3564f,220.98344f));
        Console.WriteLine("E4 strategy checks passed");
    }
}
