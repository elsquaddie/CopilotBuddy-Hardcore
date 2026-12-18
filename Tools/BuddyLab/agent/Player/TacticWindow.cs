internal sealed record TacticState(int Level,int Entry,int EnemyLevel,int Health,int Hp,int Mana,
    int EnemyHp,float Distance,int Moon,int Wrath,bool Melee);

internal sealed record TacticWindow(TacticState State,ActionPlan Other)
{
    // The original policy has already checked the forecast reserve for the more
    // expensive instant spell. Never widen it, initiate combat or change the target.
    internal static TacticWindow? Open(Snapshot s,ActionPlan rule)
    {
        if(rule is not {Op:Op.Cast,Id:>0,Point:null,Forecast:null} || rule.Id!=s.Target ||
           !AdvisorOptions.Trusted(s,false) || s.Hp<80 || s.Mana<=45 || s.Guarding || s.Returning ||
           s.Units.Where(u=>!u.Dead && u.Attacker).ToArray() is not [var foe] ||
           foe.Id!=rule.Id || foe.Entry<=0 || foe.Level<1 || foe.Level>s.Level || foe.Elite ||
           foe.Hp is <65 or >100 || foe.Health<=0 || foe.Dotted || !foe.Sight ||
           s.Units.Any(u=>!u.Dead && u.Id!=foe.Id && u.Hostile &&
               Math.Min(u.Pos.Flat(s.Pos),s.Ahead(u).Flat(s.Pos))<Passage.Buffer(u)+2)) return null;
        var v=s.Vitals!;
        var moon=v.Skills.FirstOrDefault(a=>a.Base==8921 && a.Ready && a.Rank==rule.Spell);
        var wrath=v.Skills.FirstOrDefault(a=>a.Base==5176 && a.Ready);
        var heal=v.Skills.FirstOrDefault(a=>a.Base==5185 && a.Ready);
        float d=s.Pos.Distance(foe.Pos);
        if(moon==null || wrath==null || heal==null || moon.CastMs!=0 || wrath.CastMs is <=0 or >2000 ||
           moon.Cost<=wrath.Cost || (long)moon.Cost+heal.Cost>v.Mana || !moon.InRange(d) || !wrath.InRange(d))
            return null;
        return new(new(s.Level,foe.Entry,foe.Level,foe.Health,s.Hp,s.Mana,foe.Hp,d,moon.Rank,wrath.Rank,foe.Melee),
            rule with {Spell=wrath.Rank,Reason="учебная тактика, гнев"});
    }
}
