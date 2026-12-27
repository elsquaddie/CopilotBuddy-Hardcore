// Explicit alternative to the historic instant-only TrialWorld fixture.
// Units are synthetic fractions of TrialSpec.Hit, not measured server damage.
internal sealed partial class TrialWorld
{
    internal bool PeriodicDamage {get;init;}
    internal int? TrialForm {get;set;}
    private readonly Dictionary<Unit,(double first,int tick)> moonfire=[];

    private void BeginMoonfire(Unit u)
    {
        Strike(u,Math.Max(1,Spec.Hit/2));
        if(u.State.Dead) return;
        u.State=u.State with {Dotted=true};
        moonfire[u]=(now,1);
    }

    private void TickMoonfire()
    {
        if(moonfire.Count==0) return;
        foreach(var (unit,effect) in moonfire.ToArray())
        {
            int tick=effect.tick;
            while(now+1e-8>=effect.first+tick*3 && tick<=4 &&
                unit.State is {Dead:false,Attacker:true,Dotted:true})
            {
                Strike(unit,Math.Max(1,Spec.Hit/4),direct:false);
                tick++;
            }
            if(tick<=4 && unit.State is {Dead:false,Attacker:true,Dotted:true})
                moonfire[unit]=(effect.first,tick);
            else
            {
                unit.State=unit.State with {Dotted=false};
                moonfire.Remove(unit);
            }
        }
    }
}
