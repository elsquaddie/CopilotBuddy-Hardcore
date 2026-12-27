// Estimates are deliberately one-sided. Good examples cannot lower the deterministic floor.
// Damage is measured in percentage points of the druid's health, mana in spellbook units.
internal static class BattleForecast
{
    public static Forecast Estimate(Snapshot s, Actor u, CombatExperience memory,bool resourceGuard=false)
    {
        var v=s.Vitals!;
        var match=Encounter.Start(s,u);
        var learned=memory.Predict(match);
        var wrath=v.Skills.First(k=>k.Base==5176);
        int Cost(int id)=>v.Skills.FirstOrDefault(k=>k.Base==id)?.Cost??0;
        int heals=Cost(5185),hot=Cost(774);
        int tougher=Math.Max(0,match.Difference);
        double swing=Math.Max(1.5,wrath.CastMs/1000.0+.15);
        int casts=Math.Max(2,(int)Math.Ceiling(match.Strength/.16));
        // The baseline DPS describes the baseline rotation. Field duration
        // includes healing, control and movement, whose damage was measured
        // in the same encounters. Compare whole-fight costs independently.
        double baseline=casts*swing;
        double duration=Math.Max(baseline,learned.Seconds);
        double exposed=Math.Max(1,baseline-Math.Min(3,match.Distance/8));
        int exposure=resourceGuard?Math.Min(1,match.Neighbors):match.Neighbors;
        double danger=Math.Min(1,learned.Danger+.09*exposure+.08*tougher);
        double sustained=exposed*(3.1+tougher*.7)+7;
        int damage=Math.Max(memory.SoloDeficit(match),
            (int)Math.Ceiling(Math.Max(sustained,learned.Damage)+danger*22));
        int reserve=heals*(match.Neighbors>1 || tougher>0 || danger>.3?2:1)+hot;
        // Field mana includes the heals already cast. Compare complete budgets,
        // retaining one additional emergency heal above the observed total.
        int attack=(int)Math.Ceiling(Math.Max(casts*wrath.Cost+Cost(8921),learned.Mana+heals-reserve));
        return new(Math.Round(duration,1),damage,attack,reserve,Math.Round(danger,3),
            match.Neighbors,learned.Similar,u.Health);
    }

    internal static bool ExcessiveLoss(int hp,Forecast f)=>f.Excessive(hp);

    public static string? Refuse(Snapshot s,Actor u,Forecast f,bool resourceGuard=false)
    {
        if(s.Vitals!.Mana<f.Mana+f.Reserve) return "не хватит маны на бой и лечение";
        if(ExcessiveLoss(s.Hp,f)) return "прогноз потерь слишком высок";
        if(!resourceGuard && (f.Neighbors>=3 || f.Neighbors>=2 && (u.Level>=s.Level || f.Seconds>=10)))
            return "слишком много соседей на время боя";
        if(s.Bag is {Water:0} && f.Mana+f.Reserve>s.Vitals.Mana*.8)
            return "питьё закончилось, выбираю лёгкую цель";
        return null;
    }
}
