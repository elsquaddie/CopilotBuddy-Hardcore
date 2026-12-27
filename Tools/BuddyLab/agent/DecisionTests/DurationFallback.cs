using System.Diagnostics;
using System.Text.Json;

internal sealed partial class DurationBench
{
    // Isolated copies of the artifact for fault injection. Never damage the saved weights.
    internal IEnumerable<(string Label,Func<DurationRow,double?> Predict)> Faults()
    {
        var spec=model??throw new InvalidDataException("missing lab model");
        var source=JsonSerializer.SerializeToUtf8Bytes(spec);
        var damaged=Restore(source[..^1],Digest(source),Revision);
        long clock=0;
        var slow=new DurationBench(spec,()=>clock+=Stopwatch.Frequency/100);
        var broken=new DurationBench(spec with {Fit=spec.Fit with {Intercept=double.NaN}});
        yield return ("disabled",new DurationBench().Predict);
        yield return ("corrupt",damaged.Predict);
        yield return ("timeout",slow.Predict);
        yield return ("not-finite",broken.Predict);
        yield return ("unknown",r=>Predict(r with {Input=r.Input with {Entry=999999}}));
        yield return ("no-mana",r=>Predict(r with {Input=r.Input with {Power=null}}));
        yield return ("other-form",r=>Predict(r with {Input=r.Input with {Form=1}}));
        yield return ("other-owner",r=>Predict(r with {ActorGroup="t002"}));
        yield return ("other-version",r=>Predict(r with {Version="trial-v2"}));
    }
}
internal static partial class DurationTrial
{
    internal static void Fallback()
    {
        Pilot.UseLocalIndex();
        var bench=DurationBench.LoadTrial();
        // Use the two pre-study fixtures and the measured case with the longer detour.
        // The latter is a regression control, not part of the training or tuning sample.
        foreach(int seed in new[]{808001,808002,808562})
        {
            var rule=Play(seed,Arm.Rules,null);
            Require(rule.Metrics is {Alternative:not null,Credited:1,Rewarded:true,LostBodies:0},
                "expected a paid and looted baseline "+seed);
            int comparisons=0;
            foreach(var (label,predict) in bench.Faults())
            {
                int calls=0;
                double? Inject(DurationRow row)
                {
                    calls++;
                    var value=predict(row);
                    Require(value==null,"did not abstain on "+label);
                    return value;
                }
                var run=Play(seed,Arm.Candidate,Inject);
                Require(calls==2 && !run.Metrics.Switch,"fault did not reach both candidates "+label);
                VerifyMirror(rule,run);
                comparisons++;
            }
            Require(comparisons==9,"missing fallback controls");
            Console.WriteLine($"M08 seed={seed} faults={comparisons} unchanged_ticks={comparisons*rule.Steps.Count} "+
                $"unchanged_issued={comparisons*rule.Metrics.Issued} xp={rule.Metrics.Xp} "+
                $"work={rule.Metrics.Credited} paid={rule.Metrics.Rewarded} loot={rule.Metrics.Looted}/{rule.Metrics.Bodies}");
        }
    }
}
