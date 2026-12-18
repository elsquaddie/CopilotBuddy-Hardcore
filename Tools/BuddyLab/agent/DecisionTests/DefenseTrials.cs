using System.Text.Json;

// Paired sensitivity analysis, never a reconstruction of unobserved attackers.
internal static class DefenseTrials
{
    private sealed record Arm(string Name,int Heal,bool Bind=false,bool Leave=false,bool Fallback=false);
    private sealed record Outcome(string End,int Low,int Kills,int Evaded,int Roots,int Heals,
        int Webs,int Shots,int HeldShots,int Stomps,bool Interrupted,double Distance,int Ticks);

    private static Outcome Play(AreaIndex index,Pathfinder paths,TrialSpec spec,Arm arm,int seed)
    {
        var world=new TrialWorld(new TrialData(spec,new([],[],[],[]),[],index),seed,paths);
        int tick=0;
        while(tick<1200 && !world.Won && !world.Dead)
        {
            world.Advance(++tick*.1,.1);
            if(!world.Dead && !world.Won) world.Defend(arm.Heal,arm.Bind,arm.Leave,arm.Fallback);
        }
        var stats=world.CombatStats!;
        var result=world.Dead?"death":!world.Won?"timeout":stats.Evaded>0?"escape":"win";
        if(world.Kills+stats.Evaded>spec.Encounter!.Enemies.Length ||
            world.Won && world.Kills+stats.Evaded!=spec.Encounter.Enemies.Length ||
            stats.Evaded>0 && world.Distance<20 || world.BadCommands!=0)
            throw new InvalidDataException("Unconfirmed end or invalid intervention");
        return new(result,world.MinHp,world.Kills,stats.Evaded,stats.Roots,stats.Heals,
            world.Snares,world.Shots,world.HeldShots,world.Stomps,stats.Interrupted,world.Distance,tick);
    }

    private static void CheckSnare(AreaIndex index,Pathfinder paths,TrialSpec spec,int seed)
    {
        // No reserve for a shape change. Movement resumes only after expiry.
        var dry=spec with {InitialMana=0};
        var world=new TrialWorld(new TrialData(dry,new([],[],[],[]),[],index),seed,paths);
        double? stuck=null;
        bool moved=false;
        for(int tick=1;tick<100 && !world.Dead && !world.Won;tick++)
        {
            world.Advance(tick*.1,.1);
            var frame=world.Observe(tick);
            if(frame.Vitals!.Rooted)
            {
                stuck??=world.Distance;
                if(world.Distance!=stuck || frame.Moving) throw new InvalidDataException("Walked through web");
            }
            else if(stuck.HasValue && world.Distance>stuck) moved=true;
            world.Defend(70,false,true);
        }
        if(!moved || stuck==null) throw new InvalidDataException("Missing web and release");
    }

    public static void Run()
    {
        var index=AreaIndex.Load(1);
        var paths=new Pathfinder();
        var tables=JsonSerializer.Deserialize<TrialTables>(File.ReadAllBytes(WorldCompiler.TrialFile))!;
        Arm[] arms=[new("heal40",40),new("heal52",52),new("heal70",70),
            new("focus70",70,true),new("fallback70",70,true,false,true),new("leave",70,false,true),new("bindLeave",70,true,true)];
        foreach(bool ranged in new[]{true,false})
        {
            List<(int seed,Arm arm,Outcome run)> logs=[];
            for(int i=0;i<96;i++)
            {
                int seed=210000+i;
                var rand=new Random(seed);
                AttackerSpec Enemy(int entry,int level,int x,int y)
                {
                    var type=tables.Mobs.Single(m=>m.Entry==entry);
                    int health=(int)Math.Ceiling(tables.Stats.Single(s=>s.Level==level && s.Class==type.Class).Health*type.Health);
                    return new(health,x+rand.Next(-2,3),y+rand.Next(-2,3),level-25,
                        Speed:type.Speed,Leash:55,Swing:type.Swing,Entry:entry);
                }
                AttackerSpec[] group=[Enemy(3809,22,20,5),Enemy(3819,21,8,-3),
                    ranged?Enemy(3926,24,16,-7):Enemy(3819,21,16,-7)];
                var environment=new DefenseConditions((i%3) switch {0=>.85,1=>1.1,_=>1.4},
                    i/3%2==0?.2:.6,i/6%2==0?7:15);
                var encounter=new TrialEncounter(group,0,InterruptHeal:i/12%2!=0,Defense:environment);
                var spec=new TrialSpec("defense",1,331,25,843,904,[],[],[],i/48==0?82:108,CampaignStats.Damage(0,25),
                    Start:new(3178,-535,146),InitialMana:i/24%2==0?100:55,Encounter:encounter);
                if(i==0 && ranged)
                {
                    // When all distant targets shoot, an immobilised archer
                    // still attacks. A root is not a silence.
                    var archers=encounter with {Enemies=[group[1] with {X=4},group[2]]};
                    var held=Play(index,paths,spec with {Encounter=archers},arms.Single(a=>a.Name=="focus70"),seed);
                    if(held.Roots!=1 || held.HeldShots==0) throw new InvalidDataException("Root silenced the archer");
                    CheckSnare(index,paths,spec,seed);
                }
                foreach(var arm in arms)
                {
                    var run=Play(index,paths,spec,arm,seed);
                    if(i==0 && run!=Play(index,paths,spec,arm,seed)) throw new InvalidDataException("Unstable defense");
                    if(run.Roots>(arm.Bind?1:0) || run.Heals>0 && arm.Leave || run.Webs==0 ||
                        run.Interrupted && !encounter.InterruptHeal || run.Shots>0 && !ranged)
                        throw new InvalidDataException("Invalid combat trace");
                    logs.Add((seed,arm,run));
                }
            }
            if(!logs.Any(l=>l.run is {Interrupted:true,Heals:>0}) || !logs.Any(l=>l.run.Stomps>0) ||
                !logs.Any(l=>l.run is {Roots:1,End:"win"}) || !logs.Any(l=>l.run.End=="escape") ||
                !logs.Any(l=>l.run.End=="death") || ranged && !logs.Any(l=>l.run.Shots>0))
                throw new InvalidDataException("Defense matrix coverage");
            foreach(var group in logs.GroupBy(l=>l.arm.Name))
            {
                var runs=group.Select(l=>l.run).ToArray();
                int Count(string name)=>runs.Count(l=>l.End==name);
                var paired=group.Join(logs.Where(l=>l.arm.Name=="heal52"),l=>l.seed,l=>l.seed,
                    (a,b)=>(a.run.End,b.run.End)).ToArray();
                Console.WriteLine(JsonSerializer.Serialize(new {ranged,arm=group.Key,n=runs.Length,
                    win=Count("win"),escape=Count("escape"),death=Count("death"),timeout=Count("timeout"),
                    rescued=paired.Count(p=>p.Item2=="death" && p.Item1 is "win" or "escape"),
                    lost=paired.Count(p=>p.Item1=="death" && p.Item2 is "win" or "escape"),
                    low=runs.Select(l=>l.Low).Order().ElementAt(runs.Length/2),
                    roots=runs.Sum(l=>l.Roots),heals=runs.Sum(l=>l.Heals),interrupts=runs.Count(l=>l.Interrupted),
                    stomps=runs.Sum(l=>l.Stomps),shots=runs.Sum(l=>l.Shots),webs=runs.Sum(l=>l.Webs)}));
            }
        }
    }
}
