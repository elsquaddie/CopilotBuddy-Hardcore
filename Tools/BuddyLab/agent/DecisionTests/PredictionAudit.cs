using System.Diagnostics;

// This mode only evaluates local decision functions. No host, live player,
// external advisor, account, writer of combat history or actual commands.
internal static partial class PredictionAudit
{
    private const int Quest=748;
    private static readonly Point Origin=new(-2310,-527,-8);

    internal static void Run()
    {
        System.Globalization.CultureInfo.CurrentCulture=System.Globalization.CultureInfo.InvariantCulture;
        Pilot.UseLocalIndex();
        var frame=Opening();
        History(frame);
        var current=DomainModels.Load(strict:true)??throw new InvalidDataException("Missing local policy");
        Require(current.Field.Field && current.Recovery.Recovery && !current.Combat.Combat && !current.Routes.Routes,
            "Unexpected model gates for this audit");
        Console.WriteLine($"M08 policy {current.Description}");
        Defense(Attacked(frame),current,Op.Cast,5177);
        Defense(Attacked(frame) with {Hp=45},current,Op.Heal,5185);
        Rollback(frame,current);
        var policy=new NeuralPolicy(current);
        FieldChoices(frame,policy);
        Recovery(frame,policy);
        Tactics(frame,policy);
    }

    private static Snapshot Opening()
    {
        var enemy=new Actor(1,2958,Origin with {X=Origin.X+22},6,Hostile:true,Health:60);
        var life=new Vital(150,150,[new(5176,5177,9,1700,30,RequiredForm:0),
            new(5185,5185,17,1500,40,RequiredForm:0)],false,false,false,0,false,MaxHealth:160);
        return new(1,1,Origin,Stage.Unknown,Stage.Unknown,[enemy],new(),Level:6,Vitals:life,
            Journal:[new(Quest,Stage.Active)],Work:[new(Quest,0,0,2,[enemy.Entry],[],[enemy.Pos],true)],
            Target:enemy.Id,Form:0);
    }

    private static Snapshot Attacked(Snapshot s)=>s with {Seq=2,Time=1.2,Combat=true,
        Units=[s.Units[0] with {Attacker=true}]};

    // A new director for each first contact. Construction is intentionally
    // outside the timer. Stop at the actual gate, without any execution lane.
    private static void Defense(Snapshot attack,DomainModels current,Op op,int spell)
    {
        ActionPlan? expected=null;
        foreach(bool enabled in new[]{false,true})
        {
            var neural=enabled?new NeuralPolicy(current):null;
            Director NewDirector()=>new(false,offline:true,rite:true,autonomous:true,experience:CombatExperience.Empty())
                {Neural=neural,FieldQuests=true};
            var director=NewDirector();
            void Verify(ActionPlan result)
            {
                expected??=result;
                Require(result.Op==op && result.Spell==spell && CommandMatch.Same(expected,result) &&
                    FieldSafety.DefenseAllowed(attack,result),$"Defense gate {op} got {result.Op}/{result.Spell}");
            }
            Time<ActionPlan>($"defend.{op}.{(enabled?"active":"off")}",()=>director.Defend(attack),
                ()=>director=NewDirector(),Verify);
            Require(director.Advisor==null && (neural?.Trace.Evaluations??0)==0,"Advisor in urgent path");
        }
        Console.WriteLine($"M08 defense gate={op}/{spell} same=True network_evaluations=0 advisor=absent");
    }

    private static void History(Snapshot s)
    {
        var mob=s.Units[0];
        var empty=CombatExperience.Empty();
        var prior=CombatExperience.Empty();
        var attack=Attacked(s);
        var next=s with {Seq=4,Time=4};
        var heal=attack with {Hp=45};
        prior.Observe(s with {CombatTotals=new()});
        prior.Observe(attack with {CombatTotals=new()});
        var finished=prior.Observe(s with {Seq=3,Time=2.5,Hp=1,CombatTotals=new(Damage:158,DamageEvents:1),
            Units=[mob with {Dead=true,OwnLoot=true,Health=0}]});
        Require(finished is {Won:true,Dangerous:true,CostReliable:true} && prior.Samples==1,"Unconfirmed synthetic encounter");
        var baseline=BattleForecast.Estimate(next,mob,empty);
        var learned=BattleForecast.Estimate(next,mob,prior);
        Require(baseline.Refusal(next)==null && learned.Refusal(next)==PullAdmission.Damage &&
            learned.Similar==1 && learned.Seconds>=baseline.Seconds,"Historical damage did not veto opening");
        Require(ShadowAdvice.Evaluate(next,empty) is {Kind:"cast",Spell:5177} &&
            ShadowAdvice.Evaluate(next,prior) is {Kind:"hold",Reason:"forecast_memory"},"Opening advice");
        Require(ShadowAdvice.Evaluate(heal,empty) is {Kind:"heal",Spell:5185} urgent &&
            ShadowAdvice.Evaluate(heal,prior)==urgent && prior.Samples==1,"Urgent heal or history changed");
        Console.WriteLine($"M08 synthetic history damage={baseline.DamagePct}->{learned.DamagePct} " +
            $"seconds={baseline.Seconds}->{learned.Seconds} advice=cast->hold heal=5185->5185");
        Time("forecast.empty",()=>BattleForecast.Estimate(next,mob,empty));
        Time("forecast.one",()=>BattleForecast.Estimate(next,mob,prior));
        Time("shadow.open",()=>ShadowAdvice.Evaluate(next,empty));
        Time("shadow.heal",()=>ShadowAdvice.Evaluate(heal,prior));
    }

    private static void Require(bool condition,string message)
    {
        if(!condition) throw new InvalidDataException("M08 prediction audit: "+message);
    }

    private static void Time<T>(string name,Func<T> operation,Action? before=null,Action<T>? verify=null)
    {
        var samples=new double[256];
        for(int i=-32;i<samples.Length;i++)
        {
            before?.Invoke();
            long start=Stopwatch.GetTimestamp();
            var result=operation();
            if(i>=0) samples[i]=Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            verify?.Invoke(result);
        }
        Array.Sort(samples);
        double P(double p)=>samples[(int)Math.Ceiling(samples.Length*p)-1];
        Console.WriteLine(FormattableString.Invariant(
            $"M08 {name} n={samples.Length} us p50/p95/p99={P(.5):F2}/{P(.95):F2}/{P(.99):F2}"));
    }
}
