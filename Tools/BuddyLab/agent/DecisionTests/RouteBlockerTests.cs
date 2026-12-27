internal static class RouteBlockerTests
{
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException("Road contact: "+why);
    }

    public static void Run()
    {
        Pilot.UseLocalIndex();
        Exercise(false);
        Exercise(true);
    }

    private static void Exercise(bool experience)
    {
        const int quest=748;
        var paths=new Pathfinder();
        Point origin=new(-2598.6f,-711.51f,-6.49f);
        var floor=paths.Map(origin,origin);
        var home=floor.Ground(origin);
        var at=floor.Ground(home with {X=home.X+26});
        var index=new AreaIndex([new(2949,at,8,8,5,false,false)]);
        Ability[] skills=[new(5176,5177,10,1500,30),new(5185,5185,20,1500,40)];
        TrialSpec spec=new("road",1,215,8,200,210,[quest],[],skills,34,7,Start:home);
        TrialTables tables=new([new(2949,1,1,1,7,2)],[new(1,8,50)],[],[]);
        var data=new TrialData(spec,tables,[new(quest,0,0,2,[2949],[],[at],true)],index);
        var world=new TrialWorld(data,2026,paths);
        world.StartWith(quest);
        world.Advance(.1,.1);
        var sample=world.Observe(1);
        var u=sample.Units.Single() with {Hostile=true,Aggro=15,Blocker=true,Experience=experience};
        var s=sample with {Units=[u],Work=[new(quest,0,0,2,[2956],[],[home],true)],
            Travel=experience?new(true,true,false,false,false,0,0,0,0,0):sample.Travel};
        var leg=new Goal(Job.Search,quest,home with {Y=home.Y+110},0,"original",3);
        var step=home.Toward(at,2);
        var walk=new ActionPlan(Op.Walk,"corridor",quest,Point:step);
        Point end=at with {X=at.X+10};
        Point[] lane=[end,leg.Target];
        Check(FieldSafety.Eligible(s) && !s.Objective(u) && !Passage.BlocksRoad(s,u,leg.Target) &&
            !Passage.Unsafe(s,step),"must be an unrelated blocker beyond the first stride");
        bool Found(Snapshot frame)=>RouteBlocker.Find(frame,step,lane)?.Id==u.Id;
        Check(Found(s),"first bend");
        Check(!Found(s with {Units=[u with {Pos=at with {Y=at.Y+18}}]}) &&
            !Found(s with {Units=[u with {Pos=at with {Z=at.Z+8}}]}) &&
            !Found(s with {Units=[u with {Free=false}]}) &&
            !Found(s with {Units=[u with {Elite=true}]}) &&
            !Found(s with {Units=[u,u with {Id=u.Id+1,Pos=at with {Y=at.Y+2}}]}) &&
            !Found(s with {Parking=true}) && !Found(s with {LinkRecovering=true}),
            "unrelated, ineligible or group contact");
        var director=new Director(1,data.Contacts,index,new(),CombatExperience.Empty(),null){FieldQuests=true};
        director.Agenda.Commit(s,quest,"original");
        if(!SpinWait.SpinUntil(()=>{director.Warm(s);return director.Ground(s)!=null;},TimeSpan.FromSeconds(10)))
            throw new InvalidDataException("Road terrain missing");
        Check(director.OpenPassage(s with {Mana=45},leg,walk,lane)==null &&
            director.OpenPassage(s with {Units=[u with {Level=s.Level+4}]},leg,walk,lane)==null,
            "poor forecast or insufficient reserve");
        var shot=director.OpenPassage(s,leg,walk,lane);
        if(shot is not {Op:Op.Cast,Quest:0,Forecast.Exit.Length:3} || shot.Id!=u.Id ||
            shot.RoadEnd!=end || !FieldSafety.Allowed(s,shot))
            throw new InvalidDataException($"Road shot failed: {shot?.Op} {shot?.Reason}");
        var fresh=s with {Time=.2,Seq=2};
        Check(!FieldSafety.Allowed(fresh with {Units=[u with {Pos=at with {Y=at.Y+40}}]},shot),
            "target left the corridor");
        world.Advance(.2,.1);
        using var laneOwner=new ExecutionLane(Guid.NewGuid().ToString("N"));
        var receipt=laneOwner.Run(s,fresh,new(s.Seq,shot,0),100,false,a=>world.Apply(fresh,a),()=>fresh.Time);
        world.Advance(1.8,1.6);
        Check(receipt.Issued && world.Observe(3).Units.Single().Health<u.Health && world.BadCommands==0 &&
            director.Agenda.Primary==quest && !director.Agenda.Cooling(quest,1.8),"cast or goal preservation");
    }
}
