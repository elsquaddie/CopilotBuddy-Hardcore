// Identical seed, terrain and observation schedule on M02 and M03. Only real
// TrialWorld dispatches can change HP, quest counts, stacks and kill-derived XP.
internal static partial class AutoTargets
{
    private static bool StreamCase(int seconds,int seed,bool check)
    {
        const int quest=761,source=2969,prey=2958;
        var terrain=PathsForTrial.Map(Origin,Origin,1);
        var hero=terrain.Ground(Origin);
        var destination=terrain.Ground(hero with {X=hero.X+17});
        var xpSite=terrain.Ground(hero with {X=hero.X+11});
        var skills=new Ability[]{new(5176,5177,16,1500,30),new(5185,5185,25,1500,40)};
        // TrialData indexes spawns through its catalog. Keep the second job
        // unopened so its neutral is unambiguously an XP-only target.
        var spec=new TrialSpec("continuous-xp",1,215,10,200,550,[quest,748],[],skills,35,6,Start:hero);
        var tables=new TrialTables([new(source,1,1,1,4,2),new(prey,1,2,1,4,2)],
            [new(1,9,65)],[new(1,4769,100),new(2,102,100)],[]);
        var index=new AreaIndex([new(source,destination,9,9,0,false,false),new(prey,xpSite,9,9,0,false,false,2)]);
        var world=new TrialWorld(new TrialData(spec,tables,[new(quest,4769,0,8,[source],[],[destination]),
                new(748,0,0,9,[prey],[],[xpSite],true)],
            index),seed,PathsForTrial);
        world.StartWith(quest);
        var player=Start(world.Observe(0),quest);
        player.Prime(1,index);
        int opens=0,loots=0,halts=0,wait=0,moves=0,stale=0,observed=0;
        double? resumed=null;
        double time=0;
        int unitXp=CampaignExperience.KillXp(10,9);
        var trace=new List<string>();
        ulong last=0;
        string? lastOp=null;
        for(int tick=1;tick<=850 && !world.Dead;tick++)
        {
            time=tick*.1;
            world.Advance(time,.1);
            var live=world.Observe(tick);
            // The desired neutral becomes observable at a fixed time. No
            // outside damage, command receipt or future progress is injected.
            var s=live with {Xp=(uint)(world.Kills*unitXp),NextXp=7600,Units=live.Units
                .Where(u=>u.Entry!=source || time>=seconds)
                .Select(u=>u with {Experience=true,Beast=true}).ToArray()};
            var cmd=player.Step(s);
            var effect=world.Apply(s,cmd);
            if(effect=="loot") loots++;
            if(effect=="stale") stale++;
            if(cmd.Op==Op.Halt) halts++;
            if(cmd.Op==Op.Wait && !s.Casting && !s.Combat && !s.Moving) wait++;
            if(s.Moving) moves++;
            if(s.Units.Any(u=>u.Entry==prey && u.Free && !u.Dead && s.ExperienceTarget(u))) observed++;
            if(cmd is {Op:Op.Cast,Forecast:not null} && effect=="cast")
            {
                Check(FieldSafety.Allowed(s,cmd),"unsafe stream opener");
                if(cmd.Id!=last && cmd.ExperiencePull) opens++;
                if(cmd.Quest==quest && s.Wants(quest,s.Units.Single(u=>u.Id==cmd.Id).Entry)) resumed??=time;
                last=cmd.Id;
            }
            if(effect is "cast" or "loot" || lastOp!=cmd.Op.ToString() && trace.Count<9)
                trace.Add($"{time:F1}/{cmd.Op}/q{cmd.Quest}/{effect}/{cmd.Reason}");
            lastOp=cmd.Op.ToString();
            if(world.Progress>0 && effect=="loot") break;
        }
        var xp=world.Kills*unitXp;
        Console.WriteLine($"seed={seed} visibleAt={seconds} time={time:F1}s xp={xp} xpPerHour={xp*3600/time:F0} work={world.Progress} " +
            $"voluntary={opens} candidates={observed} return={resumed:F1} kills={world.Kills} loot={loots} " +
            $"hpMin={world.MinHp} yards={world.Distance:F1} move={moves*.1:F1}s idle={wait*.1:F1}s halt={halts} " +
            $"dead={world.Dead} bad={world.BadCommands} stale={stale}");
        Console.WriteLine(string.Join(" | ",trace.Take(20)));
        bool success=world.Progress>0 && resumed!=null && !world.Dead && world.BadCommands==0 &&
            opens is >0 and <=2 && loots>=2 && observed>=2;
        return !check || success;
    }
    internal static void ProgressStream(bool check=true)
    {
        Pilot.UseLocalIndex();
        bool ok=StreamCase(5,1201,check);
        ok&=StreamCase(9,1201,check);
        ok&=StreamCase(14,2027,check);
        ok&=StreamCase(43,1201,check);
        ok&=StreamCase(43,2027,check);
        Check(ok,"new discretionary openings continued or did not resume original objective");
    }
}
