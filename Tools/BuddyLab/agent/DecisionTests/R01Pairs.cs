using System.Text.Json;

// Preserve the original diagnostic. The control world explicitly selects its
// social and outdoor conditions, independently of the observed melee profile.
internal static partial class AutoPairs
{
    private static Snapshot Indexed(Snapshot s)=>s with
    {
        Units=s.Units.Select(u=>u with {KnownMelee=Assistance.KnownMelee(u.Entry)}).ToArray()
    };

    private static bool Opens(TrialWorld world,Director d,bool indexed)
    {
        for(int tick=1;tick<=40;tick++)
        {
            world.Advance(.1*tick,.1);
            var s=world.Observe(tick);
            if(indexed) s=Indexed(s);
            var cmd=d.Step(s);
            var effect=world.Apply(s,cmd);
            Require(world.BadCommands==0,"unsafe dispatch during eligibility comparison");
            if(s.Combat || cmd.Op!=Op.Cast) continue;
            Require(effect=="cast" && cmd.Forecast?.Plan!=null && FieldSafety.Allowed(s,cmd),
                "unplanned or rejected pull "+effect);
            return true;
        }
        return false;
    }

    private static void CompareFixtures()
    {
        foreach(var (hp,rank,seed) in new[]{(76,0,2026),(108,339,2026),(108,1062,2027)})
        {
            var (world,d)=Scene(2,seed,hp,rank);
            var forced=Opens(world,d,false);
            (world,d)=Scene(2,seed,hp,rank);
            var loaded=Opens(world,d,true);
            Console.WriteLine($"2949+2950 seed={seed} hp={hp} rank={rank} t<=4s injected={forced} indexed={loaded}");
            Require(forced && !loaded,"unverified melee profiles accepted");
        }
    }

    private static void DatabasePair(Spawn[] map,bool enabled,bool crowded=false)
    {
        // Real templates, levels, HP, speed and assistance. The positive control
        // translates the two spawns to the same clear MMAP as the fixtures.
        // The crowded control retains the actual population and coordinates.
        var paths=new Pathfinder();
        var second=map.Single(m=>m.Entry==2162 && m.Pos.Flat(new(10099,1458,1276))<2);
        var first=map.Single(m=>m.Entry==2152 && m.Pos.Distance(second.Pos)<10);
        var floor=paths.Map(first.Pos,second.Pos);
        var origin=floor.Ground(new(10076.97f,1448.46f,1278.37f));
        if(!crowded)
        {
            floor=paths.Map(Start,Start);
            origin=floor.Ground(Start);
            Point Translate(Point p)=>floor.Ground(new(origin.X+p.X-10073,origin.Y+p.Y-1461,origin.Z));
            first=first with {Pos=Translate(first.Pos)};
            second=second with {Pos=Translate(second.Pos)};
        }
        Console.WriteLine($"translated={!crowded} start={origin} surface={floor.Straight(origin,first.Pos)}/{floor.Straight(origin,second.Pos)}");
        Spawn[] spawns=crowded?map.Where(m=>m.Entry>0 && m.Hostile(5) && !m.Optional && m.Pos.Flat(origin)<92).ToArray():[first,second];
        AreaIndex index=new(spawns);
        using var file=File.OpenRead(WorldCompiler.TrialFile);
        var tables=JsonSerializer.Deserialize<TrialTables>(file)!;
        TrialSpec setup=new("indexed",1,141,18,1,1,[487],[],[],1,1,Start:origin);
        var spec=CampaignStats.Profile(setup,18,[5178,5186,1062]);
        // TrialData spawns only entries enumerated by its inputs. Keep ambient
        // helpers in the physics, and restore the catalog's real Work below.
        using var objectives=File.OpenRead(AreaIndex.Objectives);
        var work=JsonSerializer.Deserialize<QuestPart[]>(objectives)!.Single(x=>x.Quest==487);
        var data=new TrialData(spec,tables,
            [work with {Creatures=spawns.Select(m=>m.Entry).Distinct().ToArray()}],index);
        var world=new TrialWorld(data,2026,paths){SocialAggro=true,Outdoors=true,IndexedProfiles=true};
        world.StartWith(487);
        var s=Indexed(world.Observe(0)) with {Work=[work]};
        var a=s.Units.Single(u=>u.Entry==2152 && u.Pos==first.Pos);
        var b=s.Units.Single(u=>u.Entry==2162);
        Require(a.KnownMelee && b.KnownMelee && Assistance.Radius(a,b)==10 &&
            s.Helpers(a).Contains(b) && s.Helpers(b).Contains(a),"invalid database pair");
        var d=enabled
            ?new Director(1,data.Contacts,index,new(),CombatExperience.Empty(),null){FieldQuests=true,EnablePairs=true}
            :new Director(1,data.Contacts,index,new(),CombatExperience.Empty(),null){FieldQuests=true};
        d.Agenda.Commit(s,487,"database admission");
        Require(SpinWait.SpinUntil(()=>{d.Warm(s);return d.Ground(s)!=null;},TimeSpan.FromSeconds(8)),"DB terrain");
        var shot=d.Step(s);
        var estimate=PairRisk.Estimate(s,a,b,s.Vitals!.Skills.Single(k=>k.Base==5176),CombatExperience.Empty());
        Console.WriteLine($"candidate={EncounterPlan.Candidate(s,a)}/{EncounterPlan.Candidate(s,b)} mana={s.Vitals.Mana} damage={estimate?.DamagePct} reserve={estimate?.Reserve} quest={s.Wants(487,2152)}");
        var effect=world.Apply(s,shot);
        Console.WriteLine($"DB map=1 spawns={spawns.Length} 2152+2162 hp={a.Health}+{b.Health} gap={a.Pos.Distance(b.Pos):F2}yd enabled={d.EnablePairs} action={shot.Op} {effect} {shot.Reason}");
        if(crowded)
            Require(s.Helpers(b).Count()>1 && shot.Forecast?.Plan==null && shot.Op!=Op.Cast,"unexpected approval near third actor");
        else if(enabled)
        {
            Require(shot.Forecast?.Plan?.Other==b.Id && shot.Id==a.Id && effect=="cast" &&
                FieldSafety.Allowed(s,shot),"eligible database pair not admitted");
            for(int i=1;i<=35;i++) world.Advance(i*.1,.1);
            Require(Indexed(world.Observe(35)).Units.Count(u=>u.Attacker)==2,"no social aggro");
            Console.WriteLine("Indexed isolated pair confirmed two attackers at 3.5s");
        }
        else Require(!d.EnablePairs && shot.Op!=Op.Cast && shot.Forecast?.Plan==null,"pair enabled by default");
    }

    private static void LeashControl()
    {
        // A positive control for the simulator's Challenge-only branch. No
        // intervention, no shots: both units walk away from their spawn point.
        TrialSpec spec=new("leash",1,215,8,200,210,[],[],[],34,7,Start:Start,
            Encounter:new([new(108,22,0,Leash:10),new(108,23,2,Leash:10)],0));
        var world=new TrialWorld(new TrialData(spec,new([],[],[],[]),[],new([])),2026,new());
        world.StartWith();
        world.Advance(.1,.1);
        Require(world.Observe(1).Units.Count(u=>u.Attacker)==2,"missing challenge");
        for(int i=2;i<=40;i++) world.Advance(.1*i,.1);
        var s=world.Observe(40);
        Require(world.CombatStats?.Evaded==2 && !s.Combat && world.Kills==0 &&
            !s.Units.Any(u=>u.Attacker || u.OwnLoot),"challenge did not reset");
        Console.WriteLine("Challenge control t=4s leash=10yd evaded=2 kills=0 combat=False");
    }

    internal static void Diagnose()
    {
        Pilot.UseLocalIndex();
        using var input=File.OpenRead(AreaIndex.PathFor(1));
        var map=JsonSerializer.Deserialize<Spawn[]>(input)!;
        var local=map.Where(m=>m.Entry>0 && m.Hostile(5) && !m.Optional && !m.Elite &&
            m.Low<=9 && m.Pos.Flat(Start)<600).ToArray();
        int[] ids=local.Select(m=>m.Entry).Distinct().Order().ToArray();
        Console.WriteLine($"map=1 radius=600yd hostile groups=5 low<=9 nonelite required known spawns={local.Count(m=>Assistance.KnownMelee(m.Entry))}/{local.Length} entries={ids.Count(Assistance.KnownMelee)}/{ids.Length} ids={string.Join(',',ids)}");
        Require(ids.Contains(2949) && ids.Contains(2950) && !Assistance.KnownMelee(2949) &&
            !Assistance.KnownMelee(2950),"negative control changed");
        CompareFixtures();
        Console.WriteLine("CONTROL: historical R01.1 pursuit with no leash. Not a readiness test.");
        FailedRoots(true,true);
        FailedRoots(false,true);
        LeashControl();
        DatabasePair(map,false);
        DatabasePair(map,true);
        DatabasePair(map,true,true);
        CloseRoots();
        Console.WriteLine("R01 diagnostics complete. Timeouts are unresolved. Live pairs remain disabled.");
    }
}
