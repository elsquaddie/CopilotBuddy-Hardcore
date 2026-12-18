internal sealed record AdvisorCase(string Id,string Group,string Split,int Seed,TrialSpec Spec);

// TrialWorld fixtures only. Anchor levels select real sites from the campaign index.
// Hero levels and encounter parameters are independent of the geographic split.
internal static class AdvisorCases
{
    private static readonly (int Anchor,string Split)[] sites=[
        (6,"train"),(9,"test"),(12,"train"),(16,"train"),(18,"test"),
        (20,"train"),(24,"train"),(25,"test"),(30,"train")
    ];
    private static readonly int[] levels=[6,8,10,12,14,16,18,20,22,24,26,30];

    public static AdvisorCase[] Load()
    {
        var areas=CampaignAreas.Load(1,AreaIndex.Load(1));
        var books=levels.ToDictionary(level=>level,StudyCatalog.ClassThrough);
        var cases=new List<AdvisorCase>();
        foreach(var (anchor,split) in sites)
        {
            var start=areas.Start(anchor);
            int zone=areas.Zone(anchor);
            string group=$"area-{zone}-{anchor}";
            // Cross each level with each of the five opening geometries once.
            foreach(int level in levels)
            for(int layout=0;layout<5;layout++)
            {
                int seed=2_000_000+anchor*1000+level*10+layout;
                string id=$"{group}-{level}-{layout}";
                var template=new TrialSpec(id,1,zone,level,1,1,[],[],[],1,1,Start:start);
                var hero=CampaignStats.Profile(template,level,books[level]);
                cases.Add(new(id,group,split,seed,Encounter(hero,layout,new Random(seed+1_000_000))));
            }
        }
        return cases.ToArray();
    }

    private static TrialSpec Encounter(TrialSpec hero,int layout,Random random)
    {
        // Keep the fixture stream separate from TrialWorld's spawn and combat rolls.
        bool pair=layout is 2 or 3;
        bool close=layout is 0 or 2;
        int hp=layout switch {0=>random.Next(70,101),4=>random.Next(40,60),_=>random.Next(60,101)};
        int mana=random.Next(layout==0?70:46,101);
        float angle=random.NextSingle()*MathF.Tau;
        int hits=pair?random.Next(1,4):random.Next(2,8);
        int health=hits*hero.Hit+random.Next(1,hero.Hit);
        var first=Enemy(random,angle,close,health);
        AttackerSpec[] enemies=[first];
        if(pair)
        {
            int extra=random.Next(1,4)*hero.Hit;
            var other=Enemy(random,angle+1+random.NextSingle()*2,close,health+extra);
            enemies=random.Next(2)==0?[first,other]:[other,first];
        }
        return hero with {InitialMana=mana,Encounter=new(enemies,enemies.Length,InitialHp:hp)};
    }

    private static AttackerSpec Enemy(Random random,float angle,bool close,int health)
    {
        float distance=close?3.1f+random.NextSingle()*1.2f:5+random.NextSingle()*17.9f;
        return new(health,distance*MathF.Cos(angle),distance*MathF.Sin(angle),
            RankDelta:random.Next(-1,3),Speed:4+random.NextSingle()*2,Swing:1.6f+random.NextSingle()*.8f);
    }
}
