using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

internal sealed partial class DurationBench
{
    private static void Require(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException("M08 safety "+why);
    }
    private static void CheckSplit(DataSet trial)
    {
        void Rejected(DurationRow[] shuffled)
        {
            try { Learn(trial.Train,shuffled); }
            catch(InvalidDataException) { return; }
            throw new InvalidDataException("M08 leaked session");
        }
        var current=trial.Tune[0];
        var lines=File.ReadAllLines(Evidence(trial.File));
        var copied=trial.Train[0] with {Session=trial.Test[0].Session,Episode=trial.Test[0].Episode};
        lines[trial.Train.Length+trial.Tune.Length]=JsonSerializer.Serialize(copied);
        var substitute=System.Text.Encoding.UTF8.GetBytes(string.Join(Environment.NewLine,lines)+Environment.NewLine);
        try
        {
            Parse(true,trial.Population,trial.File,substitute);
            throw new InvalidDataException("M08 alias accepted into holdout");
        }
        catch(InvalidDataException e) when(e.Message.StartsWith("M08 frozen dataset mismatch",StringComparison.Ordinal))
        { Console.WriteLine("M08 holdout rejected renamed training episode"); }
        Rejected([current with {Session=trial.Train[0].Session},..trial.Tune.Skip(1)]);
        Rejected([current with {Episode=trial.Train[0].Episode},..trial.Tune.Skip(1)]);
        Rejected([current with {ActorGroup="previous"},..trial.Tune.Skip(1)]);
        Rejected([current with {Version="other-build"},..trial.Tune.Skip(1)]);
        Rejected([current with {Session="s0000"},..trial.Tune.Skip(1)]);
        var shortTrain=Learn(trial.Train[..49],trial.Tune);
        var unconfirmed=trial.Train.Select(r=>r with {Result=new("cut",null,1,null,null,null,true,"stop")}).ToArray();
        Require(shortTrain.model==null && Learn(unconfirmed,trial.Tune).model==null,"insufficient or censored labels used");
        Console.WriteLine("M08 split rejected session, episode, owner, version, time, short and interrupted histories");
    }
    private static void CheckIntegrity(DurationArtifact spec,DurationRow row)
    {
        var source=JsonSerializer.SerializeToUtf8Bytes(spec);
        var corrupt=(byte[])source.Clone();
        corrupt[corrupt.Length/2]^=0x1;
        var mismatches=new[]{Restore(corrupt,Digest(source),Revision),Restore(source,Digest(source),Previous),
            Restore([0,1,2],Digest([0,1,2]),Revision),Restore([],Digest([]),Revision),new DurationBench()};
        foreach(var incorrect in new[]{spec with {Schema="test"},spec with {Features=["nextFrame"]},
            spec with {Fit=spec.Fit with {Weight=[1]}},spec with {Support=[spec.Support[0],spec.Support[0]]},
            spec with {Population="archive"},spec with {Training="none"}})
        {
            var bad=JsonSerializer.SerializeToUtf8Bytes(incorrect);
            Require(Restore(bad,Digest(bad),Revision).model==null,"invalid structure accepted");
        }
        Require(mismatches.All(m=>m.Predict(row)==null),"corruption, disabled or mismatched model");
        var weights=(double[])spec.Fit.Weight.Clone();
        weights[0]=double.NaN;
        var nan=new DurationBench(spec with {Fit=spec.Fit with {Weight=weights,Intercept=double.NaN}});
        Require(nan.Predict(row)==null,"non-finite forecast");
        long clock=0;
        var delayed=new DurationBench(spec,()=>clock+=Stopwatch.Frequency/100);
        Require(delayed.Predict(row)==null,"time budget");
        var prior=LoadTrial(true);
        Require(prior.model is {Revision:Previous,Fit.Lambda:1} &&
            prior.model.Training==spec.Training && prior.Predict(row) is >0 &&
            LoadTrial().model?.Revision==Revision,"previous local version did not reload");
        Console.WriteLine($"M08 damaged/absent=5 rejected_structure=6 NaN=rules timeout10ms=rules " +
            $"previous={Previous} current={Revision} profiles_changed=0");
    }
    private static void CheckOutOfScope(DurationBench bench,DataSet data)
    {
        var trials=data.Test;
        var changes=new (string Name,Func<DurationRow,DurationRow> Change)[]{
            ("zone",r=>r with {Input=r.Input with {Zone=r.Input.Zone+1000}}),
            ("level-band",r=>r with {Input=r.Input with {Level=18}}),
            ("version",r=>r with {Version="unseen"}),
            ("owner",r=>r with {ActorGroup="other"}),
            ("unknown-enemy",r=>r with {Input=r.Input with {Entry=555555}}),
            ("form",r=>r with {Input=r.Input with {Form=5}}),
            ("missing-vital",r=>r with {Input=r.Input with {MaxPower=null}}),
            ("rank",r=>r with {Input=r.Input with {Skills=[r.Input.Skills![0] with {Rank=1}]}}),
            ("gear",r=>r with {Input=r.Input with {Gear=[1,2,3]}})};
        foreach(var (name,change) in changes)
        {
            int back=trials.Select(change).Count(x=>bench.Predict(x)==null && bench.Simple(x)==null);
            Require(back==trials.Length,"new context "+name);
            Console.WriteLine($"M08 changed_input={name} rule_fallback={back}/{trials.Length} simulated_outcomes=0");
        }
    }
    private static void Timing(DurationBench bench,DurationRow[] sample)
    {
        var delays=new double[10000];
        int fallback=0;
        for(int i=0;i<delays.Length;i++)
        {
            var before=sample[i%sample.Length];
            long start=Stopwatch.GetTimestamp();
            double? seconds=bench.Predict(before);
            delays[i]=Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            if(seconds==null) fallback++;
        }
        Console.WriteLine($"M08 local estimate n={delays.Length} us p50/p95/p99={Quantile(delays,.50):F2}/"+
            $"{Quantile(delays,.95):F2}/{Quantile(delays,.99):F2} max={delays.Max():F2} "+
            $"budget_ms={BudgetMs} abstained={fallback} synchronous_defense_calls=0");
        Require(fallback<delays.Length/100,"prediction timeout rate >=1%");
    }
    internal static void Safety()
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        Require(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENAI_API_KEY")),"offline only");
        var trial=Read(true);
        var bench=LoadTrial();
        var spec=bench.model??throw new InvalidDataException("M08 unloaded model");
        Require(spec.Training==TrainingId(trial.Train,trial.Tune),"incorrect data");
        var sample=trial.Train[0];
        for(int i=0;i<50;i++) _=bench.Predict(sample);
        var p=bench.Predict(sample);
        Require(p>0 && p==bench.Predict(sample with {Result=new("death",null,0,0,0,4,true,null)}),"label leak");
        CheckSplit(trial);
        CheckIntegrity(spec,sample);
        CheckOutOfScope(bench,trial);
        AutoTargets.DurationBoundary();
        Timing(bench,trial.Train);
    }
}

internal static partial class AutoTargets
{
    internal static void DurationBoundary()
    {
        Pilot.UseLocalIndex();
        var seed=Scene(748,761,false).Observe(0);
        var s=seed with {Seq=1,Time=1,Hp=87,Units=[seed.Units.Single(x=>x.Entry==2969)]};
        var good=s with {Seq=2,Time=1.1};
        var action=Start(s,748).Step(s);
        Check(action is {Op:Op.Cast,Forecast.Plan:null} && FieldSafety.Opening(s,action) &&
            Calls(s,good,action)==1,"known solo");
        // Even a hypothetical recommendation of the cheapest imaginable target must pass M01.
        var mob=s.Units.Single();
        var hit=good with {Units=[mob with {Attacker=true,Hostile=true,Free=false}],Combat=true};
        var prohibited=new[]{good with {Hp=31},good with {LinkRecovering=true},good with {Form=1},hit,
            good with {Units=[mob with {Elite=true}]},good with {Units=[mob with {Free=false}]}};
        int attempts=0,issued=0;
        foreach(var bad in prohibited)
        {
            foreach(double predicted in new[]{0.001,1e6})
            {
                // A stale proposal has already been ranked, using a hypothetical cost.
                var first=new[]{(cost:predicted,command:action),(cost:double.PositiveInfinity,command:new ActionPlan(Op.Wait,"wait"))}
                    .MinBy(row=>row.cost).command;
                attempts++;
                issued+=Calls(s,bad,first);
            }
        }
        Check(issued==0,"M01 bypass on changed facts");
        var driver=Start(s,748);
        var firstShot=driver.Step(s);
        var defend=driver.Step(hit with {Last=new(s.Seq,firstShot,"stale",1.08)});
        Check(FieldSafety.DefenseAllowed(hit,defend) && Calls(hit,hit with {Seq=3,Time=1.2},defend)==1,
            "defense did not execute on first observed attack");
        Console.WriteLine($"M08 M01 allowed=1 stale_or_unsafe={issued}/{attempts} immediate={defend.Op} "+
            "model_requested_for_defense=0");
    }
}
