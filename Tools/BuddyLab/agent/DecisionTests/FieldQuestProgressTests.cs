using System.Text.Json;

internal static class FieldQuestProgressTests
{
    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidDataException("F3.1 quest progress · "+message);
    }

    private static Snapshot State(Point at,params int[] quests)=>new(1,1,at,Stage.Absent,Stage.Absent,[],new(),
        Level:25,Zone:331,Journal:quests.Select(q=>new JournalEntry(q,Stage.Active)).ToArray(),
        Work:parts.Value.Where(t=>quests.Contains(t.Quest)).ToArray(),Completed:[216],Sources:[],Resources:[]);

    private static readonly Lazy<QuestPart[]> parts=new(()=>JsonSerializer.Deserialize<QuestPart[]>(
        File.ReadAllBytes(AreaIndex.Objectives))!);

    private static void Removed(Snapshot s,int id)
    {
        var d=new Director(false){FieldQuests=true};
        d.Agenda.Commit(s,id,"test");
        d.Step(s);
        var absent=s with {Seq=2,Time=1.2,Journal=[],Work=[]};
        d.Step(absent);
        Check(d.Agenda.Primary==0 && d.Withdrawn.Contains(id),"stale goal after disappearance");
        var restored=new Director(false){FieldQuests=true,PreviousJournal=d.Withdrawn};
        var source=QuestCatalog.For(s.Map).First(q=>q.Quest==id && q.Start!=null).Start!;
        var nearby=absent with {Pos=source.Pos,Sources=[new(377,source.Entry,source.Pos,Available:true,Reach:true)]};
        var talk=restored.Step(nearby);
        var offer=restored.Step(nearby with {Seq=3,Time=1.5,Ui=new(Pane.Offer,id)});
        Check(talk.Op!=Op.Accept && offer.Op!=Op.Accept && restored.Withdrawn.Contains(id),"reaccepted removed quest");
        restored.Step(s with {Seq=4,Time=1.7});
        Check(!restored.Withdrawn.Contains(id),"external journal restoration");
        var paid=new Director(false){FieldQuests=true,PreviousJournal=[id]};
        paid.Step(absent with {Completed=[id]});
        Check(!paid.Withdrawn.Contains(id),"reward mistaken for removal");
    }

    private static void Replay(string path)
    {
        var watch=new FieldProgress{Primary=6441,RequireObjective=true};
        var travel=new Travel(true);
        var planner=new IntentPlanner(true,false);
        planner.Prime(1,AreaIndex.Load(1));
        double? redirect=null;
        int search=0,hunt=0;
        foreach(var line in FieldReview.Lines(path))
        {
            var r=FieldRow.Read(line);
            if(r.Reply?.Action is not {Op:Op.Walk,Quest:6441,Point:{ } step} action) continue;
            var s=r.Frame;
            if(action.Id==0) search++; else hunt++;
            // Replay the actual positions, sightings and objective counters.
            // The archive contains stride endpoints, not the complete route.
            planner.Observe(s);
            travel.Arrive(new(action.Id==0?Job.Search:Job.Hunt,action.Quest,step,action.Id,
                action.Id==0?"search":"hunt"+action.Id,3));
            if(watch.Watch(s,travel,planner)!=null) {redirect=s.Time;break;}
        }
        Console.WriteLine($"Recorded search {search}, approach {hunt}, redirect {redirect:F1}");
        Check(search>0 && hunt>0 && redirect is >=170 and <275,"observed movement cycle");
    }

    private static void Rank(Snapshot s)
    {
        var director=new Director(false){FieldQuests=true};
        director.Step(s);
        Check(director.Agenda.WaitingForLevel(25) && director.Agenda.WaitingForLevel(6441) &&
            director.Agenda.Primary==0,"both routes are yellow at level 25");
        s=s with {Level=28};
        var stop=System.Diagnostics.Stopwatch.StartNew();
        long tick=0;
        bool chose=SpinWait.SpinUntil(()=>
        {
            var frame=s with {Seq=++tick,Time=1+stop.Elapsed.TotalSeconds};
            director.Step(frame);
            return director.Agenda.Primary>0;
        },TimeSpan.FromSeconds(6));
        Check(chose && director.Agenda.Primary==25 && director.Agenda.WaitingForLevel(6441),
            "return to first green route before the stronger pack");
    }

    private static void MovementContinuity()
    {
        var s=State(new(-3183.2f,-929.4f,52.6f),757) with {Moving=true,Zone=215};
        var issued=new Point(-3183.201f,-932.96075f,52.098015f);
        var next=new Point(-3183.4646f,-933.88684f,52.093735f);
        Check(Passage.KeepStride(s,issued,next),"retain an advancing short stride");
        Check(!Passage.KeepStride(s,issued,s.Pos with {X=s.Pos.X+5}) &&
            !Passage.KeepStride(s with {Units=[new(90,88,issued,5,Hostile:true)]},issued,next) &&
            !Passage.KeepStride(s with {Moving=false},issued,next),"turn, approaching patrol and standstill");
        var record=new DetourProgress();
        var a=new Point(-3081.2f,-1215.1f,86.4f);
        var b=new Point(-3079.8f,-1214.1f,86.2f);
        var goal=new Goal(Job.PickUp,111,new(-3108,-1200,85),15,"guarded",3.5f);
        Check(!record.Repeated(goal,a,1) && !record.Repeated(goal,b,1.6) &&
            !record.Repeated(goal,a,2.2) && record.Repeated(goal,b,2.8),"repeated local detours across corridor changes");
        for(int i=0;i<8;i++)
            Check(!record.Repeated(goal with {Key="other"},a with {X=a.X-i*3},3+i),"progress through successive bends");
        var shore=new Point(-2053.9f,-360.2f,-7);
        var turn=new Point(-2014.6f,-423.7f,-7.2f);
        var crossing=goal with {Target=new(-2158.6f,-392.948f,-3.03f)};
        Check(!record.Repeated(crossing,shore,20) && !record.Repeated(crossing,turn,34) &&
            !record.Repeated(crossing,shore with {Y=-361},48) && record.Repeated(crossing,turn with {X=-2015},62),
            "long reversal across replans near a crossing");
        var longer=new DetourProgress();
        Point[] circuit=[a,b,a with {X=a.X+20},b with {Y=b.Y+40},a with {Y=a.Y+16},a,b,a with {X=a.X+20}];
        Check(circuit.Select((p,i)=>longer.Repeated(goal,p,i*5)).Any(x=>x),"return through a multi-bend circuit");
        Check(!longer.Repeated(goal,turn,180),"expired turns do not affect later trips");
    }

    private static ActionPlan Decide(Snapshot scene)
    {
        var player=new FieldPlayer();
        int tick=0;
        var watch=System.Diagnostics.Stopwatch.StartNew();
        ActionPlan choice=new(Op.Wait,"");
        SpinWait.SpinUntil(()=>
        {
            choice=player.Step(scene with {Seq=++tick,Time=scene.Time+watch.Elapsed.TotalSeconds,
                View=new(tick+1,30,10,0,0,0,0,0,0,false)});
            // A moving arrival can request a halt while the terrain is loading.
            // Feed back one confirmed stop, retaining the same guard and sight.
            if(scene.Moving && choice.Op==Op.Halt && choice.Id==0)
            {
                scene=scene with {Moving=false,Motion=null};
                return false;
            }
            return choice.Op!=Op.Wait || choice.Id!=0;
        },TimeSpan.FromSeconds(5));
        Console.WriteLine($"Guard level {scene.Level}: {choice.Op} {choice.Reason} {choice.Point}");
        return choice;
    }

    internal static void RecordedGuard(Snapshot frame)
    {
        var scene=frame with {Last=null};
        var guard=scene.Units.Single(u=>u.Hostile && !u.Dead);
        var move=Decide(scene);
        Check(move is {Op:Op.Walk,GuardedSource:>0} && move.Id==guard.Id &&
            FieldSafety.Allowed(scene,move),"recorded isolated guard approach");
        var there=scene with {Moving=false,Motion=null,Pos=move.Point!.Value,
            Units=scene.Units.Select(u=>u==guard?guard with {Sight=true}:u).ToArray()};
        Check(Decide(there) is {Op:Op.Cast} cast && cast.Id==guard.Id && FieldSafety.Allowed(there,cast),
            "recorded resources allow the pull if sight clears");

        var terrain=new Terrain(Paths.Maps,scene.Pos,scene.Pos,scene.Map);
        var test=new GuardPosition(scene,scene.Sources!.Single(x=>x.Id==move.GuardedSource).Id,guard);
        var angles=new HashSet<Point>();
        var current=scene;
        while(test.Next(current,guard,move.Quest,terrain) is { } step)
        {
            Check(step.Op is Op.Walk or Op.Wait && current.Time-scene.Time<8,"bound attempts if sight stays blocked");
            if(step.Point is Point p) Check(angles.Add(p),"no oscillation at a blocked angle");
            current=current with {Pos=step.Point??current.Pos,Moving=false,Motion=null,Time=current.Time+.5};
        }
        Check(angles.Count>=2,"try another angle before deferring a hidden guard");
    }

    private static void GuardAfterBuff(Snapshot scene,Op expected)
    {
        var player=new FieldPlayer();
        var tick=scene.Seq;
        ActionPlan Step(Snapshot s)=>player.Step(s with {Seq=++tick,Last=null,
            View=new(tick+1,30,10,0,0,0,0,0,0,false)});
        var wait=Step(scene);
        Check(wait.Op is Op.Halt or Op.Wait && wait.Quest==24857 && wait.Reason.Contains("ман"),
            $"recover before guarded source instead of leaving · {wait.Op} {wait.Reason}");
        var ready=scene with {Time=scene.Time+4,Moving=false,Motion=null,Mana=100,
            Vitals=scene.Vitals! with {Mana=scene.Vitals.Max,Gcd=false}};
        var choice=wait;
        SpinWait.SpinUntil(()=>
        {
            choice=Step(ready);
            ready=ready with {Time=ready.Time+.05};
            return choice.Op!=Op.Wait;
        },TimeSpan.FromSeconds(3));
        Check(choice.Op==expected && choice.Quest==24857 && FieldSafety.Allowed(ready,choice),
            $"resume the same guarded objective after observed recovery · {choice.Op} {choice.Quest} {choice.Reason}");
    }

    private static void GuardedSource()
    {
        var file=Path.Combine(Paths.Root,"datasets","agent","field-20261220-015318.jsonl");
        if(File.Exists(file))
            GuardAfterBuff(FieldReview.Lines(file).Take(120).Select(FieldRow.Read).First(r=>r.Frame.Seq==104).Frame,Op.Walk);
        // Recorded positions. Before the bridge change a guard's availability and sight
        // were never queried. Exercise both possible results of those live checks.
        var hero=new Point(-3081.2407f,-1215.3878f,86.39416f);
        var map=new Source(42,3076,new(-3108,-1200,85.241f),Object:true,Available:true);
        var sentry=new Actor(31,3229,new(-3103.75f,-1196.7f,85.455925f),5,Hostile:true,Aggro:21,Health:102);
        var s=State(hero,757,3376) with {Level=4,Zone=215,Sources=[map],Units=[sentry],
            Completed=[752,747,753,3094,755,750,780],Vitals=new(116,116,
                [new(5176,5176,5,1500,30),new(5185,5185,11,1500,40),new(8921,8921,14,0,30),new(774,774,14,0,40)],
                false,false,false,0,false,Mark:true,MaxHealth:128)};
        var spent=s with {Mana=83,Vitals=s.Vitals! with {Mana=97},Units=[sentry with {Id=83,Entry=1234}]};
        GuardAfterBuff(spent,Op.Cast);
        foreach(var changed in new[]{spent with {Time=spent.Time+16},
            spent with {Time=spent.Time+1,Units=[spent.Units[0],sentry]}})
        {
            var director=new Director(false,rite:true,autonomous:true){FieldQuests=true};
            Check(director.Step(spent).Reason.Contains("ман") &&
                director.Step(changed with {Seq=spent.Seq+1}) is {Op:Op.Halt} pause &&
                pause.Reason.Contains("откладываю подход"),"stop preparing on timeout or additional guard");
        }
        var cast=Decide(s);
        Check(cast is {Op:Op.Cast,Id:31,Forecast:not null} && FieldSafety.Allowed(s,cast),"isolated guard blocks live source");
        Check(!FieldSafety.Allowed(s with {Sources=[]},cast) &&
            !FieldSafety.Allowed(s with {Sources=[map with {Available=false}]},cast) &&
            !FieldSafety.Allowed(s with {Units=[sentry with {Free=false}]},cast) &&
            !FieldSafety.Allowed(s with {Units=[sentry with {Elite=true}]},cast) &&
            !FieldSafety.Allowed(s with {Units=[sentry with {Sight=false}]},cast) &&
            !FieldSafety.Allowed(s with {Units=[sentry,sentry with {Id=11}]},cast) &&
            !FieldSafety.Allowed(s with {Sources=[map with {Pos=hero with {X=hero.X+40}}]},cast),
            "guard decision revalidated before execution");
        var edge=s with {Pos=new(-3081.1633f,-1215.9893f,86.38462f)};
        Check(Decide(edge) is {Op:Op.Cast} edgeCast && FieldSafety.Allowed(edge,edgeCast) &&
            !FieldSafety.Allowed(edge with {Pos=sentry.Pos with {X=sentry.Pos.X+30.1f}},edgeCast),
            "stationary guard in final half yard and out-of-range readback");
        var upper=s with {Units=[sentry with {Level=7,Health=72}]};
        Check(Decide(upper).Op==Op.Cast,"favorable +3 guard");
        Check(Decide(s with {Units=[sentry with {Level=8}]}).Op==Op.Halt,"defer +4 guard");
        Check(Decide(s with {Units=[sentry with {Free=false,Sight=false}]}).Op==Op.Halt,"unverified guard");
        // Two approaches ended at 30.69 and 30.80 yd on a 30 yd spell. A
        // second guard has a different identification and is already in range.
        foreach(var start in new[]{new Point(-3076.2f,-1210.1f,87),new Point(-3076.1f,-1210.1f,87),hero})
        {
            var guard=sentry with {Aggro=22,Sight=false,Id=start==hero?32UL:31UL};
            var before=s with {Pos=start,Level=3,Units=[guard]};
            var move=Decide(before);
            Check(move.Op==Op.Walk && move.GuardedSource==map.Id && move.Id==guard.Id &&
                FieldSafety.Allowed(before,move),"move to a reachable casting angle on an isolated guard");
            var at=move.Point!.Value;
            var ready=before with {Pos=at,Units=[guard with {Sight=true}]};
            Check(ready.GuardInRange(guard) && Passage.Clearance(guard.Pos,start,at)>=guard.Aggro+5 &&
                at.Flat(start)>1.5f && Decide(ready) is {Op:Op.Cast} shot && FieldSafety.Allowed(ready,shot),
                "step ends at casting range with room to react and sight revalidated");
            Check(!FieldSafety.Allowed(before with {Sources=[]},move) &&
                !FieldSafety.Allowed(before with {Units=[guard,sentry with {Id=55,Pos=at}]},move) &&
                !FieldSafety.Allowed(before with {Units=[guard with {Aggro=29}]},move) &&
                !FieldSafety.Allowed(before with {ForecastPositions=new Dictionary<ulong,Point>{{guard.Id,at}}},move) &&
                !FieldSafety.Allowed(before,move with {GuardedSource=0}) &&
                !FieldSafety.Allowed(before,move with {Point=guard.Pos}),"guard exception stays scoped to a safe stride");
            var patrol=sentry with {Id=55,Pos=start with {X=start.X+60}};
            var clear=before with {Units=[guard,patrol]};
            var intercepted=clear with {ForecastPositions=new Dictionary<ulong,Point>{{patrol.Id,at}}};
            Check(FieldSafety.Allowed(clear,move) && FieldSafety.PatrolVeto(intercepted,move),
                "patrol moving into the firing position cancels this step");
        }
    }

    internal static void OpeningAlternatives()
    {
        var hero=new Point(-3169.694f,-23.518673f,60.05427f);
        var wolf=new Actor(3,9,hero with {X=hero.X+37},6,Hostile:true,Aggro:20,Health:120);
        var quarry=new Actor(1,2961,hero with {X=hero.X-24},3,Health:71);
        var scene=State(hero,750) with {Level=3,Zone=215,Units=[quarry,wolf],
            Vitals=new(93,93,[new(5176,5176,5,1500,30),new(5185,5185,11,1500,40)],
                false,false,false,0,false,MaxHealth:120)};
        scene=CheckedProviders(scene);
        var player=new FieldPlayer();
        int tick=0;
        ActionPlan Next(Snapshot f)=>player.Step(f with {Seq=++tick,Time=tick*.05,
            View=new(tick+1,30,10,0,0,0,0,0,0,false)});
        ActionPlan choice=new(Op.Wait,"");
        SpinWait.SpinUntil(()=>(choice=Next(scene)).Op is Op.Walk or Op.Stop or Op.Cast,TimeSpan.FromSeconds(5));
        Console.WriteLine($"Reposition: {choice.Op} {choice.Reason} {choice.Point}");
        Check(choice is {Op:Op.Walk,Id:1,Point:{ } step} && FieldSafety.Allowed(scene,choice) &&
            (scene with {Pos=step}).Neighbors(quarry)==0,"reach isolated opening on walkable ground");
        var intercepted=scene with {ForecastPositions=new Dictionary<ulong,Point>{{wolf.Id,hero}}};
        Check(!EscapeRoute.Suitable(intercepted,quarry,choice.Point!.Value),"moving patrol closes firing position");
        var ambushed=scene with {Combat=true,Units=[quarry,wolf with {Level=3,Attacker=true,Pos=hero,Melee=true}]};
        Check(Next(ambushed) is {Op:Op.Focus,Id:3},"defense supersedes repositioning");
        var safe=scene with {Units=[quarry]};
        var nextSafe=Next(safe);
        Check(nextSafe is {Op:Op.Cast,Forecast:not null} cast && cast.Id==quarry.Id &&
            FieldSafety.Allowed(safe,cast) && !FieldSafety.Allowed(scene,cast),"fresh risk check and dispatch refusal: "+nextSafe.Reason);
        player=new FieldPlayer();
        var closer=quarry with {Id=2,Pos=hero with {X=hero.X+22}};
        var pair=scene with {Units=[closer,quarry,wolf with {Pos=hero with {X=hero.X+43}}]};
        Check(pair.CanEngage(closer) && pair.Neighbors(closer)==1 && pair.Neighbors(quarry)==0,"mixed targets");
        SpinWait.SpinUntil(()=>(choice=Next(pair)).Op is Op.Cast or Op.Stop or Op.Walk,TimeSpan.FromSeconds(5));
        Check(choice is {Op:Op.Cast,Id:1} && FieldSafety.Allowed(pair,choice),"isolated alternative before moving");
    }

    private static Snapshot CheckedProviders(Snapshot s)=>s with
    {
        Sources=QuestCatalog.For(s.Map).Select(c=>c.Start).OfType<Contact>()
            .Where(c=>c.Pos.Distance(s.Pos)<255).DistinctBy(c=>c.Entry)
            .Select(c=>new Source((ulong)c.Entry,c.Entry,c.Pos,Unavailable:true)).ToArray()
    };

    private static void NearbyFinish()
    {
        var point=new Point(3365,1015,3.4f);
        var s=State(point,6462) with {Slots=2,Work=[new(6462,41,3,4,[88],[],[point with {X=point.X+75}])]};
        Check(QuestRanking.NearbyFinish(s,6462),"another district, last item nearby");
        Check(!QuestRanking.NearbyFinish(s with {Slots=1},6462),"keep space for loot");
        Check(!QuestRanking.NearbyFinish(s with {Work=[s.Work![0] with {Current=2}]},6462),"several remaining");
        Check(!QuestRanking.NearbyFinish(s with {Pos=point with {X=point.X-300}},6462),"distant objective");
        string path=Path.Combine(Paths.Root,"datasets","agent","field-20261219-114105.jsonl");
        if(!File.Exists(path)) return;
        var last=FieldReview.Lines(path).Where(l=>l.Contains("\"Seq\":27570,")).Select(FieldRow.Read)
            .First(r=>r.Frame.Seq==27570).Frame with {Last=null};
        var d=new Director(false,rite:true,autonomous:true){FieldQuests=true};
        d.Agenda.Commit(last,757,"pending reward");
        var timer=System.Diagnostics.Stopwatch.StartNew();
        int tick=0;
        ActionPlan result=new(Op.Wait,"");
        SpinWait.SpinUntil(()=>
        {
            result=d.Step(last with {Seq=++tick,Time=last.Time+timer.Elapsed.TotalSeconds});
            return result.Op is Op.Walk or Op.Cast or Op.Stop;
        },TimeSpan.FromSeconds(6));
        Console.WriteLine($"Local finish {d.Agenda.Primary} {result.Op} {result.Quest} {result.Reason}");
        Check(d.Agenda.Primary==3376 && result.Quest==3376 && result.Op is Op.Walk or Op.Cast,
            "look for nearby last objective before remote sale");
    }

    private static void CrowdedOpening()
    {
        string path=Path.Combine(Paths.Root,"datasets","agent","field-20261219-105545.jsonl");
        if(!File.Exists(path)) return;
        var last=FieldReview.Lines(path).Select(FieldRow.Read).TakeWhile(r=>r.Mode!="f31" || r.Frame.Seq<=12478)
            .First(r=>r.Mode=="f31" && r.Frame.Seq==12478).Frame;
        // The live route had already checked nearby quest providers. A cold planner has no such history.
        last=CheckedProviders(last);
        var target=last.Units.Single(u=>u.Sight && last.Wants(750,u.Entry));
        Check(last.CanEngage(target) && last.Neighbors(target)==1,"recorded threat on edge of pull radius");
        var player=new FieldPlayer(new FieldLearning(null,testing:true));
        int tick=0;
        var watch=System.Diagnostics.Stopwatch.StartNew();
        ActionPlan Next(Snapshot scene)=>player.Step(scene with {Seq=++tick,Last=null,
            Time=last.Time+watch.Elapsed.TotalSeconds,View=new(tick+1,30,10,0,0,0,0,0,0,false)});
        ActionPlan choice=new(Op.Wait,"");
        int skipped=0;
        SpinWait.SpinUntil(()=>
        {
            choice=Next(last);
            if(choice.Op==Op.Wait && choice.Id==target.Id) skipped++;
            return choice.Op is Op.Walk or Op.Stop or Op.Cast;
        },TimeSpan.FromSeconds(6));
        Console.WriteLine($"Crowded opening: {choice.Op} {choice.Id} {choice.Reason} skipped={skipped}");
        Check(skipped<=1,"first route preserves target deferral");
        Check(choice is {Op:Op.Walk,Quest:750,Point:{ } step} && FieldSafety.Allowed(last,choice) &&
            (choice.Id!=target.Id && last.Units.Any(u=>u.Id==choice.Id && last.Wants(750,u.Entry)) ||
             (last with {Pos=step}).Neighbors(target)==0),"safe alternative target or firing position");
    }

    private static void MovingExit()
    {
        var path=Path.Combine(Paths.Root,"datasets","agent","field-20261219-215641.jsonl");
        if(!File.Exists(path)) return;
        var frames=FieldReview.Lines(path).Where(l=>l.Contains("\"Seq\":4861")).Select(FieldRow.Read)
            .Where(r=>r.Frame.Seq is >=48610 and <=48615).Select(r=>r.Frame).ToArray();
        var first=frames.First();
        var expired=new Point(-1911.6764f,-66.63846f,-6.0794377f);
        var later=frames.Single(f=>f.Seq==48613);
        Check(first.Units.Count(u=>u.Attacker)==3 && later.Pos.Distance(expired)>13.5,"recorded pursuit");
        var player=new FieldPlayer(planner:s=>new(Op.Escape,"previous heading",Point:expired));
        var redirected=player.Step(later with {View=new(20,30,10,0,0,0,0,0,0,false)});
        Check(redirected.Op!=Op.Stop && !later.SafeEscape(expired),"stale retreat cannot end defense");
        var director=new Director(false,rite:true,autonomous:true){FieldQuests=true};
        Check(SpinWait.SpinUntil(()=>{director.Warm(first);return director.Ground(first)!=null;},
            TimeSpan.FromSeconds(8)),"terrain");
        int moved=0;
        foreach(var frame in frames)
        {
            var next=director.Step(frame);
            if(next.Op==Op.Escape) moved++;
            Check(next.Op!=Op.Stop && FieldSafety.Allowed(frame,next),"disengage at "+frame.Seq+" "+next.Op);
        }
        Check(moved>0,"three attackers trigger escape");
        var quest=Pilot.ItemUses.Single(x=>x.Quest==11129);
        var site=first with {Combat=false,Moving=false,Last=null,Units=[new(382,quest.Target,first.Pos,Free:false)],
            Work=[new(quest.Quest,quest.Item,1,1,[],[],[])],ForecastPositions=null,Travel=null};
        var use=new ActionPlan(Op.UseQuestItem,"",quest.Quest,382,Item:quest.Item,Spell:quest.Spell);
        Check(FieldSafety.Allowed(site,use) && !FieldSafety.Allowed(site with {Work=[]},use) &&
            !FieldSafety.Allowed(site with {Journal=[new(quest.Quest,Stage.Ready)]},use) &&
            !FieldSafety.Allowed(site,use with {Id=383}),"item, recipient and objective");
        var agenda=new QuestAgenda();
        agenda.DelayGuarded(site,749);
        Check(!agenda.Leveling && agenda.Cooling(749,site.Time+10),"short hold for a blocked delivery");
        agenda.Observe(site with {Time=site.Time+46});
        Check(!agenda.Cooling(749,site.Time+46),"retry guarded delivery at the same level");
        var prey=new Actor(40,300,site.Pos with {X=site.Pos.X+20},Level:site.Level,Health:55,Experience:true);
        Check(site.ExperienceTarget(prey) && !site.ExperienceTarget(prey with {Elite=true}) &&
            !site.ExperienceTarget(prey with {Experience=false}),"experience hunting");
    }

    private static void Starter()
    {
        string file=Path.Combine(Paths.Root,"datasets","agent","field-20261219-103238.jsonl");
        if(!File.Exists(file)) return;
        var last=FieldReview.Lines(file).Select(FieldRow.Read).Last(r=>r.Mode=="f31");
        var player=new FieldPlayer(new FieldLearning(null,testing:true));
        var timer=System.Diagnostics.Stopwatch.StartNew();
        int tick=0;
        ActionPlan? action=null;
        QuestDecision? agenda=null;
        bool moved=SpinWait.SpinUntil(()=>
        {
            var frame=last.Frame with {Seq=++tick,Time=last.Frame.Time+timer.Elapsed.TotalSeconds,
                View=new(tick+1,30,10,0,0,0,0,0,0,false),Last=null};
            action=player.Step(frame);
            agenda=player.Describe(frame,action);
            return action.Op is Op.Stop or Op.Done or Op.Walk or Op.Cast;
        },TimeSpan.FromSeconds(6));
        Console.WriteLine($"Mulgore {agenda?.Quest} {action?.Op} {action?.Reason}");
        Check(moved && agenda?.Quest==747 && action?.Op is Op.Walk or Op.Cast,"level 1 recorded starter hunt");
    }

    private static void Crossings()
    {
        var start=new Point(-2218.5f,-22.2f,7);
        var town=new Point(-2341.4f,-445.449f,-6.4173f);
        var map=new Terrain(Paths.Maps,start,town);
        var cross=new Goal(Job.HandIn,1,town,0,"return",3);
        var route=new Pathfinder().Choose(start,[cross],[],[],water:true);
        Console.WriteLine($"Return route {route.Best?.Route.Yards}yd");
        var ramp=new Point(-2054.6f,-344.8f,-6.6f);
        var crest=new Point(-2053.7f,-351,-5.3f);
        var bend=new LocalSpace();
        bend.Start(map);
        var line=new Corridor(new(cross,new([ramp,crest],6.3,1,0,0,0),0),map);
        var frame=State(ramp) with {Zone=215,Motion=new(crest,null,"blocked",.8,null,[new(-2054.1f,-348.4f,-5.9f)],1)};
        var step=bend.Follow(frame,line).step;
        Check(step is {} p && p.Flat(ramp)>1 && p.Flat(ramp)<3.6f &&
            Passage.Clearance(p,ramp,crest)<.2,"shorten a blocked chord before leaving a narrow ramp");
        var feet=new Point(-2052.4893f,-358.84998f,-6.420806f);
        var top=new Point(-2052.0605f,-353.3667f,-5.251021f);
        var hit=new Point(-2052.3184f,-356.66278f,-5.9542f);
        var other=new Corridor(new(cross,new([feet,top],feet.Distance(top),1,0,0,0),0),map);
        bend.Start(map);
        var stopped=State(feet) with {Zone=215,Motion=new(top,null,"blocked",3,null,[hit],0)};
        var approach=bend.Follow(stopped,other).step;
        Check(approach is { } shortStep && shortStep.Flat(feet)>1.1f && shortStep.Flat(feet)<feet.Flat(hit) &&
            Passage.Clearance(shortStep,feet,top)<.25,"recorded 10391 · stay on the bridge");
        Check(route.Best is {} trip && trip.Route.Yards<540,"short river crossing to village");
        var back=new Pathfinder().Choose(town,[cross with {Target=start}],[],[],water:true);
        Check(back.Best is {} retreat && retreat.Route.Yards<540,"opposite bank has an exit in both directions");
        var cell=new byte[]{77,76,73,81,3,1,5,0,0,0,0,0,0,0,112,193};
        Check(Waterways.Sample(cell,5,6,-17)==-15 && Waterways.Sample(cell,5,6,-6)==null,
            "distinguish inland water from a bridge deck");
        foreach(byte danger in new byte[]{0,2,4,8,17})
        {
            cell[5]=danger;
            Check(Waterways.Sample(cell,5,6,-17)==null,"reject unknown, sea, lava, slime and dark water");
        }
        Check(Footing.Water(-16,-15,true,-15.1f) && !Footing.Water(-16,-15,false,-15) &&
            !Footing.Water(-16,-15,true,-8),"require a matching live liquid hit");
    }

    private static void LevelBoundary()
    {
        var at=new Point(-3048.77f,-525.15f,28.07f);
        var s=State(at,753) with {Level=1,Zone=215,Resources=[new(100,2907,at,true)]};
        var d=new Director(false){FieldQuests=true};
        Check(d.Step(s).Op!=Op.Gather,"incomplete frame opened an object");
        var live=s with {Seq=2,Time=1.1,Vitals=new(100,100,[],false,false,false,0,false)};
        var action=d.Step(live);
        Check(action is {Op:Op.Gather,Quest:753} && FieldSafety.Allowed(live,action),
            "level 1 safe object for level 3 quest");
        var rules=QuestEligibility.Load();
        var later=State(at,6504);
        Check(rules.RejectWork(later,6504)=="red" && rules.RejectWork(later with {Level=26},6504)==null,
            "level +4 eligible, +5 red");
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        MovementContinuity();
        Crossings();
        GuardedSource();
        MovingExit();
        CrowdedOpening();
        DepartureTests.Run();
        NearbyFinish();
        OpeningAlternatives();
        Starter();
        LevelBoundary();
        string file=Path.Combine(Paths.Root,"datasets","agent","field-20261218-214212.jsonl");
        if(File.Exists(file)) Replay(file);
        var s=State(new(2290,-2530,100),6441,25);
        Rank(CheckedProviders(s));
        Removed(s,6441);
        Removed(s,25);
        Console.WriteLine("F3.1 quest progress passed");
    }
}
