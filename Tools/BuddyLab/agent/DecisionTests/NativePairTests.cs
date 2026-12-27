using System.Text.Json;

internal static partial class CombatProfileTests
{
    private const int HeroLevel=18;
    private const int Seed=2026;
    private const int Factions=5;
    private static readonly Point ClearFloor=new(-2598.6f,-711.51f,-6.49f);
    private static readonly Point OriginalStart=new(10076.97f,1448.46f,1278.37f);
    private sealed record Pair(int Map,Spawn First,Spawn Second,Spawn[] Population,QuestPart[] Work,int Zone)
    {
        internal int Quest=>Work[0].Quest;
        internal string Label=>$"{First.Entry}+{Second.Entry}";
        internal Point Mid=>First.Pos.Toward(Second.Pos,First.Pos.Distance(Second.Pos)/2);
    }
    private sealed record Scene(TrialWorld World,Director Planner,Terrain Ground,Pair Pair,Actor A,Actor B,Snapshot First);
    private static T Read<T>(string file)=>JsonSerializer.Deserialize<T>(File.ReadAllBytes(file))
        ??throw new InvalidDataException("Missing fixture "+Path.GetFileName(file));
    private static readonly Lazy<TrialTables> Tables=new(()=>Read<TrialTables>(WorldCompiler.TrialFile));
    private static readonly Lazy<QuestPart[]> Objectives=new(()=>Read<QuestPart[]>(AreaIndex.Objectives));
    private static Actor Creature(Spawn spawn,ulong id)=>new(id,spawn.Entry,spawn.Pos,spawn.High,
        Hostile:spawn.Hostile(Factions),Beast:Assistance.Beast(spawn.Entry),Elite:spawn.Elite);

    private static bool Linked(Spawn first,Spawn other)
    {
        var a=Creature(first,1);
        var b=Creature(other,2);
        float d=a.Pos.Distance(b.Pos);
        return d is >0 and <=10 && Assistance.Radius(a,b)==10 && Assistance.Radius(b,a)==10;
    }

    // Enumerate by location, not by a list of allowed species. The witness
    // below must also survive the planner and the dispatch check on every tick.
    private static IEnumerable<Pair> Survey(int map)=>SurveyAt(map,HeroLevel);
    private static IEnumerable<Pair> SurveyAt(int map,int hero)
    {
        var locations=Read<Spawn[]>(AreaIndex.PathFor(map));
        var book=QuestCatalog.For(map).Where(q=>q.Start!=null && q.End!=null && q.Level<=hero).ToLookup(q=>q.Quest);
        var work=Objectives.Value.Where(g=>book.Contains(g.Quest) && g.Need>0 && (g.BasicKill || g.Item>0)).ToArray();
        var mobs=Tables.Value.Mobs.ToDictionary(m=>m.Entry);
        var choices=locations.Where(m=>m.Entry>0 && m.Hostile(Factions) && !m.Optional && !m.Elite &&
            m.Low>0 && m.High<=hero+1 && Assistance.KnownMelee(m.Entry)).ToArray();
        int linked=0,unsure=0,other=0,eligible=0;
        for(int i=0;i<choices.Length;i++)
        for(int j=i+1;j<choices.Length;j++)
        {
            var a=choices[i];
            var b=choices[j];
            if(!Linked(a,b)) continue;
            linked++;
            var candidates=work.Where(g=>g.Creatures.Contains(a.Entry) || g.Creatures.Contains(b.Entry))
                .OrderByDescending(g=>g.BasicKill).ThenBy(g=>g.Quest).ToArray();
            if(candidates.Length==0) continue;
            var group=locations.Where(m=>m.Entry>0 && m.Hostile(Factions) &&
                Math.Min(m.Pos.Flat(a.Pos),m.Pos.Flat(b.Pos))<135).ToArray();
            if(group.Any(m=>m.Optional || !mobs.ContainsKey(m.Entry))) {unsure++;continue;}
            if(group.Except([a,b]).Any(m=>PossibleThird(a,m) || PossibleThird(b,m))) {other++;continue;}
            foreach(var quest in candidates.Select(g=>g.Quest).Distinct())
            {
                var goals=Objectives.Value.Where(g=>g.Quest==quest).ToArray();
                if(goals.Any(g=>!group.Any(s=>g.Creatures.Contains(s.Entry)) || g.Item>0 &&
                    group.Where(s=>g.Creatures.Contains(s.Entry)).Any(s=>!Tables.Value.Drops.Any(t=>
                        t.Loot==mobs[s.Entry].Loot && t.Item==g.Item && t.Chance is >0 and <=100)))) continue;
                eligible++;
                yield return new(map,a,b,group,goals,book[quest].First().Zone);
            }
        }
        Console.WriteLine($"survey map={map} melee={choices.Length} linked={linked} incomplete={unsure} " +
            $"third={other} pair-quests={eligible}");
    }
    private static bool PossibleThird(Spawn first,Spawn mob)
    {
        var radius=Assistance.Radius(Creature(first,1),Creature(mob,2));
        return radius==null?mob.Pos.Flat(first.Pos)<23:radius>0 && mob.Pos.Distance(first.Pos)<=radius+2;
    }

    private static Scene Start(Pair pair,Point start,bool enabled=true,int seed=Seed,int level=HeroLevel,int[]? learned=null)
    {
        Pathfinder paths=new();
        var ground=paths.Map(start,start,pair.Map);
        int[] quests=pair.Work.Select(w=>w.Quest).Distinct().ToArray();
        TrialSpec setup=new("profile",pair.Map,pair.Zone,level,1,1,quests,[],[],1,1,Start:start);
        var spec=CampaignStats.Profile(setup,level,learned??[5178,5186,1062]);
        var index=new AreaIndex(pair.Population);
        var data=new TrialData(spec,Tables.Value,pair.Work,index,ambient:pair.Population.Where(m=>m.Entry>0).ToArray());
        Check(data.Spawns.Length==pair.Population.Length && data.Spawns.All(pair.Population.Contains),"ambient spawns");
        var world=new TrialWorld(data,seed,paths,economy:true)
            {SocialAggro=true,Outdoors=true,IndexedProfiles=true,Pursuit=true,PeriodicDamage=true};
        world.StartWith(quests);
        var s=world.Observe(0);
        var a=s.Units.Single(u=>u.Entry==pair.First.Entry && u.Pos==pair.First.Pos);
        var b=s.Units.Single(u=>u.Entry==pair.Second.Entry && u.Pos==pair.Second.Pos);
        Check(a.KnownMelee && b.KnownMelee && s.Helpers(a).Contains(b) && s.Helpers(b).Contains(a),"indexed helpers");
        var d=enabled?new Director(pair.Map,data.Contacts,index,new(),CombatExperience.Empty(),null)
            {FieldQuests=true,EnablePairs=true}:new Director(pair.Map,data.Contacts,index,new(),CombatExperience.Empty(),null)
            {FieldQuests=true};
        Check(d.EnablePairs==enabled,"pair policy");
        d.Agenda.Commit(s,pair.Quest,"native admission");
        Check(SpinWait.SpinUntil(()=>{d.Warm(s);return d.Ground(s)!=null;},TimeSpan.FromSeconds(8)),"terrain");
        return new(world,d,ground,pair,a,b,s);
    }

    private static Point? GroundAt(Terrain ground,Point sample)
    {
        try {return ground.Ground(sample);}
        catch(InvalidDataException){return null;}
    }

    private static IEnumerable<Point> Approaches(Pair p,Terrain ground)
    {
        foreach(var spawn in new[]{p.First,p.Second})
            if(GroundAt(ground,spawn.Pos) is not {} onMap || onMap.Distance(spawn.Pos)>1.5f) return [];
        var threats=p.Population.Except([p.First,p.Second]).ToArray();
        List<(Point point,double clear)> safe=[];
        foreach(int r in Enumerable.Range(15,15))
        for(int i=0;i<120;i++)
        {
            float angle=i*MathF.PI/60;
            var sample=new Point(p.Mid.X+r*MathF.Cos(angle),p.Mid.Y+r*MathF.Sin(angle),p.Mid.Z);
            if(GroundAt(ground,sample) is not {} pos) continue;
            bool Clear(Spawn m)=>pos.Distance(m.Pos) is >=15 and <=29 && ground.Straight(pos,m.Pos) &&
                ground.Straight(m.Pos,pos);
            if(!Clear(p.First) || !Clear(p.Second)) continue;
            float nearest=threats.Select(t=>t.Pos.Flat(pos)).DefaultIfEmpty(135).Min();
            if(nearest>16) safe.Add((pos,Math.Min(38,nearest)+.2*r));
        }
        return safe.OrderByDescending(x=>x.clear).Select(x=>x.point);
    }

    // Search the actual exit planner before allocating a fresh world per
    // approach. Only the final replay at an untouched start counts as a win.
    private static IEnumerable<Point> WithExit(Pair p,Point[] positions,Scene? prepared=null)
    {
        if(positions.Length==0) yield break;
        var trial=prepared??Start(p,positions[0]);
        var route=new EscapeRoute();
        var strategy=new IntentPlanner(false,false,CombatExperience.Empty());
        var s=trial.First;
        int isolated=0,safe=0;
        foreach(var pos in positions)
        {
            var shot=s with {Pos=pos};
            if(shot.Neighbors(trial.A)!=1 || shot.Neighbors(trial.B)!=1 ||
                !EncounterPlan.Candidate(shot,trial.A) || !EncounterPlan.Candidate(shot,trial.B)) continue;
            isolated++;
            var a=trial.A;
            var b=trial.B;
            bool CanPlan(Actor focus,Actor other)
            {
                if(!shot.Wants(p.Quest,focus.Entry)) return false;
                var wrath=shot.Vitals!.Skills.Single(k=>k.Base==5176);
                var f=PairRisk.Estimate(shot,focus,other,wrath,CombatExperience.Empty());
                if(f?.Plan==null || f.Refusal(shot)!=null) return false;
                var exit=route.Prepare(shot,focus,strategy,true);
                if(exit==null) return false;
                var cmd=new ActionPlan(Op.Cast,"test",p.Quest,focus.Id,Spell:wrath.Rank)
                    {Forecast=f with {Exit=exit,Plan=f.Plan with {Separation=exit[0]}}};
                return FieldSafety.Opening(shot,cmd);
            }
            if(!CanPlan(a,b) && !CanPlan(b,a)) continue;
            safe++;
            yield return pos;
        }
        Console.WriteLine($"geometry {p.Label} isolated={isolated} admissible={safe}");
    }

    private static void Blocked(Pair p,WorldCompiler.PatrolEnvelope patrol)
    {
        var ground=new Pathfinder().Map(p.First.Pos,p.Second.Pos,p.Map);
        var start=ground.Ground(OriginalStart);
        var subset=p with {Population=p.Population.Where(m=>m.Pos.Flat(start)<92).ToArray()};
        var (world,d,mesh,_,a,b,s)=Start(subset,start);
        Check(subset.Population.Length==11 && (s.Neighbors(a)>1 || s.Neighbors(b)>1),"missing native hazards");
        var closest=s.Units.MinBy(u=>u.Pos.Distance(s.Pos))!;
        var route=new EscapeRoute();
        var strategy=new IntentPlanner(false,false,CombatExperience.Empty());
        var opening=route.OpeningStep(s,closest);
        var exit=route.Prepare(s,closest,strategy);
        var f=BattleForecast.Estimate(s,closest,CombatExperience.Empty());
        int walks=0,visible=0,steps=0,options=0;
        List<Point> nodes=[];
        foreach(var r in new[]{2,4,6,8,10,12})
        for(int i=0;i<48;i++)
        {
            float angle=i*MathF.PI/24;
            var sample=new Point(start.X+r*MathF.Cos(angle),start.Y+r*MathF.Sin(angle),start.Z);
            if(EscapeRoute.Walkable(mesh,start,sample) is not {} to) continue;
            walks++;
            var walk=new ActionPlan(Op.Walk,"test",p.Quest,closest.Id,to){HuntApproach=true};
            if(!FieldSafety.Allowed(s,walk)) continue;
            steps++;
            if(start.Distance(to)<3.75f) nodes.Add(to);
            var after=s with {Pos=to};
            var targets=after.Units.Where(u=>after.Wants(p.Quest,u.Entry) && after.CanEngage(u) &&
                to.Distance(u.Pos)<=after.OpeningRange && mesh.Straight(to,u.Pos)).ToArray();
            visible+=targets.Length;
            if(targets.Any(u=>route.Prepare(after,u,strategy)!=null)) options++;
        }
        Console.WriteLine($"blocked terrain={walks}/288 legal={steps} sight={visible} ready={options}");
        Console.WriteLine($"single entry={closest.Entry} dist={closest.Pos.Distance(s.Pos):F1} objective={s.Wants(p.Quest,closest.Entry)} " +
            $"straight={mesh.Straight(s.Pos,closest.Pos)} ready={s.CanEngage(closest)} position={s.CanPosition(closest)} " +
            $"helpers={s.Neighbors(closest)} gcd={s.Vitals!.Gcd} refusal={BattleForecast.Refuse(s,closest,f)} " +
            $"exit={exit?.Length??0} improve={opening}");
        if(opening is {} next)
        {
            var after=s with {Pos=next};
            var cmd=new ActionPlan(Op.Walk,"diagnose",p.Quest,closest.Id,next){HuntApproach=true};
            Console.WriteLine($"move approved={FieldSafety.Allowed(s,cmd)} " +
                $"straight={mesh.Straight(next,closest.Pos)} exit={route.Prepare(after,closest,strategy)?.Length??0}");
        }
        foreach(var u in s.Units.Where(u=>u.Pos.Flat(start)<36))
        {
            try
            {
                var path=mesh.Route(start,u.Pos,false,true);
                Console.WriteLine($"road to {u.Entry} gap={start.Distance(u.Pos):F1} path={path.Yards:F1} endpoint={path.Path[^1].Distance(u.Pos):F1}");
            }
            catch(InvalidDataException){Console.WriteLine($"unreachable {u.Entry} gap={start.Distance(u.Pos):F1}");}
        }
        int moves=0;
        double far=0;
        string last="";
        for(int i=0;i<40;i++)
        {
            var action=d.Step(s);
            var current=$"{action.Op} {action.Reason}";
            if(current!=last && i<90) Console.WriteLine($"blocked t={s.Time:F1} action={current} primary={d.Agenda.Primary}");
            last=current;
            Check(action.Forecast?.Plan==null,"opened a blocked pair");
            if(i==0)
            {
                Check(action.Op!=Op.Cast,"opened inside blocked approach");
                Console.WriteLine($"blocked group={subset.Population.Length} sight={mesh.Straight(s.Pos,a.Pos)}/{mesh.Straight(s.Pos,b.Pos)} " +
                    $"helpers={s.Neighbors(a)}+{s.Neighbors(b)} action={action.Op} {action.Reason}");
            }
            var effect=world.Apply(s,action);
            if(effect=="walk") moves++;
            if(effect=="cast" && !s.Combat)
                Check(action.Quest==p.Quest && action.Id!=a.Id && action.Id!=b.Id && FieldSafety.Allowed(s,action),
                    "unsafe replacement");
            world.Advance((i+1)*.1,.1);
            s=world.Observe(i+1);
            far=Math.Max(far,start.Distance(s.Pos));
            if(world.Progress>0 || world.Dead || action.Op==Op.Stop) break;
        }
        Console.WriteLine($"blocked seconds={s.Time:F1} walks={moves} distance={far:F1} progress={world.Progress} " +
            $"dead={world.Dead} bad={world.BadCommands} hpMin={world.MinHp} combat={s.Combat} last={last}");
        Check(world.Kills==0 && world.Progress==0 && world.BadCommands==0 && !world.Dead && !s.Combat,
            "unsafe pull on disconnected floor");
        BlockedAlternative(subset,start,nodes,patrol);
    }

    private static (Point At,Point End) WhenPatrolMoves(Scene scene,List<Point> nodes,Actor moving,float radius)
    {
        var s=scene.First;
        var mesh=scene.Ground;
        var travel=new Travel(true);
        List<(Point At,Point End,float Gap)> options=[];
        foreach(float fraction in new[]{.999f,.99f,.98f,.97f})
        for(int i=0;i<72;i++)
        {
            float angle=i*MathF.PI/36;
            var aim=moving.Pos with {X=moving.Pos.X+fraction*radius*MathF.Cos(angle),Y=moving.Pos.Y+fraction*radius*MathF.Sin(angle)};
            if(GroundAt(mesh,aim) is not {} end || moving.Pos.Flat(end)>radius || !mesh.Straight(moving.Pos,end)) continue;
            var next=s with {Units=s.Units.Select(u=>u.Id==moving.Id?u with {Pos=end}:u).ToArray()};
            if(Passage.Unsafe(next,next.Pos)) continue;
            foreach(var node in nodes)
            {
                var observed=s.Resources!.First() with {Pos=node,Reach=true};
                if(QuestRanking.CanGather(next,observed,travel) && !QuestRanking.CanGather(s,observed,travel))
                    options.Add((node,end,end.Flat(s.Pos)));
            }
        }
        Console.WriteLine($"patrol radius={radius} nodes={nodes.Count} clear combinations={options.Count}");
        var best=options.MaxBy(p=>p.Gap);
        Check(best.Gap>0,"no legitimate patrol opening");
        return (best.At,best.End);
    }

    private static void BlockedAlternative(Pair p,Point origin,List<Point> nodes,WorldCompiler.PatrolEnvelope patrol)
    {
        var part=Objectives.Value.Single(w=>w.Quest==489);
        var sources=Read<Spawn[]>(AreaIndex.PathFor(p.Map)).Where(m=>m.Entry<0 && !m.Optional &&
            part.Objects.Contains(-m.Entry) && m.Pos.Flat(origin)<92).ToArray();
        Check(sources.Length>0 && sources.All(m=>m.Pos.Distance(origin)>50),"missing original resources");
        var both=p with {Work=[..p.Work,part],Population=[..p.Population,..sources]};
        var scene=Start(both,origin);
        var (world,d,mesh,_,a,b,s)=scene;
        var closest=s.Units.MinBy(u=>u.Pos.Distance(s.Pos))!;
        Check(patrol is {Movement:1,Radius:>0},"no SQL wander envelope");
        var (at,end)=WhenPatrolMoves(scene,nodes,closest,patrol.Radius);
        Check(mesh.Straight(origin,at) && !Passage.Unsafe(s,at) && s.Neighbors(a)>1 && s.Neighbors(b)>1,
            "unverified alternate resource");
        // The new object is deliberately translated. Its first appearance is
        // a simulator event after the refusal, never a rewritten observation.
        const double appears=1.5;
        world.ScheduleSpawn(sources[0] with {Pos=at},appears);
        bool refused=false,opened=false,protectedNode=false;
        string first="";
        for(int tick=1;tick<=200;tick++)
        {
            world.Advance(tick*.1,.1);
            s=world.Observe(tick);
            if(tick==20) world.Patrol(closest.Id,end,1.25f);
            if(world.Progress>0) break;
            var action=d.Step(s);
            if(tick==1) first=action.Op+" "+action.Reason;
            if(tick==16)
            {
                var observed=s.Resources!.Single(r=>r.Reach && r.Pos.Distance(at)<.3f);
                protectedNode=!QuestRanking.CanGather(s,observed,new Travel(true)) && action.Op!=Op.Gather;
            }
            Check(action.Op!=Op.Cast && action.Forecast?.Plan==null,"premature pull while blocked");
            if(s.Time<appears) refused|=action.Op==Op.Wait && s.Wants(p.Quest,a.Entry);
            if(action.Op is Op.Gather or Op.TakeLoot)
            {
                var current=s.Units.Single(u=>u.Id==closest.Id);
                Console.WriteLine($"resource t={s.Time:F1} op={action.Op} originGap={current.Pos.Flat(s.Pos):F2} " +
                    $"nodeGap={current.Pos.Flat(at):F2} unsafe={Passage.Unsafe(s,s.Pos)} allowed={FieldSafety.Allowed(s,action)}");
                Check(FieldSafety.Allowed(s,action),"illegal resource command "+action.Op);
            }
            var result=world.Apply(s,action);
            if(result=="gather") opened=s.Time>=appears && action.Quest==part.Quest &&
                s.Resources!.Any(r=>r.Id==action.Id && r.Reach && r.Pos.Distance(at)<.3f &&
                    QuestRanking.CanGather(s,r,new Travel(true)));
        }
        Console.WriteLine($"blocked + translated resource q={part.Quest} first={first} withheld={refused} " +
            $"appeared={appears:F1} at={at} held={protectedNode} patrol={closest.Pos.Distance(end):F2} " +
            $"gathered={opened} work={world.Progress} received={world.Inventory?.Received} " +
            $"seconds={s.Time:F1} hpMin={world.MinHp} manaSpent={world.SpentMana} kills={world.Kills} bad={world.BadCommands}");
        Check(refused && protectedNode && opened && world.Progress==1 && world.Inventory?.Received==1 &&
            s.Work!.Single(w=>w.Quest==part.Quest).Current==1 && s.Work!.Single(w=>w.Quest==p.Quest).Current==0 &&
            !s.Combat && !world.Dead && world.BadCommands==0,"no useful objective after refusal");
    }

    // The original start may be on a disconnected MMAP island. Repeat with
    // the entire party still at home and a player on the adjacent usable floor.
    private static IEnumerable<Point> SoloPositions(Pair p,Terrain mesh)
    {
        var candidates=p.Population.Except([p.First,p.Second]).Where(m=>
            p.Work.Any(g=>g.Creatures.Contains(m.Entry)) && m.Pos.Flat(p.Mid)<90).ToArray();
        var route=new EscapeRoute();
        var strategy=new IntentPlanner(false,false,CombatExperience.Empty());
        var basis=Start(p,mesh.Ground(p.First.Pos));
        int usable=0;
        foreach(var target in candidates)
        foreach(int radius in new[]{26,23,20,28})
        for(int i=0;i<72;i++)
        {
            float angle=i*MathF.PI/36;
            Point sample=new(target.Pos.X+radius*MathF.Cos(angle),target.Pos.Y+radius*MathF.Sin(angle),target.Pos.Z);
            if(sample.Flat(p.Mid)>82 || GroundAt(mesh,sample) is not {} start || !mesh.Straight(start,target.Pos) ||
                !mesh.Straight(target.Pos,start)) continue;
            if(mesh.Straight(start,p.First.Pos) && mesh.Straight(start,p.Second.Pos)) continue;
            var s=basis.First with {Pos=start};
            var solo=s.Units.Single(u=>u.Entry==target.Entry && u.Pos==target.Pos);
            if(!s.CanEngage(solo) || s.Neighbors(solo)!=0 || route.Prepare(s,solo,strategy)==null) continue;
            usable++;
            yield return start;
        }
        Console.WriteLine($"nearby valid starts={usable}");
    }
    private static bool NextObjective(Pair pair,Point pos)
    {
        var locations=Read<Spawn[]>(AreaIndex.PathFor(pair.Map));
        var local=locations.Where(m=>m.Entry>0 && m.Hostile(Factions) && m.Pos.Flat(pos)<130).ToArray();
        var (world,d,mesh,_,a,b,s)=Start(pair with {Population=local},pos);
        int opened=0,peak=0;
        ulong focus=0;
        string first="";
        for(int tick=1;tick<=350 && !world.Dead;tick++)
        {
            world.Advance(tick*.1,.1);
            s=world.Observe(tick);
            peak=Math.Max(peak,s.Units.Count(u=>u.Attacker));
            if(world.Progress>0 && s.Last is {Effect:"loot"} && s.Units.All(u=>u.Id!=focus)) break;
            var cmd=d.Step(s);
            if(tick==1) first=cmd.Op+" "+cmd.Reason;
            if(cmd.Op==Op.Cast && !s.Combat)
            {
                var replacement=s.Units.Single(u=>u.Id==cmd.Id);
                Check(replacement.Id!=a.Id && replacement.Id!=b.Id && cmd.Forecast?.Plan==null &&
                    s.Wants(pair.Quest,replacement.Entry) && s.Neighbors(replacement)==0 &&
                    cmd.Quest==pair.Quest && FieldSafety.Allowed(s,cmd) && mesh.Straight(s.Pos,replacement.Pos),
                    "invalid alternative after blocked approach");
                focus=cmd.Id;
            }
            if(cmd.Op is Op.TakeLoot or Op.Interact) Check(FieldSafety.Allowed(s,cmd),"unsafe solo loot");
            if(world.Apply(s,cmd)=="cast" && !s.Combat) opened++;
            if(tick>=40 && opened==0) break;
        }
        Console.WriteLine($"alternative q={pair.Quest} position={pos} group={local.Length} first={first} opened={opened} " +
            $"peak={peak} work={world.Progress} kills={world.Kills} loot={s.Last?.Effect} hpMin={world.MinHp} " +
            $"manaSpent={world.SpentMana} stepsFailed={world.FailedPursuitSteps} seconds={s.Time:F1}");
        if(opened==0) return false;
        Check(opened==1 && peak==1 && world.Progress==1 && world.Kills==1 && !world.Dead && !s.Combat &&
            s.Last is {Effect:"loot",Command.Op:Op.TakeLoot} receipt && receipt.Command.Id==focus &&
            s.Units.All(u=>u.Id!=focus) && world.BadCommands==0 && world.FailedPursuitSteps==0,"replacement failed");
        return true;
    }

    private static Pair Translated(Pair p,out Point origin)
    {
        var mesh=new Pathfinder().Map(ClearFloor,ClearFloor,p.Map);
        Point center=origin=mesh.Ground(ClearFloor);
        Spawn Shift(Spawn s)=>s with {Pos=mesh.Ground(new(center.X+s.Pos.X-10073,center.Y+s.Pos.Y-1461,center.Z))};
        var a=Shift(p.First);
        var b=Shift(p.Second);
        return p with {First=a,Second=b,Population=[a,b]};
    }

    private static bool Fight(Scene scene,string kind)
    {
        var result=PlayPair(scene,kind);
        if(result==null) return false;
        Check(result.Value.Progress,"opened pair did not advance quest");
        return true;
    }

    // A random drop and kill XP are separate observed outcomes. The original
    // native acceptance always requires the drop when the objective is an item.
    private static (bool Progress,uint? Experience)? PlayPair(Scene scene,string kind,
        Action<Snapshot,ActionPlan>? inspectOpening=null,bool automatic=false)
    {
        var (world,d,ground,p,a,b,start)=scene;
        var s=start;
        HashSet<ulong> pending=[],looted=[];
        int peak=0,opened=0,minMana=start.Vitals!.Mana;
        int firstKill=0,reserve=0;
        bool both=false;
        string last="";
        for(int tick=1;tick<=600 && !world.Dead;tick++)
        {
            world.Advance(start.Time+tick*.1,.1);
            s=world.Observe(start.Seq+tick);
            foreach(var id in pending.Where(id=>s.Units.All(u=>u.Id!=id)).ToArray())
            {
                Check(s.Last is {Effect:"loot",Command.Op:Op.TakeLoot} receipt && receipt.Command.Id==id,
                    "missing loot receipt");
                pending.Remove(id);
                looted.Add(id);
            }
            minMana=Math.Min(minMana,s.Vitals!.Mana);
            var attackers=s.Units.Where(u=>u.Attacker && !u.Dead).ToArray();
            peak=Math.Max(peak,attackers.Length);
            both|=attackers.Any(u=>u.Id==a.Id) && attackers.Any(u=>u.Id==b.Id);
            if(world.Kills>0 && firstKill==0) firstKill=tick;
            if(looted.Count==2 && !s.Combat && attackers.Length==0) break;
            var cmd=d.Step(s);
            if(automatic && opened==0 && cmd.Op!=Op.Cast)
                Check(cmd.Op is Op.Heal or Op.Wait or Op.Halt && FieldSafety.Allowed(s,cmd),
                    "automatic preparation failed "+cmd.Op+" "+cmd.Reason);
            if(automatic && cmd.Op==Op.Drink)
                Check(world.Kills==2 && !s.Combat && Readiness.CanRefill(s) && FieldSafety.Allowed(s,cmd),
                    "premature or unsafe drink");
            if(!automatic && tick==1 && cmd.Forecast?.Plan==null)
            {
                var wrath=s.Vitals!.Skills.Single(k=>k.Base==5176);
                var estimate=PairRisk.Estimate(s,a,b,wrath,CombatExperience.Empty());
                Console.WriteLine($"{kind} q={p.Quest} {p.Label} origin={start.Pos} action={cmd.Op} why={cmd.Reason} " +
                    $"neighbors={s.Neighbors(a)}+{s.Neighbors(b)} candidates={EncounterPlan.Candidate(s,a)}+{EncounterPlan.Candidate(s,b)} " +
                    $"hp={a.Health}+{b.Health} mana={estimate?.Mana}/{estimate?.Reserve} damage={estimate?.DamagePct} " +
                    $"refusal={(estimate==null?"no plan":BattleForecast.Refuse(s,a,estimate))}");
                Check(cmd.Op!=Op.Cast && !s.Combat,"unplanned opening");
                return null;
            }
            if(!s.Combat && cmd.Op==Op.Cast)
            {
                Check(cmd.Forecast?.Plan is {} plan && plan.Focus==cmd.Id &&
                    (plan.Focus==a.Id && plan.Other==b.Id || plan.Focus==b.Id && plan.Other==a.Id) &&
                    cmd.Quest==p.Quest && FieldSafety.Allowed(s,cmd),"unplanned or unsafe shot");
                reserve=cmd.Forecast!.Plan!.Reserve;
                inspectOpening?.Invoke(s,cmd);
            }
            if(cmd.Op==Op.Cast && s.Units.FirstOrDefault(u=>u.Id==cmd.Id) is {} target)
                Check(ground.Straight(s.Pos,target.Pos),"cast across blocked surface");
            if(cmd.Op is Op.TakeLoot or Op.Interact)
                Check(FieldSafety.Allowed(s,cmd),"unsafe body interaction");
            var effect=world.Apply(s,cmd);
            if(effect=="cast" && !s.Combat) opened++;
            if(effect=="loot")
            {
                Check((cmd.Id==a.Id || cmd.Id==b.Id) && s.Units.Any(u=>u.Id==cmd.Id && u.Dead && u.OwnLoot),
                    "unowned body");
                pending.Add(cmd.Id);
            }
            string now=$"{cmd.Op} {effect} {cmd.Reason}";
            if(now!=last && Environment.GetEnvironmentVariable("PROFILE_TRACE")=="1")
                Console.WriteLine($"t={s.Time:F1} hp={s.Hp} mana={s.Vitals.Mana} attackers={attackers.Length} {now}");
            last=now;
        }
        bool progress=world.Progress>0 &&
            s.Work!.Any(w=>w.Quest==p.Quest && w.Current>0 && (w.Item==0 || w.Current==world.Inventory?.Received));
        bool safe=opened==1 && both && peak==2 && world.Kills==2 &&
            reserve>0 && minMana>=reserve &&
            looted.SetEquals([a.Id,b.Id]) && !world.Dead && !s.Combat && world.MinHp>=Forecast.SafetyReserve &&
            world.BadCommands==0 && world.LostAggro==0 && world.FailedPursuitSteps==0;
        bool win=safe && progress;
        Console.WriteLine($"{kind} map={p.Map} q={p.Quest} {p.Label} lvl={a.Level}+{b.Level} hp={a.Health}+{b.Health} "+
            $"origin={start.Pos} group={p.Population.Length} seen={start.Units.Length} opened={opened} peak={peak} "+
            $"first={firstKill*.1:F1}s kills={world.Kills} loot={looted.Count} progress={world.Progress} received={world.Inventory?.Received} xp={s.Xp} "+
            $"seconds={s.Time:F1} hpMin={world.MinHp} mana={start.Vitals.Mana}/{minMana}/{s.Vitals!.Mana} spent={world.SpentMana} reserve={reserve} "+
            $"evaded={world.LostAggro} blocked={world.FailedPursuitSteps} bad={world.BadCommands} dead={world.Dead} win={win} last={last}");
        Check(safe,"opened pair did not complete safely");
        Check(progress || world.Progress==0 && world.Inventory?.Received==0 &&
            s.Work!.Any(w=>w.Quest==p.Quest && w.Item>0 && w.Current==0),"inconsistent quest receipt");
        return (progress,s.Xp-start.Xp);
    }

    private static void DefaultPolicy(Pair p,Point pos)
    {
        var (world,d,_,_,a,b,s)=Start(p,pos,enabled:false);
        for(int tick=1;tick<=40;tick++)
        {
            world.Advance(tick*.1,.1);
            s=world.Observe(tick);
            var cmd=d.Step(s);
            Check(cmd.Forecast?.Plan==null && !(cmd.Op==Op.Cast && !s.Combat && (cmd.Id==a.Id || cmd.Id==b.Id)),
                "voluntary pair enabled by default");
            world.Apply(s,cmd);
        }
        Check(!d.EnablePairs && !world.Dead && world.BadCommands==0 && !s.Combat && world.Kills==0,
            "unsafe default policy");
        Console.WriteLine($"default {p.Label} enabled={d.EnablePairs} opened=0 seconds=4 kills={world.Kills} bad={world.BadCommands}");
    }

    private static bool VerifiedNeighborhood(Pair pair,
        Dictionary<(int Map,int Entry,Point Position),WorldCompiler.PatrolEnvelope> patrols)
    {
        WorldCompiler.PatrolEnvelope Envelope(Spawn m)=>patrols.GetValueOrDefault((pair.Map,m.Entry,m.Pos),new(-1,0));
        if(pair.Population.Any(m=>Envelope(m).Movement is not (0 or 1))) return false;
        if(Envelope(pair.First).Movement!=0 || Envelope(pair.Second).Movement!=0) return false;
        var others=pair.Population.Except([pair.First,pair.Second]).ToArray();
        bool CouldJoin(Spawn a,Spawn other)
        {
            var radius=Assistance.Radius(Creature(a,1),Creature(other,2));
            return radius!=0 && a.Pos.Distance(other.Pos)-Envelope(other).Radius<=(radius??23)+2;
        }
        int close=others.Count(m=>CouldJoin(pair.First,m) || CouldJoin(pair.Second,m));
        Console.WriteLine($"native patrols moving={others.Count(m=>Envelope(m).Movement==1)} " +
            $"stationary={pair.Population.Count(m=>Envelope(m).Movement==0)} potential-third={close}");
        return close==0;
    }

    internal static bool NativeReady()
    {
        ReadProfiles();
        var eligible=new[]{1,0,530,571}.SelectMany(Survey).ToArray();
        var original=eligible.Single(p=>p.Quest==487 && p.Label=="2152+2162");
        var patrols=WorldCompiler.Patrols(eligible.SelectMany(p=>p.Population.Select(m=>(p.Map,m))));
        var closest=original.Population.MinBy(m=>m.Pos.Distance(OriginalStart));
        Blocked(original,patrols[(original.Map,closest.Entry,closest.Pos)]);
        var nativeMap=new Pathfinder().Map(original.First.Pos,original.Second.Pos,original.Map);
        var solo=SoloPositions(original,nativeMap).Take(5).Any(pos=>NextObjective(original,pos));
        Console.WriteLine($"nearby next objective={solo}");
        Check(solo,"no useful solo alternative");
        var relocated=Translated(original,out var origin);
        DefaultPolicy(relocated,origin);
        Check(Fight(Start(relocated,origin),"translated"),"translated did not open");
        int wins=0;
        foreach(var pair in eligible)
        {
            var mesh=new Pathfinder().Map(pair.First.Pos,pair.Second.Pos,pair.Map);
            var positions=Approaches(pair,mesh).ToArray();
            Console.WriteLine($"candidate map={pair.Map} pair={pair.Label} q={pair.Quest} a={pair.First.Pos} b={pair.Second.Pos} " +
                $"floorA={GroundAt(mesh,pair.First.Pos)} floorB={GroundAt(mesh,pair.Second.Pos)} " +
                $"nearby={pair.Population.Length} positions={positions.Length}");
            if(positions.Length==0 || !VerifiedNeighborhood(pair,patrols)) continue;
            foreach(var pos in WithExit(pair,positions))
            {
                if(!Fight(Start(pair,pos),"native")) continue;
                DefaultPolicy(pair,pos);
                wins++;
                break;
            }
        }
        Console.WriteLine($"native wins={wins} eligible={eligible.Length}");
        return wins>0;
    }
}
