// Same enemy, terrain, health, book and exit for every purpose. Only the
// motive changes. A positive case must reach a real trial cast or walk.
internal static class AdmissionTests
{
    private const int Quest=748;
    private const ulong Site=951,Corpse=952;
    private static readonly Point Start=new(-2598.6f,-711.51f,-6.49f);
    private static readonly List<string> failures=[];
    private static void Check(bool ok,string name)
    {
        if(!ok) failures.Add(name);
    }
    private static (Func<TrialWorld> Create,Director D,Snapshot Frame,ActionPlan Shot) Scene()
    {
        var paths=new Pathfinder();
        var floor=paths.Map(Start,Start);
        var home=floor.Ground(Start);
        var at=floor.Ground(home with {X=home.X+26});
        var index=new AreaIndex([new(2949,at,8,8,5,false,false)]);
        Ability[] skills=[new(5176,5177,10,1500,30),new(5185,5185,20,1500,40)];
        TrialSpec spec=new("admission",1,215,8,200,210,[Quest],[],skills,34,7,Start:home);
        TrialTables tables=new([new(2949,1,1,1,7,2)],[new(1,8,50)],[],[]);
        var data=new TrialData(spec,tables,[new(Quest,0,0,2,[2949],[],[at],true)],index);
        TrialWorld StartTrial()
        {
            var world=new TrialWorld(data,2026,paths);
            world.StartWith(Quest);
            world.Advance(.1,.1);
            return world;
        }
        var frame=StartTrial().Observe(1);
        var mob=frame.Units.Single() with {Aggro=15,Hostile=true,Experience=true};
        frame=frame with {Units=[mob]};
        var d=new Director(1,data.Contacts,index,new(),CombatExperience.Empty(),null){FieldQuests=true};
        d.Agenda.Commit(frame,Quest,"admission");
        if(!SpinWait.SpinUntil(()=>{d.Warm(frame);return d.Ground(frame)!=null;},TimeSpan.FromSeconds(10)))
            throw new InvalidDataException("Missing admission MMAP");
        var shot=d.Step(frame);
        if(shot is not {Op:Op.Cast,Forecast.Exit.Length:3} || !FieldSafety.Allowed(frame,shot))
            throw new InvalidDataException($"Need a real solo pull before testing vetoes: {shot.Op} {shot.Reason}");
        return (StartTrial,d,frame,shot);
    }

    private static Snapshot Next(Snapshot s)=>s with {Time=s.Time+.1,Seq=s.Seq+1};
    private static bool Dispatch(Snapshot s,Snapshot fresh,ActionPlan cmd,TrialWorld? trial=null)
    {
        int calls=0;
        using var lane=new ExecutionLane(Guid.NewGuid().ToString("N"));
        var r=lane.Run(s,fresh,new(s.Seq,cmd,0),100,false,a=>{
            calls++;
            return trial?.Apply(fresh,a)??(a.Op==Op.Cast?"cast":"walk");
        },()=>fresh.Time);
        Check(calls<=1 && r.Issued==(calls==1),"invalid spy receipt");
        return calls!=0;
    }

    private static IEnumerable<(string Purpose,Snapshot S,ActionPlan Shot,ActionPlan Step)> Purposes(Snapshot s,ActionPlan shot)
    {
        var u=s.Units[0];
        var point=s.Pos.Toward(u.Pos,1.5f);
        var stride=new ActionPlan(Op.Walk,"test",Quest,u.Id,point){HuntApproach=true};
        var end=u.Pos with {X=u.Pos.X+15};
        var empty=s with {Work=[]};
        var body=new Actor(Corpse,2956,end,Dead:true,OwnLoot:true);
        var road=shot with {Quest=0,RoadEnd=end};
        var roadStep=stride with {Quest=0,RoadEnd=end};
        yield return ("quest",s,shot,stride);
        yield return ("resource",s with {Work=[new(Quest,4808,0,2,[],[2910],[u.Pos])],
                Resources=[new(Site,2910,u.Pos,false)]},
            shot with {GuardedSource=Site},stride with {GuardedSource=Site,HuntApproach=false});
        yield return ("loot",empty with {Units=[u,body]},road with {LootGuard=Corpse},roadStep with {LootGuard=Corpse});
        yield return ("road",empty,road,roadStep);
        yield return ("xp",empty,shot with {Quest=0,ExperiencePull=true},stride with {Quest=0});
    }

    private static void Contexts()
    {
        var (create,_,frame,shot)=Scene();
        var mob=frame.Units.Single();
        var memory=CombatExperience.Empty();
        // A hostile outside its own assistance radius but near the shooter.
        // The existence of an active quest must not make this patrol safer.
        var edge=mob with {Id=900,Entry=999999,Pos=frame.Pos with {X=frame.Pos.X-21}};
        var helpers=Enumerable.Range(0,3).Select(i=>mob with {Id=(ulong)(910+i),
            Pos=mob.Pos with {X=mob.Pos.X+5,Y=mob.Pos.Y+2*i}}).ToArray();
        if(Assistance.Radius(mob,helpers[0])!=10 || Assistance.Radius(mob,edge)!=null)
            throw new InvalidDataException("Assistance fixture changed");
        var costs=new Dictionary<int,Forecast>();
        foreach(var (name,s,open,walk) in Purposes(frame,shot))
        {
            int shots=0,steps=0;
            // Independent starts, so a walk cannot hide a cast behind a
            // movement lock or a previous cast behind the global cooldown.
            var caster=create();
            var walker=create();
            caster.Advance(.2,.1);
            walker.Advance(.2,.1);
            foreach(int n in new[]{0,1,2,3,-1})
            {
                Actor[] extra=n<0?[edge]:helpers[..n];
                var f=Next(s) with {Units=[..s.Units,..extra]};
                var cost=BattleForecast.Estimate(f,mob,memory,name=="resource");
                if(!costs.TryAdd(n,cost)) Check(costs[n]==cost,$"{name} changed physics for {n}");
                if(n<0) continue;
                Check(cost.Neighbors==n,$"{name} ignored helper {n}");
                Check(FieldSafety.Admission(f,open)==(n==0?PullAdmission.Open:PullAdmission.Threat) &&
                    FieldSafety.Admission(f,walk)==(n==0?PullAdmission.Approach:PullAdmission.Threat),
                    $"{name} typed verdict n={n}");
                bool cast=Dispatch(s,f,open,n==0?caster:null),step=Dispatch(s,f,walk,n==0?walker:null);
                if(cast) shots++;
                if(step) steps++;
                Check(FieldSafety.Opening(f,open)==(n==0) && cast==(n==0),$"{name} cast n={n}");
                Check(FieldSafety.Allowed(f,walk)==(n==0) && step==(n==0),$"{name} step n={n}");
            }
            caster.Advance(1.8,1.6);
            walker.Advance(.5,.3);
            int hit=mob.Health-caster.Observe(3).Units.Single().Health;
            float moved=walker.Observe(3).Pos.Flat(s.Pos);
            Check(hit>0 && moved>0 && caster.BadCommands+walker.BadCommands==0,$"{name} trial effect");
            foreach(var missing in new[]{s with {Work=null},s with {Journal=null},s with {Vitals=null}})
            {
                Check(FieldSafety.Admission(missing,open,mob.Id)==PullAdmission.Missing &&
                    FieldSafety.Admission(missing,walk)==PullAdmission.Missing &&
                    !FieldSafety.Opening(missing,open) && !FieldSafety.Allowed(missing,walk),
                    $"{name} incomplete field or training frame");
                Check(!Dispatch(s,Next(missing),open) && !Dispatch(s,Next(missing),walk),$"{name} missing fresh");
            }
            var attacked=s with {Units=[..s.Units,edge with {Attacker=true}]};
            Check(FieldSafety.Admission(attacked,open)==PullAdmission.Defend &&
                FieldSafety.Admission(attacked,walk)==PullAdmission.Defend,$"{name} attacker before Combat");
            if(name=="loot")
            {
                var lost=Next(s) with {Units=[mob]};
                Check(FieldSafety.Admission(lost,open)==PullAdmission.Purpose &&
                    !Dispatch(s,lost,open) && !Dispatch(s,lost,walk),"lost loot right before clearance");
            }
            Console.WriteLine($"{name}: solo+groups 0..3 helpers cast={shots}/4 walk={steps}/4 hit={hit} moved={moved:F2}");
        }
        var incomplete=frame with {Work=null,Hp=10};
        Check(!incomplete.CanEngage(mob) && !incomplete.CanPosition(mob),"missing work bypassed safety");
        Check(costs[-1].Neighbors==1,"edge patrol was discounted");
        var oldLesson=frame with {Journal=null,Hunt=Stage.Active,Work=[frame.Work![0] with {Quest=747}]};
        var lessonShot=shot with {Quest=747};
        var training=create();
        Check(oldLesson.Wants(747,mob.Entry) && training.Apply(oldLesson,lessonShot)=="unsafe" &&
            !training.Observe(2).Casting,"training fallback bypassed absent journal");
        var forecast=shot.Forecast!;
        foreach(var (f,expected) in new[]{
            (forecast with {Exit=null},PullAdmission.Exit),
            (forecast with {DamagePct=frame.Hp-Forecast.SafetyReserve+1},PullAdmission.Damage),
            (forecast with {Mana=frame.Vitals!.Mana,Reserve=1},PullAdmission.Mana),
            (forecast with {Mana=int.MaxValue,Reserve=1},PullAdmission.Mana)})
            Check(FieldSafety.Admission(frame,shot with {Forecast=f})==expected,$"budget {expected}");
    }

    private static void NeutralStride()
    {
        var (_,_,basis,shot)=Scene();
        var neutral=basis.Units.Single() with {Hostile=false,Sight=false,Level=3,Aggro=0};
        var watcher=neutral with {Id=914,Entry=999999,Hostile=true,Level=6,Aggro=20,
            Pos=basis.Pos with {X=basis.Pos.X-37}};
        var scene=basis with {Level=3,Units=[neutral,watcher]};
        var step=new ActionPlan(Op.Walk,"observe",Quest,neutral.Id,scene.Pos.Toward(neutral.Pos,6)){HuntApproach=true};
        var crossed=Next(scene) with {ForecastPositions=new Dictionary<ulong,Point>{{watcher.Id,step.Point!.Value}}};
        Check(scene.Neighbors(neutral)==1 && Dispatch(scene,Next(scene),step) && !Dispatch(scene,Next(scene),shot),
            "neutral observation confused with a shot");
        Check(!Dispatch(scene,crossed,step) && FieldSafety.PatrolVeto(crossed,step),"patrol entered observation stride");
        var visible=scene with {Units=[neutral with {Sight=true},watcher]};
        var tooShort=step with {Point=scene.Pos.Toward(neutral.Pos,1)};
        Check(!Dispatch(visible,Next(visible),tooShort) && Dispatch(visible,Next(visible),step) &&
            !Dispatch(visible,Next(visible),shot),"visible neutral needs a real separation");
    }

    private static void Corridor()
    {
        var (create,d,s,shot)=Scene();
        var last=shot.Forecast!.Exit![2];
        var patrol=s.Units.Single() with {Id=912,Pos=s.Pos with {Y=s.Pos.Y+75}};
        var far=Next(s) with {Units=[..s.Units,patrol]};
        var passes=far with {ForecastPositions=new Dictionary<ulong,Point>{{patrol.Id,patrol.Pos with {X=patrol.Pos.X+1}}}};
        var crosses=far with {ForecastPositions=new Dictionary<ulong,Point>{{patrol.Id,last}}};
        var passing=create();
        passing.Advance(.2,.1);
        Check(Dispatch(s,passes,shot,passing) && !FieldSafety.PatrolVeto(passes,shot),"passing patrol denied");
        passing.Advance(1.8,1.6);
        Check(passing.Observe(3).Units.Single().Health<s.Units[0].Health,"no damage after passing patrol");
        Check(!Dispatch(s,crosses,shot) && FieldSafety.PatrolVeto(crosses,shot),"crossing patrol accepted");
        var retry=Next(far) with {Last=new(s.Seq,shot,"stale",crosses.Time)};
        var second=d.Step(retry);
        var world=create();
        world.Advance(.4,.3);
        Check(second.Op==Op.Cast && second.Id==shot.Id && Dispatch(retry,Next(retry),second,world),
            "no fresh cast after clearance");
        world.Advance(2,1.6);
        Check(world.Observe(5).Units.Single().Health<s.Units[0].Health && world.BadCommands+passing.BadCommands==0,
            "no damage on fresh retry");
        Console.WriteLine($"corridor: passing/crossing/clear again next={second.Op}, veto={FieldSafety.Admission(crosses,shot)}, trial bad={world.BadCommands}");
    }

    internal static void Run()
    {
        failures.Clear();
        Pilot.UseLocalIndex();
        Contexts();
        NeutralStride();
        Corridor();
        if(failures.Count!=0) throw new InvalidDataException(string.Join(" | ",failures));
        Console.WriteLine("M01-02/03 admission and patrol passed");
    }
}
