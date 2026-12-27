internal static partial class AutoPairs
{
    private const int Quest=748;
    private static readonly Point Start=new(-2598.6f,-711.51f,-6.49f);
    private static void Require(bool result,string message)
    {
        if(!result) throw new InvalidDataException(message);
    }

    // Side by side with the kit's resource site. Same faction (10 yards),
    // deterministic test health and loot, local MMAP, no injected combat flags.
    private static (TrialWorld world,Director director) Scene(int count,int seed,int health,int rootRank,
        bool enabled=true,bool resist=false,double duration=7,bool pursuit=true,int incoming=7)
    {
        Pathfinder paths=new();
        var terrain=paths.Map(Start,Start);
        var origin=terrain.Ground(Start);
        Point At(float x,float y=0)=>terrain.Ground(origin with {X=origin.X+x,Y=origin.Y+y});
        int[] entries=[2949,2950,2951,2952];
        List<Spawn> spawn=[new(2956,At(42),6,6,0,false,false)];
        for(int i=0;i<count;i++) spawn.Add(new(entries[i],At(24+i,i%2==0?1:-2),6,6,5,false,false));
        var index=new AreaIndex([..spawn]);
        List<Ability> skills=[new(5176,5177,10,1700,30),new(5185,5185,20,1500,40)];
        if(rootRank!=0) skills.Add(new(339,rootRank,12,1500,30));
        TrialSpec spec=new("pair",1,215,rootRank==1062?18:8,200,210,[Quest],[],[..skills],34,incoming,Start:origin);
        QuestPart[] goals=[new(Quest,123,0,count+1,spawn.Select(a=>a.Entry).ToArray(),[],[At(42)])];
        TrialTables tables=new(spawn.Select(p=>new TrialMob(p.Entry,1,p.Entry,1,7.5f,2)).ToArray(),
            [new(1,6,health)],spawn.Select(p=>new TrialDrop(p.Entry,123,100)).ToArray(),[]);
        var data=new TrialData(spec,tables,goals,index);
        var world=new TrialWorld(data,seed,paths){SocialAggro=true,Outdoors=true,SyntheticMelee=true,
            RootResisted=resist,RootSeconds=duration,Pursuit=pursuit};
        world.StartWith(Quest);
        var s=world.Observe(0);
        var d=new Director(1,data.Contacts,index,new(),CombatExperience.Empty(),null){FieldQuests=true,EnablePairs=enabled};
        d.Agenda.Commit(s,Quest,"проверка возврата");
        Require(SpinWait.SpinUntil(()=>{d.Warm(s);return d.Ground(s)!=null;},TimeSpan.FromSeconds(8)),"MMAP");
        Require(s.Neighbors(s.Units.Single(u=>u.Entry==2949))==count-1,"assistance fixture");
        return (world,d);
    }

    private static bool Play(int count,int health,int rootRank,int seed,bool enabled=true)
    {
        var (world,d)=Scene(count,seed,health,rootRank,enabled);
        int tick=0,first=0,opened=0,damage=0,minimumMana=int.MaxValue;
        EncounterPlan? plan=null;
        double separated=0;
        int walking=0,rest=0,idle=0,halt=0,interactions=0;
        List<double> timings=[];
        bool resumed=false;
        Snapshot s=world.Observe(0);
        string last="";
        while(!world.Dead && !resumed && tick<600)
        {
            var prev=s;
            world.Advance(++tick*.1,.1);
            s=world.Observe(tick);
            minimumMana=Math.Min(minimumMana,s.Vitals!.Mana);
            long from=System.Diagnostics.Stopwatch.GetTimestamp();
            var cmd=d.Step(s);
            timings.Add(System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalMilliseconds);
            var effect=world.Apply(s,cmd);
            if(s.Moving) walking++;
            if(s.Bag is {Eating:true} or {Drinking:true}) rest++;
            if(cmd.Op==Op.Wait && !s.Moving && !s.Casting && !s.Combat) idle++;
            if(cmd.Op==Op.Halt) halt++;
            if(effect=="interact") interactions++;
            if(effect=="cast" && opened==0 && !s.Combat)
            {
                opened=tick;
                plan=cmd.Forecast?.Plan;
            }
            if(world.Kills>0 && first==0) first=tick;
            if(plan!=null && s.Units.Any(u=>u.Id==plan.Other && u.Rooted && u.Pos.Flat(s.Pos)>=9 && u.Attacker))
            {
                var focus=s.Units.Single(u=>u.Id==plan.Focus);
                damage+=prev.Units.Single(u=>u.Id==focus.Id).Health-focus.Health;
                if(!focus.Dead)
                {
                    separated+=.1;
                    Require(cmd.Op is not (Op.Melee or Op.Cast) || cmd.Id==focus.Id,"broke roots by attacking helper");
                }
            }
            if(world.Progress==count && cmd.Quest==Quest && effect=="cast" &&
                s.Units.Any(u=>u.Entry==2956 && u.Id==cmd.Id)) resumed=true;
            string trace=$"{cmd.Op} {cmd.Id} {cmd.Spell} {cmd.Reason} {effect}";
            if(last!=trace && Environment.GetEnvironmentVariable("PAIR_TRACE")=="1")
                Console.WriteLine($"{s.Time:F1} {s.Hp}% {s.Vitals!.Mana} {trace}");
            last=trace;
            if(opened==0 && tick>=40) break;
        }
        timings.Sort();
        double P(double fraction)=>timings[(int)Math.Ceiling(fraction*timings.Count)-1];
        Console.WriteLine($"pair ticks={tick} moving={walking} rest={rest} idle={idle} halt={halt} attempts={interactions} p95={P(.95):F3} p99={P(.99):F3}ms");
        Console.WriteLine($"pair enabled={enabled} n={count} hp={health} root={rootRank} seed={seed} duration={tick*.1:F1} opened={opened*.1:F1} first={first*.1:F1} kills={world.Kills} loot={world.Progress} separated={separated:F1} damageInSplit={damage} low={world.MinHp} mana={s.Vitals!.Mana} minMana={minimumMana} hits={string.Join('/',world.HitsBy.Values)} dead={world.Dead} bad={world.BadCommands} resumed={resumed} last={last}");
        if(!enabled && count==2) return opened==0 && world.Kills==0;
        return opened>0 && first>0 && world.Kills==count && interactions==count && world.Progress==count && resumed &&
            (count==1 || plan?.RootRank==rootRank && world.HitsBy.Count==2 && minimumMana>=plan.Reserve) &&
            (rootRank==0 || separated>0 && damage>0 && world.AppliedRoots==1) &&
            world.MinHp>=Forecast.SafetyReserve && world.BadCommands==0;
    }

    internal static void PreparationLimit()
    {
        var (world,d)=Scene(2,2026,108,339);
        var s=world.Observe(1);
        var shot=d.Step(s);
        Require(shot.Forecast?.Plan?.RootRank==339,"expected prepared pair");
        var plan=shot.Forecast!.Plan!;
        var lower=s with {Units=s.Units.Select(u=>u.Id==plan.Other?u with {Level=u.Level-1}:u).ToArray()};
        bool accepted=FieldSafety.Opening(lower,shot);
        int retries=0;
        string[] drops=["target","face","held","stale"];
        for(int i=1;i<=4;i++)
        {
            var gap=new Receipt(s.Seq+i-1,shot,drops[i-1],s.Time+(i-1)*1.6+.05);
            shot=d.Step(s with {Seq=s.Seq+i,Time=s.Time+i*1.6,Last=gap});
            if(shot.Op==Op.Cast) retries++;
        }
        Console.WriteLine($"prepared pair other-level-changed={accepted} retries={retries} after=6.4s final={shot.Op}");
        Require(!accepted && retries==3 && shot.Op!=Op.Cast,"pair preparation restarted or changed helper");
    }
    private static void Dispatch()
    {
        var (world,d)=Scene(2,2026,108,339);
        var s=world.Observe(1);
        var shot=d.Step(s);
        Require(shot.Forecast?.Plan?.RootRank==339 && FieldSafety.Allowed(s,shot),"prepared pair");
        var a=s.Units.Single(u=>u.Id==shot.Id);
        var b=s.Units.Single(u=>u.Id==shot.Forecast!.Plan!.Other);
        var c=b with {Id=9901};
        var memory=CombatExperience.Empty();
        var wrath=s.Vitals!.Skills.Single(k=>k.Base==5176);
        Require(!s.CanEngage(a) && !s.CanEngage(a,true,true) &&
            !FieldSafety.Allowed(s,shot with {Forecast=shot.Forecast! with {Plan=null}}),"unprepared pair");
        Require(PairRisk.Estimate(s with {Vitals=s.Vitals with {Skills=s.Vitals.Skills.Where(k=>k.Base!=339).ToArray()}},
            a,b,wrath,memory)==null,"strong pair requires control");
        var crowded=s with {Units=[a,b,c,b with {Id=9902}]};
        Require(crowded.Neighbors(a)==3 && !crowded.CanEngage(a,true,true) &&
            BattleForecast.Estimate(crowded,a,memory)==BattleForecast.Estimate(crowded,a,memory,true) &&
            BattleForecast.Refuse(crowded,a,BattleForecast.Estimate(crowded,a,memory,true),true)!=null,
            "resource motivation capped risk");
        var far=c with {Pos=c.Pos with {Y=c.Pos.Y+40}};
        var patrol=s with {Units=[far,b,a]};
        Require(FieldSafety.Opening(patrol,shot),"passing patrol");
        var crossing=patrol with {ForecastPositions=new Dictionary<ulong,Point>{{far.Id,b.Pos}}};
        var roadEnd=a.Pos with {X=a.Pos.X+15};
        var body=new Actor(555,2956,roadEnd,Dead:true,OwnLoot:true);
        var road=s with {Units=[a with {Aggro=15},b,body]};
        var clear=shot with {Quest=0,RoadEnd=roadEnd,LootGuard=body.Id};
        Require(FieldSafety.Opening(road,clear) &&
            !FieldSafety.Opening(road with {Units=[a with {Aggro=15},b]},clear),"loot guard");
        Snapshot Changed(Ability spell)=>s with {Vitals=s.Vitals with
            {Skills=s.Vitals.Skills.Select(k=>k.Base==spell.Base?spell:k).ToArray()}};
        Require(!FieldSafety.Opening(Changed(wrath with {Cost=wrath.Cost+1}),shot) &&
            !FieldSafety.Opening(Changed(wrath with {CastMs=wrath.CastMs+500}),shot) &&
            !FieldSafety.Opening(Changed(s.Vitals.Skills.Single(k=>k.Base==339) with {Cost=25}),shot) &&
            !FieldSafety.Opening(Changed(s.Vitals.Skills.Single(k=>k.Base==5185) with {Cost=40}),shot),
            "changed combat budget");
        Require(!FieldSafety.Opening(s with {Units=[a,b with {Pos=b.Pos.Toward(s.Pos,4)}]},shot),
            "changed lead before root");
        Require(!FieldSafety.Opening(s with {ForecastPositions=new Dictionary<ulong,Point>
            {{a.Id,a.Pos.Toward(s.Pos,4)}}},shot),"predicted lead changed");
        foreach(var stale in new[]{crowded,crossing,s with {Time=s.Time+1},s with {Hp=s.Hp-1},
            s with {Units=[b,a with {Sight=false}]},s with {Vitals=s.Vitals with {Mana=30}},
            s with {Units=[a,c]},s with {LinkRecovering=true},s with {Units=[a,b,c]},
            s with {Units=[a,b with {Dotted=true}]},s with {Units=[a,b with {RootImmune=true}]},
            s with {Units=[a,b with {Ranged=true}]},s with {Units=[a with {KnownMelee=false},b]},
            s with {Travel=null},s with {Slots=1}})
            Require(!FieldSafety.Allowed(stale,shot),"unsafe dispatch "+stale.Seq);
        Require(!FieldSafety.Opening(s,shot with {Forecast=shot.Forecast! with {Exit=null}}),"no exit");
        var xp=s with {Work=[],Units=[a with {Experience=true},b]};
        Require(FieldSafety.Opening(xp,shot with {ExperiencePull=true,Quest=0}),"same geometry XP");
        var node=s with {Work=[new(Quest,123,0,1,[],[2910],[a.Pos])],Resources=[new(77,2910,a.Pos,false)],
            Units=[a with {Aggro=15},b]};
        Require(FieldSafety.Opening(node,shot with {GuardedSource=77}),"same geometry guard");
        var after=s with {Seq=2,Time=.3,Combat=true,Units=[a with {Attacker=true},b with {Attacker=true},c with {Attacker=true}]};
        var previous=after with {Seq=1,Time=.2,Units=after.Units[..2]};
        var old=new Answer(1,new ActionPlan(Op.Cast,"защита",Id:a.Id,Spell:wrath.Rank),0);
        Require(!ExecutionLane.Current(previous,after,old) &&
            !ExecutionLane.Current(previous,previous with {Seq=2,Time=.3,Hp=31},old) &&
            ExecutionLane.Current(previous,previous with {Seq=2,Time=.3},old),"outdated defense");
        // A switch in client selection for control cannot redirect damage.
        var attacked=previous with {Seq=2,Time=2,Target=b.Id,HitBy=b.Id,MobHitAt=1.9,
            Last=new(s.Seq,shot,"cast",s.Time)};
        var druid=new Druid();
        druid.Sent(s,attacked.Last!);
        Require(druid.Threat(attacked)?.Id==a.Id,"attacker stole pair focus");
        var patrolBlock=c with {Attacker=false,Pos=shot.Forecast!.Exit![0]};
        var obstructed=attacked with {Units=[..attacked.Units,patrolBlock]};
        var responseBlocked=d.Step(obstructed);
        Require(responseBlocked.Op is Op.Escape or Op.Heal or Op.Stomp &&
            responseBlocked.Point!=patrolBlock.Pos && FieldSafety.Allowed(obstructed,responseBlocked),
            "blocked withdrawal ignored "+responseBlocked.Reason);
        (_,d)=Scene(2,2026,108,339);
        d.Step(s);
        var response=d.Step(after);
        if(response.Op==Op.Focus)
        {
            Require(FieldSafety.Allowed(after,response),"defense focus");
            after=after with {Seq=3,Time=.5,Target=response.Id,Last=new(2,response,"focus",.3)};
            response=d.Step(after);
        }
        Require(response.Op is Op.Escape or Op.Heal or Op.Melee or Op.Cast or Op.Stomp &&
            response.Forecast==null && FieldSafety.Allowed(after,response),"no defense after contact "+response.Reason);
        Console.WriteLine("dispatch PASS · independent risk, four actors, patrol, role lock, fresh vetoes, defense");
    }

    private static void SplitBeforeContact()
    {
        var (world,d)=Scene(2,2026,108,0);
        var s=world.Observe(1);
        var a=s.Units[0];
        var b=s.Units[1] with {Pos=a.Pos with {Y=a.Pos.Y+9}};
        var moved=b.Pos with {Y=b.Pos.Y+9};
        s=s with {Units=[a,b],ForecastPositions=new Dictionary<ulong,Point>{{b.Id,moved}}};
        var first=d.Step(s);
        Require(first.Op==Op.Wait && first.Id==a.Id,"no wait for moving helper "+first.Reason);
        var unlinked=s with {Seq=2,Time=1.2,Units=[a,b with {Pos=moved}],ForecastPositions=null};
        var solo=d.Step(unlinked);
        Require(solo.Op==Op.Cast && solo.Forecast is {Plan:null,Neighbors:0} &&
            FieldSafety.Allowed(unlinked,solo),"patrol did not release solo shot "+solo.Reason);
        (_,d)=Scene(2,2026,108,0);
        d.Step(s);
        var expired=d.Step(s with {Seq=2,Time=2});
        Require(expired.Reason!=first.Reason && expired.Op!=Op.Cast,"unchanged patrol wait renewed");
        Console.WriteLine("pre-contact split PASS · wait, recheck, isolated cast");
    }

    private static void FailedRoots(bool resist,bool follow=false)
    {
        // --r01-pairs explicitly keeps the M00 no-leash negative control.
        // --m05-escape measures the same inputs with physical pursuit.
        var (world,d)=Scene(2,2026,108,339,resist:resist,duration:.3,pursuit:!follow);
        var homes=world.Observe(0).Units.ToDictionary(u=>u.Id,u=>u.Pos);
        int first=0,tick=0,quiet=0,attackers=0;
        float drift=0;
        string outcome="timeout";
        while(tick<(follow?600:90))
        {
            world.Advance(++tick*.1,.1);
            var s=world.Observe(tick);
            if(world.Dead) { outcome="death"; break; }
            if(world.Kills==2) { outcome="win"; break; }
            attackers=0;
            foreach(var u in s.Units.Where(u=>u.Attacker && !u.Dead))
            {
                attackers++;
                drift=Math.Max(drift,u.Pos.Flat(homes[u.Id]));
            }
            quiet=first>0 && !s.Combat && attackers==0?quiet+1:0;
            if(quiet>=10) { outcome="disengaged"; break; }
            var cmd=d.Step(s);
            var effect=world.Apply(s,cmd);
            if(first==0 && cmd.Op==Op.Escape && effect=="walk")
            {
                first=tick;
                if(!follow) { outcome="started"; break; }
            }
        }
        Console.WriteLine($"root failure resist={resist} applied={world.AppliedRoots} retreat={first*.1:F1}s minHp={world.MinHp} outcome={outcome} t={tick*.1:F1}s attackers={attackers} kills={world.Kills} maxHome={drift:F1}yd moved={world.Distance:F1}yd");
        Require(!world.Dead && world.AppliedRoots==(resist?0:1) && first is >0 and <=90,"no recovery from failed roots "+resist);
        if(follow && outcome=="timeout")
            Require(attackers>0 && drift>85,"unexplained pursuit timeout");
    }

    private static void CloseRoots()
    {
        TrialSpec spec=new("contact",1,215,8,200,210,[],[],
            [new(5176,5177,10,1700,30),new(5185,5185,20,1500,40),new(339,339,12,1500,30)],
            34,5,Start:Start,Encounter:new([new(75,3,0),new(80,3,1)],2));
        AreaIndex index=new([]);
        TrialWorld world=new(new TrialData(spec,new([],[],[],[]),[],index),2026,new());
        world.StartWith();
        var d=new Director(1,[],index,new(),CombatExperience.Empty(),null){FieldQuests=true};
        var initial=world.Observe(0);
        Require(SpinWait.SpinUntil(()=>{d.Warm(initial);return d.Ground(initial)!=null;},TimeSpan.FromSeconds(8)),"floor");
        bool started=false,actual=false,followed=false;
        for(int i=1;i<=100 && !followed;i++)
        {
            world.Advance(.1*i,.1);
            var s=world.Observe(i);
            var cmd=d.Step(s);
            var effect=world.Apply(s,cmd);
            if(cmd.Spell==339 && effect=="cast")
                started=world.AppliedRoots==0 && s.Units.Any(u=>u.Id==cmd.Id && u.Melee);
            actual|=world.Distance>3 && s.Units.Any(u=>u.Rooted && u.Pos.Flat(s.Pos)>=9);
            followed=actual && cmd.Spell==5177 && effect=="cast" && s.Units.Any(u=>u.Id==cmd.Id && !u.Rooted);
        }
        Console.WriteLine($"close start={started} split={actual} follow={followed} distance={world.Distance:F1}");
        Require(started && actual && followed,"close control did not separate");
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        bool baseline=Play(1,76,0,2026,false) & Play(2,76,0,2026,false) & Play(2,108,339,2026,false);
        bool solo=Play(1,76,0,2026);
        bool fast=Play(2,76,0,2026);
        bool roots=Play(2,108,339,2026);
        bool rank=Play(2,108,1062,2027);
        Require(baseline && solo && fast && roots && rank,"Missing kill, witnessed loot, separation or return");
        Dispatch();
        SplitBeforeContact();
        FailedRoots(true);
        FailedRoots(false);
        CloseRoots();
    }
}

