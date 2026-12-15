// Small local nearest-neighbour model. Its training rows are paired interventions,
// never actions to send to the game. Unknown opponents have no usable neighbours.
internal sealed record TacticExample(int Seed,TacticState State,double Gain,int HealthDelta,bool Safe);

internal sealed class TacticModel
{
    private readonly TacticExample[] samples;

    internal TacticModel(IEnumerable<TacticExample> data)
    {
        samples=data.ToArray();
        if(samples.Any(x=>!double.IsFinite(x.Gain)) || samples.DistinctBy(x=>x.Seed).Count()!=samples.Length)
            throw new InvalidDataException("Untrusted training sample");
    }

    internal static TacticExample? Learn(TacticResult control,TacticResult probe)
    {
        if(control.Seed!=probe.Seed || control.Level!=probe.Level || control.Arm!=TacticArm.Rules ||
            probe.Arm!=TacticArm.Probe || control.Hero==probe.Hero) throw new InvalidDataException("Training pair");
        var a=control.Choices.FirstOrDefault();
        var b=probe.Choices.FirstOrDefault();
        if(a==null && b==null) return null;
        if(a==null || b==null || a.Before!=b.Before || a.State!=b.State || a.Tick!=b.Tick || a.Changed ||
           !b.Changed || a.Spell!=a.State.Moon || b.Spell!=b.State.Wrath)
            throw new InvalidDataException("Unmatched decision");
        bool safe=a.Hit && b.Hit && a.Won && b.Won && !a.Extra && !b.Extra && b.Floor>=50 &&
            a.End>a.Tick && b.End>b.Tick;
        double gain=(a.End-b.End)*Campaign.Step+(a.ManaSpent-b.ManaSpent)*.05;
        return new(control.Seed,a.State,gain,b.Floor-a.Floor,safe);
    }

    private static bool Known(TacticState a,TacticState b)=>
        a.Entry==b.Entry && a.Level==b.Level && a.EnemyLevel==b.EnemyLevel &&
        a.Moon==b.Moon && a.Wrath==b.Wrath && a.Melee==b.Melee;

    internal string Decide(TacticState s)
    {
        var known=samples.Where(x=>Known(s,x.State)).ToArray();
        if(known.Length==0) return "unknown";
        var nearest=known.Select(x=>(x,d:Distance(s,x.State))).Where(k=>k.d<=2)
            .OrderBy(k=>k.d).ThenBy(k=>k.x.Seed).Take(5).Select(k=>k.x).ToArray();
        if(nearest.Length<3) return "support";
        if(nearest.Any(x=>!x.Safe || x.HealthDelta< -3) || nearest.Average(x=>x.HealthDelta)<0) return "risk";
        if(nearest.Count(x=>x.Gain>0)*3<nearest.Length*2 || nearest.Average(x=>x.Gain)<.5) return "weak";
        return "switch";
    }

    private static double Distance(TacticState a,TacticState b)=>
        Math.Abs(a.Hp-b.Hp)/15.0+Math.Abs(a.Mana-b.Mana)/20.0+
        Math.Abs(a.EnemyHp-b.EnemyHp)/15.0+Math.Abs(a.Distance-b.Distance)/10.0;
}
