// Estimates are deliberately one-sided. Good examples cannot lower the deterministic floor.
// Damage is measured in percentage points of the druid's health, mana in spellbook units.
internal static class BattleForecast
{
    public static Forecast Estimate(Snapshot s, Actor u, CombatExperience memory)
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
        double duration=Math.Max(casts*swing,learned.Seconds);
        double exposed=Math.Max(1,duration-Math.Min(3,match.Distance/8));
        double danger=Math.Min(1,learned.Danger+.09*match.Neighbors+.08*tougher);
        double sustained=exposed*(3.1+tougher*.7)+7;
        int damage=(int)Math.Ceiling(Math.Max(sustained,learned.Damage)+danger*22);
        int attack=(int)Math.Ceiling(Math.Max(casts*wrath.Cost+Cost(8921),learned.Mana));
        int reserve=heals*(match.Neighbors>1 || tougher>0 || danger>.3?2:1)+hot;
        return new(Math.Round(duration,1),damage,attack,reserve,Math.Round(danger,3),
            match.Neighbors,learned.Similar,u.Health);
    }

    internal static bool ExcessiveLoss(int hp,Forecast f)=>f.DamagePct>hp-35 || f.Risk>=.6;

    public static string? Refuse(Snapshot s,Actor u,Forecast f)
    {
        if(s.Vitals!.Mana<f.Mana+f.Reserve) return "не хватит маны на бой и лечение";
        if(ExcessiveLoss(s.Hp,f)) return "прогноз потерь слишком высок";
        if(f.Neighbors>=3 || f.Neighbors>=2 && (u.Level>=s.Level || f.Seconds>=10))
            return "слишком много соседей на время боя";
        if(s.Bag is {Water:0} && (u.Level>s.Level || f.Mana+f.Reserve>s.Vitals.Mana*.8))
            return "питьё закончилось, выбираю лёгкую цель";
        return null;
    }
}
