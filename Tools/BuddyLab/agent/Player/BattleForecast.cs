// Estimates are deliberately one-sided. Good examples cannot lower the deterministic floor.
// Damage is measured in percentage points of the druid's health, mana in spellbook units.
internal static class BattleForecast
{
    private const double StrengthPerCast=.16;
    internal static double CastTime(Ability spell,double delay=.15)=>Math.Max(1.5,spell.CastMs/1000.0)+delay;

    // Ordering can distinguish an already wounded creature within the
    // normal two-cast safety floor. Admission still reserves both casts.
    internal static double ExpectedDuration(Snapshot s,Actor mob,Forecast forecast)
    {
        if(mob.Hp is <=0 or >=100 || mob.Health<=0 || forecast.Similar!=0 ||
            s.Vitals is not {MaxHealth:>0} v || mob.Health>v.MaxHealth*StrengthPerCast ||
            new CombatBook(s).Known(5176) is not {} wrath)
            return forecast.Seconds;
        return CastTime(wrath);
    }
    public static Forecast Estimate(Snapshot s, Actor u, CombatExperience memory,bool resourceGuard=false)
    {
        var book=new CombatBook(s);
        if(s.Vitals is not {} v || book.Known(5176) is not {Ready:true} wrath)
            return new(0,-1,0,0,1,0,0,u.Health);
        var match=Encounter.Start(s,u);
        var learned=memory.Predict(match);
        int heals=CombatBook.HealCost(v);
        int tougher=Math.Max(0,match.Difference);
        double swing=CastTime(wrath);
        int casts=Math.Max(2,(int)Math.Ceiling(match.Strength/StrengthPerCast));
        // The baseline DPS describes the baseline rotation. Field duration
        // includes healing, control and movement, whose damage was measured
        // in the same encounters. Compare whole-fight costs independently.
        double baseline=casts*swing;
        double duration=Math.Max(baseline,learned.Seconds);
        double exposed=Math.Max(1,baseline-Math.Min(3,match.Distance/8));
        int exposure=match.Neighbors;
        double danger=Math.Min(1,learned.Danger+.09*exposure+.08*tougher);
        double sustained=exposed*(3.1+tougher*.7)+7;
        int damage=Math.Max(memory.SoloDeficit(match),
            (int)Math.Ceiling(Math.Max(sustained,learned.Damage)+danger*22));
        int reserve=CombatBook.Reserve(v,match.Neighbors>1 || tougher>0 || danger>.3?2:1,true);
        // Field mana includes the heals already cast. Compare complete budgets,
        // retaining one additional emergency heal above the observed total.
        double offense=(double)casts*wrath.Cost+(book.Known(8921)?.Cost??0);
        int attack=(int)Math.Min(int.MaxValue,Math.Ceiling(Math.Max(offense,learned.Mana+heals-reserve)));
        return new(Math.Round(duration,1),damage,attack,reserve,Math.Round(danger,3),
            match.Neighbors,learned.Similar,u.Health);
    }

    internal static bool ExcessiveLoss(int hp,Forecast f)=>f.Excessive(hp);

    public static string? Refuse(Snapshot s,Actor u,Forecast f,bool resourceGuard=false)=>f.Refusal(s) switch
    {
        null=>null,
        PullAdmission.Mana=>"не хватит маны на бой и лечение",
        PullAdmission.Damage=>"прогноз потерь слишком высок",
        PullAdmission.Threat=>"слишком много соседей на время боя",
        PullAdmission.Supplies=>"питьё закончилось, выбираю лёгкую цель",
        _=>"неполный прогноз боя"
    };
}
