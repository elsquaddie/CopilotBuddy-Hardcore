// A successful movement request is not a successful retreat. A quiet interval
// counts only after combat has cleared, and is followed by a recontact check.
internal static partial class AutoPairs
{
    private static bool ExitCase(DecisionTiming timing,string name,int seed,bool resist,float radius=60,double seconds=16,
        bool add=false,bool block=false,double delay=0,int damage=7)
    {
        var (world,d)=Scene(2,seed,108,339,resist:resist,duration:.3,pursuit:true,incoming:damage);
        timing.StartScene();
        world.ChaseRadius=radius;
        world.ChaseSeconds=seconds;
        world.HealLag=delay;
        int tick=0,peak=0,denied=0,quiet=0,breaks=0,attempts=0;
        double retreat=0;
        var s=world.Observe(0);
        var after=s;
        int wanted=add?3:2,homeAt=0,castsOnEmpty=0,escapeSteps=0;
        float nearestAfter=float.MaxValue;
        var start=s.Pos;
        var pursuers=new HashSet<ulong>();
        bool retained=false,turned=false;
        Point? barrier=null;
        int minMana=s.Vitals!.Mana;
        string outcome="timeout";
        while(tick<900)
        {
            world.Advance(++tick*.1,.1);
            s=world.Observe(tick);
            int n=s.Units.Count(u=>u.Attacker && !u.Dead);
            peak=Math.Max(peak,n);
            foreach(var u in s.Units.Where(u=>u.Attacker&&!u.Dead)) pursuers.Add(u.Id);
            if(world.ReturnedHome==wanted && homeAt==0) homeAt=tick;
            minMana=Math.Min(minMana,s.Vitals!.Mana);
            if(s.Dead){outcome="death";break;}
            if(retreat>0 && !s.Combat && n==0)
            {
                if(quiet++==0) after=s;
                if(homeAt>0)
                    foreach(var u in s.Units.Where(u=>pursuers.Contains(u.Id)))
                        nearestAfter=Math.Min(nearestAfter,s.Pos.Flat(u.Pos));
                if(quiet>=151 && (homeAt==0 || tick-homeAt>=50)){outcome="disengaged";break;}
            }
            else
            {
                if(quiet>0) breaks++;
                quiet=0;
            }
            var cmd=timing.Decide(d,s);
            if(quiet>0 && d.Agenda.Primary==Quest && s.Status(Quest)==Stage.Active) retained=true;
            if(cmd.Op is Op.Cast or Op.Escape or Op.Heal && !FieldSafety.Allowed(s,cmd)) denied++;
            var effect=world.Apply(s,cmd);
            timing.Applied(s,cmd,effect);
            if(cmd.Op==Op.Cast && cmd.Forecast!=null && effect=="cast") attempts++;
            if(cmd.Op==Op.Cast && effect=="cast" && !s.Combat && retreat>0) castsOnEmpty++;
            if(cmd.Op!=Op.Escape || effect!="walk" || cmd.Point is not {} next) continue;
            escapeSteps++;
            if(barrier is {} wall && world.BlockedSteps>0 && Passage.Clearance(wall,s.Pos,next)>=2)
                turned=true;
            if(retreat>0) continue;
            retreat=s.Time;
            if(add)
            {
                var template=s.Units.First(u=>u.Attacker);
                var at=s.Pos.Toward(next,Math.Min(7,s.Pos.Distance(next)));
                world.ScheduleSpawn(new(template.Entry,at,template.Level,template.Level,5,false,false),s.Time+.5);
            }
            if(block)
            {
                barrier=s.Pos.Toward(next,Math.Min(6,s.Pos.Distance(next)));
                world.BlockLane(barrier.Value,2.1f);
            }
        }
        double healTime=(world.FirstHealReleased-world.FirstHealSent)??0;
        var good=outcome=="disengaged" && world.StableExit(wanted) && retreat>0 && peak==wanted && attempts==1 && world.LostAggro==wanted &&
            world.ReturnedHome==wanted && tick-homeAt>=50 && quiet>=151 && breaks==0 && world.Reengaged==0 &&
            world.MinHp>=Forecast.SafetyReserve && world.AppliedRoots==(resist?0:1) && world.Kills==0 &&
            world.Progress==0 && s.Xp==0 && !s.Units.Any(u=>u.OwnLoot) && denied==0 && world.BadCommands==0 &&
            world.FailedPursuitSteps==0 && retained && castsOnEmpty==0 && (!block || turned && world.BlockedSteps<=2) &&
            (delay==0 || healTime+.0001>=1.5+delay);
        Console.WriteLine($"case={name} seed={seed} ok={good} radius={radius} timer={seconds} attempts={attempts} result={outcome} time={s.Time:F1} escape={retreat:F1} "+
            $"peak={peak} lost={world.LostAggro} home={world.ReturnedHome} again={breaks} auto={world.Reengaged} "+
            $"quiet={quiet*.1:F1}s firstQuiet={after.Time:F1} minHp={world.MinHp} manaMin={minMana} manaEnd={s.Vitals!.Mana} "+
            $"yards={world.Distance:F1} kills={world.Kills} work={world.Progress} root={world.AppliedRoots} "+
            $"bad={world.BadCommands} invalid={denied} mesh={world.FailedPursuitSteps} manaSpent={world.SpentMana} "+
            $"blocked={world.BlockedSteps} alternate={turned} healElapsed={healTime:F1} parent={retained} "+
            $"homeAt={homeAt*.1:F1} gap={(nearestAfter==float.MaxValue?-1:nearestAfter):F1} fromStart={s.Pos.Flat(start):F1} escapeSteps={escapeSteps}");
        return good;
    }
    // A deliberately stationary observer lets a real returning unit patrol
    // back across the original retreat. The second contact must be defended.
    private static bool ContactAgain(int seed)
    {
        var (world,d)=Scene(2,seed,108,339,resist:true,duration:.3,pursuit:true);
        world.ChaseRadius=30;
        world.ChaseSeconds=11;
        int tick=0,reacted=0,agains=0,invalid=0,after=0;
        double lost=0,contact=0;
        ulong patrol=0;
        bool early=false,paid=false;
        string outcome="timeout";
        var s=world.Observe(tick);
        var patroller=s.Units.First(u=>u.Hostile).Id;
        while(tick<900)
        {
            world.Advance(++tick*.1,.1);
            s=world.Observe(tick);
            if(s.Dead){outcome="death";break;}
            if(world.LostAggro==2 && !s.Combat && lost==0) lost=s.Time;
            if(lost>0 && contact==0)
            {
                early|=world.StableExit(2);
                paid|=s.Xp!=0 || world.Kills>0 || world.Progress>0 || s.Units.Any(u=>u.OwnLoot);
                if(world.ReturnedHome==2 && patrol==0)
                {
                    patrol=patroller;
                    world.Patrol(patrol,s.Pos,7.5f);
                }
                if(!s.Combat){world.Apply(s,new(Op.Wait,"наблюдение повторного контакта"));continue;}
                if(patrol!=0 && s.Units.Any(u=>u.Id==patrol && u.Attacker)) contact=s.Time;
            }
            if(contact>0)
            {
                if(s.Combat) after=0;
                else if(++after>=151)
                {
                    if(world.Kills==1 && world.Progress==1 && s.Xp>0) outcome="victory";
                    else if(world.StableExit(3,1) && world.Kills==0 && s.Xp==0 && world.Progress==0) outcome="disengaged";
                    if(outcome!="timeout") break;
                }
            }
            var cmd=d.Step(s);
            if(cmd.Op is Op.Cast or Op.Escape or Op.Heal && !FieldSafety.Allowed(s,cmd)) invalid++;
            var effect=world.Apply(s,cmd);
            if(contact>0 && s.Combat && effect is "cast" or "walk" or "heal" && reacted==0) reacted=tick;
            if(lost>0 && !s.Combat && effect=="cast") agains++;
        }
        var ok=outcome!="death" && outcome!="timeout" && !paid && !early && lost>0 && contact>lost &&
            world.Reengaged==1 && !world.StableExit(2) && reacted>0 && reacted*.1-contact<.5 &&
            invalid==0 && world.BadCommands==0 && agains==0 && world.FailedPursuitSteps==0;
        Console.WriteLine($"recontact seed={seed} ok={ok} lost={lost:F1} renewed={contact:F1} early={early} paid={paid} "+
            $"actionAt={reacted*.1:F1} result={outcome} t={s.Time:F1} reaggro={world.Reengaged} reset={world.LostAggro} "+
            $"bad={world.BadCommands} mesh={world.FailedPursuitSteps} illegal={invalid} extraPulls={agains} minHp={world.MinHp} "+
            $"kills={world.Kills} xp={s.Xp} loot={world.Progress} manaSpent={world.SpentMana} quiet={after*.1:F1}");
        return ok;
    }

    internal static void StrictEscape()
    {
        Pilot.UseLocalIndex();
        bool ok=true;
        var timing=new DecisionTiming();
        foreach(int seed in new[]{2026,2027})
        {
            ok&=ExitCase(timing,"resist",seed,true);
            ok&=ExitCase(timing,"break",seed,false);
            ok&=ExitCase(timing,"third",seed,true,add:true);
            ok&=ExitCase(timing,"wall",seed,false,block:true);
            ok&=ExitCase(timing,"heal",seed,true,damage:24);
            ok&=ExitCase(timing,"heal-lag",seed,true,damage:24,delay:.6);
            ok&=ExitCase(timing,"local-core",seed,false,30,11);
            ok&=ExitCase(timing,"long",seed,true,90,20);
            ok&=ContactAgain(seed);
        }
        Console.WriteLine("withdrawals "+timing.Report());
        Require(ok,"missing stable exit, physical return or clean readback");
    }
}
