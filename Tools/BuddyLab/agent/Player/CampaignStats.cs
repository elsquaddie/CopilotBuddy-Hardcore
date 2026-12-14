// TrialWorld estimates for an unbuffed, unequipped tauren druid. Spell.dbc
// and SpellCastTimes.dbc, build 12340. The book contains learned rank IDs.
internal static class CampaignStats
{
    private sealed record Spell(int Family,int Id,int Level,int Percent,int Cast,int Range,
        int Points=0,int Sides=0,float PerLevel=0,int Cap=0)
    {
        public int BasePoints(int level)=>Points+(int)((Math.Min(level,Cap)-Level)*PerLevel);
        public Ability Ability(int baseMana)=>new(Family,Id,baseMana*Percent/100,Cast,Range);
    }

    private static readonly Spell[] spells=[
        new(5176,5176,1,8,1500,30,16,3,.4f,5),
        new(5176,5177,6,9,1700,30,31,5,.6f,12),
        new(5176,5178,14,11,2000,30,48,9,.8f,20),
        new(5176,5179,22,11,2000,30,67,11,1,28),
        new(5176,5180,30,11,2000,30,129,19,1.3f,36),
        new(5185,5185,1,17,1500,40),new(5185,5186,8,22,2000,40),new(5185,5187,14,28,2500,40),
        new(5185,5188,20,33,3000,40),new(5185,5189,26,33,3000,40),
        new(20549,20549,1,0,500,8),
        new(1126,1126,1,24,0,30),new(1126,5232,10,24,0,30),new(1126,6756,20,24,0,30),new(1126,5234,30,24,0,30),
        new(467,467,6,17,0,30),new(467,782,14,17,0,30),new(467,1075,24,17,0,30),
        new(774,774,4,18,0,40),new(774,1058,10,18,0,40),new(774,1430,16,18,0,40),
        new(774,2090,22,18,0,40),new(774,2091,28,18,0,40),
        new(339,339,8,7,1500,30),new(339,1062,18,7,1500,30),new(339,5195,28,7,1500,30),
        new(8921,8921,4,18,0,30),new(8921,8924,10,21,0,30),new(8921,8925,16,21,0,30),
        new(8921,8926,22,21,0,30),new(8921,8927,28,21,0,30)
    ];
    private static readonly Lazy<Dictionary<int,(int Hp,int Mana,int BaseMana)>> heroes=new(WorldCompiler.TaurenStats);
    private static readonly Lazy<Dictionary<int,Enemy>> enemies=new(WorldCompiler.EnemyStats);
    private static readonly Lazy<Dictionary<(int Class,int Level),Attack>> attacks=new(WorldCompiler.AttackStats);

    public static TrialSpec Profile(TrialSpec spec,int level,IEnumerable<int> known)
    {
        if(level is <1 or >30) throw new ArgumentOutOfRangeException(nameof(level));
        var hero=heroes.Value[level];
        var learned=known.ToHashSet();
        var book=spells.Where(s=>s.Level<=level && (s.Id is 5176 or 5185 or 20549 || learned.Contains(s.Id)))
            .GroupBy(s=>s.Family).Select(g=>g.MaxBy(s=>s.Level)!).ToArray();
        var wrath=book.Single(s=>s.Family==5176);
        return spec with {Level=level,Hp=hero.Hp,Mana=hero.Mana,Skills=book.Select(s=>s.Ability(hero.BaseMana)).ToArray(),
            Hit=wrath.BasePoints(level)+(wrath.Sides+1)/2,Damage=Damage(0,level)};
    }

    public static int Hit(int level,int rank,Random random)
    {
        var wrath=spells.FirstOrDefault(s=>s.Family==5176 && s.Id==rank)
            ?? throw new ArgumentOutOfRangeException(nameof(rank));
        if(level<wrath.Level || level>30) throw new ArgumentOutOfRangeException(nameof(level));
        return wrath.BasePoints(level)+random.Next(1,wrath.Sides+1);
    }

    internal sealed record Enemy(int Class,int Expansion,float Modifier,float Variance,float Seconds);
    internal sealed record Attack(float Power,float Base,float First,float Second);
    private static readonly Enemy standard=new(1,0,1,1,2);

    // AzerothCore Creature::CalculateMinMaxDamage, midpoint of a normal
    // white swing before armor, avoidance and any world damage multiplier.
    public static int Damage(int entry,int level)
    {
        var enemy=entry==0 ? standard : enemies.Value.GetValueOrDefault(entry,standard);
        var stats=attacks.Value[(enemy.Class,level)];
        float weapon=enemy.Expansion switch {1=>stats.First,2=>stats.Second,_=>stats.Base};
        float damage=(weapon*1.25f+stats.Power/14*enemy.Variance)*enemy.Modifier*enemy.Seconds;
        return Math.Max(1,(int)MathF.Round(damage));
    }
}

internal static partial class WorldCompiler
{
    internal static Dictionary<int,(int Hp,int Mana,int BaseMana)> TaurenStats()
    {
        var race=Rows("player_race_stats").Single(r=>r.Int("Race")==6);
        static int Bonus(int value,int scale)=>Math.Min(value,20)+scale*Math.Max(0,value-20);
        return Rows("player_class_stats").Where(r=>r.Int("Class")==11 && r.Int("Level")<=30)
            .ToDictionary(r=>r.Int("Level"),r=>
            {
                // Endurance (20550) modifies base HP only, before stamina.
                int hp=r.Int("BaseHP")*105/100+Bonus(r.Int("Stamina")+race.Int("Stamina"),10);
                int mana=r.Int("BaseMana");
                return (hp,mana+Bonus(r.Int("Intellect")+race.Int("Intellect"),15),mana);
            });
    }

    internal static Dictionary<int,CampaignStats.Enemy> EnemyStats()=>
        Rows("creature_template").Where(r=>r.Int("minlevel")<=35).ToDictionary(r=>r.Int("entry"),
            r=>new CampaignStats.Enemy(r.Int("unit_class"),r.Int("exp"),r.Float("DamageModifier"),
                r.Float("BaseVariance"),r.Int("BaseAttackTime")>0?r.Int("BaseAttackTime")/1000f:2f));

    internal static Dictionary<(int,int),CampaignStats.Attack> AttackStats()=>
        Rows("creature_classlevelstats").ToDictionary(r=>(r.Int("class"),r.Int("level")),
            r=>new CampaignStats.Attack(r.Float("attackpower"),r.Float("damage_base"),r.Float("damage_exp1"),r.Float("damage_exp2")));
}
