internal static class LootTrial
{
    internal static void Run()
    {
        Pilot.UseLocalIndex();
        bool first=Play(70,1201),second=Play(46,2026);
        if(!first || !second) throw new InvalidDataException("Clearance did not result in receipt and continuation");
    }
    static bool Play(int yards,int seed)
    {
        var paths=new Pathfinder();
        var home=new Point(-2598.6f,-711.51f,-6.49f);
        var mesh=paths.Map(home,home);
        Point At(int x)=>mesh.Ground(home with {X=home.X+x});
        var spec=new TrialSpec("clearance",1,215,6,220,340,[748,761],[],
            [new(5176,5177,12,1500,30),new(5185,5185,20,1500,40)],36,6,Start:At(0));
        Spawn[] spawns=[new(2956,At(yards),5,5,0,false,false),new(2969,At(26),5,5,5,false,false),
            new(2958,At(yards+15),5,5,0,false,false)];
        var index=new AreaIndex(spawns);
        var data=new TrialData(spec,new(spawns.Select(u=>new TrialMob(u.Entry,1,u.Entry,1,5,2)).ToArray(),
            [new(1,5,65)],[new(2956,101,100),new(2958,101,100),new(2969,102,100)],[]),
            [new(748,101,0,3,[2956,2958],[],[At(yards+15)]),new(761,102,0,3,[2969],[],[At(26)])],index);
        var world=new TrialWorld(data,seed,paths);
        world.StartWith(748,761);
        world.StartWithBody(2956);
        var d=new Director(1,data.Contacts,index,new(),CombatExperience.Empty(),null){FieldQuests=true};
        var s=world.Observe(0);
        d.Agenda.Commit(s,748,"исходная задача");
        if(!SpinWait.SpinUntil(()=>{d.Warm(s);return d.Ground(s)!=null;},TimeSpan.FromSeconds(8))) throw new InvalidDataException("Terrain");
        var original=s.Units.Single(u=>u.OwnLoot);
        bool cleared=false,resumed=false,returned=false;
        int takes=0,attempts=0,tick=0;
        string last="";
        int walk=0,rest=0,idle=0;
        List<double> times=[];
        while(tick<450 && !resumed && !world.Dead)
        {
            world.Advance(++tick*.1,.1);
            s=world.Observe(tick);
            long start=System.Diagnostics.Stopwatch.GetTimestamp();
            var a=d.Step(s);
            times.Add(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            var effect=world.Apply(s,a);
            if(s.Moving) walk++;else if(s.Bag!.Drinking || s.Bag.Eating) rest++;
            else if(!s.Combat && !s.Casting && a.Op==Op.Wait) idle++;
            string row=$"{a.Op} {a.Id} {effect} {a.Reason}";
            if(last!=row && (tick<4 || effect is "cast" or "interact" or "loot" || Environment.GetEnvironmentVariable("LOOT_TRACE")=="1"))
                Console.WriteLine($"{s.Time:F1} {row} A={d.Agenda.Primary} progress={world.Progress}");
            last=row;
            if(effect=="cast" && !s.Combat && s.Units.Any(u=>u.Entry==2969 && u.Id==a.Id)) cleared=true;
            if(effect=="interact") attempts++;
            if(effect=="loot") {takes++;returned|=a.Id==original.Id && cleared && world.Progress==2;}
            if(effect=="cast" && a.Quest==748 && d.Agenda.Primary==748 && world.Progress==2) resumed=true;
        }
        times.Sort();
        Console.WriteLine($"seed={seed} range={yards} seconds={s.Time:F1} cleared={cleared} returned={returned} resumed={resumed} attempts={attempts} taken={takes} kills={world.Kills} progress={world.Progress} yd={world.Distance:F1} minHP={world.MinHp} mana={s.Vitals!.Mana} dead={world.Dead} denied={world.Denied} walk={walk}/{tick} rest={rest}/{tick} idle={idle}/{tick} p95={times[(tick-1)*95/100]:F3} p99={times[(tick-1)*99/100]:F3} last={last}");
        return returned && resumed && takes==2 && world.Kills==1 && !world.Dead && world.BadCommands==0;
    }
}
