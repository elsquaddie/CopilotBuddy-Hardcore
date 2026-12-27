// Observation.ReadSkills publishes one learned rank per family. Commands use
// the rank alone, so neither a duplicate rank nor a second price is actionable.
internal readonly record struct CombatBook(Snapshot Frame)
{
    internal static Ability? Learned(Vital v,int family)
    {
        Ability? found=null;
        foreach(var k in v.Skills)
        {
            if(k.Base!=family) continue;
            if(found!=null || !Valid(k)) return null;
            found=k;
        }
        if(found!=null)
            foreach(var k in v.Skills)
                if(k.Base!=family && k.Rank==found.Rank) return null;
        return found;
    }

    private static bool Valid(Ability k)
    {
        if(k.Rank<=0 || k.Cost<0 || k.CastMs<0 || !float.IsFinite(k.Range) || k.Range<0 ||
            k.CooldownMs<0 || k.CooldownAt is {} at && (!double.IsFinite(at) || at<0)) return false;
        return k.Base switch
        {
            5176 or 339=>k.CastMs>0 && k.Range>0,
            5185 or 8936=>k.CastMs>0,
            8921=>k.CastMs==0 && k.Range>0,
            774 or 1126 or 467=>k.CastMs==0,
            20549=>k.Rank==20549,
            _=>false
        };
    }

    // The bridge has mana and a travel-form cancel. It has no rage, energy,
    // combat shift or bear/cat attack contract. Old fixtures omit both form
    // fields. A known requirement always needs a matching observation.
    internal Ability? Known(int family)
    {
        if(Frame.Vitals is not {} v || Learned(v,family) is not {} k) return null;
        if(k.RequiredForm!=null && k.RequiredForm!=Frame.Form) return null;
        if(Frame.Form is not (null or 0) || Frame.Travel is {Form:true}) return null;
        return k;
    }

    internal bool Held(ulong id)=>Frame.Units.Any(u=>u.Id==id && u.Rooted && !u.Dead) &&
        FieldSafety.InGroupCombat(Frame);

    // Immobilization is a separation tactic only against a pursuer. An
    // explicitly indoor observation or a known immunity vetoes the attempt.
    internal bool RootTarget(Actor enemy)=>Frame.Travel?.Outdoors!=false &&
        enemy is {Attacker:true,Dead:false,Ranged:false,RootImmune:false,Dotted:false,
            Stunned:false,Rooted:false,Sight:true};

    // Preparing a stationary spell may first require stopping or waiting
    // for the GCD. This is never enough to dispatch the spell.
    internal Ability? Prepare(int family,int reserve=0)
    {
        if(Frame.Vitals is not {Silenced:false,Stunned:false} v || Known(family) is not {Ready:true} k ||
            reserve<0 || (long)k.Cost+reserve>v.Mana || !v.Gcd && DecisionV2.Cooling(k,Frame.Time)) return null;
        return k;
    }

    internal Ability? Ready(int family,int reserve=0)=>Prepare(family,reserve) is {} k &&
        DecisionV2.Unavailable(k,Frame.Vitals!,Frame)==null?k:null;

    internal static int HealCost(Vital v)=>Learned(v,5185)?.Cost??Learned(v,8936)?.Cost??0;
    internal static int Reserve(Vital v,int heals,bool mobile)
    {
        int hot=mobile && !v.Hot?Learned(v,774)?.Cost??0:0;
        return (int)Math.Min(int.MaxValue,(long)heals*HealCost(v)+hot);
    }
}
