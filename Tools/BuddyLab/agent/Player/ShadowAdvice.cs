// A comparison of spell choices on one observation. It does not plan a route,
// authorize a pull, persist history or return a command or actor identifier.
internal sealed record ShadowAdvice(string Kind,int Spell,string Reason)
{
    private static ShadowAdvice Skip(string reason)=>new("skip",0,reason);

    internal static ShadowAdvice Evaluate(Snapshot s)=>Evaluate(s,CombatExperience.Empty());

    // Only completed earlier encounters from the caller's session may inform a pull.
    // The caller owns chronology and resets. Evaluation never teaches the model.
    internal static ShadowAdvice Evaluate(Snapshot s,CombatExperience memory)
    {
        if(!Complete(s)) return Skip("missing");
        if(s.Dead || s.Blocked || s.Casting || s.Moving || s.Ui.Pane!=Pane.None ||
            s.Vitals is not {Stunned:false,Silenced:false,Gcd:false,CastingId:0}) return Skip("busy");
        var druid=new Druid();
        var threat=druid.Threat(s);
        if(threat!=null) return Defense(s,druid,threat);
        if(s.Combat) return Skip("unseen");
        var target=s.Units.FirstOrDefault(u=>u.Id==s.Target);
        if(target is not {Dead:false,Sight:true} || !(target.Hostile || target.Free) || !Known(target))
            return Skip("target");
        if(!s.CanEngage(target) || s.MissingBuff || s.SpareMeal) return new("hold",0,"entry_gate");
        if(s.Pos.Distance(target.Pos)>s.OpeningRange) return Skip("range");
        var estimate=BattleForecast.Estimate(s,target,memory);
        string reason=estimate.Similar>0?"forecast_memory":"forecast";
        if(BattleForecast.Refuse(s,target,estimate)!=null) return new("hold",0,reason);
        return Describe(s,druid.Fight(s,target,false),reason);
    }

    private static bool Known(Actor u)=>u.Level is >0 and <=255 && u.Entry>0 && u.Health>0 && u.Hp is >0 and <=100;

    private static bool Complete(Snapshot s)
    {
        if(s.Seq<=0 || !double.IsFinite(s.Time) || s.Time<0 || s.Level is <1 or >80 ||
            s.Hp is <1 or >100 || s.Mana is <0 or >100 || s.Slots<0 ||
            s.Work==null || s.Ui==null || s.Units==null ||
            s.Vitals is not {MaxHealth:>0,Max:>0,Mana:>=0,Skills:{Length:>0}} v || v.Mana>v.Max)
            return false;
        if(s.Units.Any(u=>u==null || u.Id==0 || !float.IsFinite(u.Pos.Distance(s.Pos)) ||
            !float.IsFinite(s.Ahead(u).Distance(s.Pos)) || !float.IsFinite(u.Aggro)) ||
            s.Units.DistinctBy(u=>u.Id).Count()!=s.Units.Length) return false;
        var book=v.Skills;
        return book.All(k=>k!=null && k.Base>0 && k.Rank>0 && k.Cost>=0 && k.CastMs>=0 &&
            float.IsFinite(k.Range) && k.Range>=0 && k.CooldownMs is not <0 &&
            (k.CooldownAt is not double t || t>=0 && t<=s.Time)) &&
            book.Any(k=>k.Base==5176) && book.DistinctBy(k=>k.Rank).Count()==book.Length &&
            book.DistinctBy(k=>k.Base).Count()==book.Length;
    }

    private static ShadowAdvice Defense(Snapshot s,Druid druid,Actor threat)
    {
        if(!Known(threat)) return Skip("target");
        var action=druid.Finish(s,threat) ?? druid.CoverHeal(s,threat) ??
            druid.Recover(s,true) ?? druid.Fight(s,threat,true);
        return Describe(s,action,"defense");
    }

    private static ShadowAdvice Describe(Snapshot s,ActionPlan action,string reason)
    {
        if(action.Op is Op.Cast or Op.Melee && action.Id!=s.Target) return Skip("other_target");
        if(action.Op==Op.Melee) return new("melee",0,reason);
        if(action.Op is not (Op.Cast or Op.Heal or Op.Stomp)) return Skip("wait");
        var v=s.Vitals!;
        var skill=v.Skills.FirstOrDefault(k=>k.Rank==action.Spell);
        if(skill==null) return Skip("missing");
        if(DecisionV2.Unavailable(skill,v,s) is { } unavailable) return Skip(unavailable);
        return new(action.Op==Op.Heal?"heal":"cast",skill.Rank,reason);
    }
}
