internal static class CampaignStatsTests
{
    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException(reason);
    }

    public static void Run()
    {
        var spec=new TrialSpec("campaign",1,215,1,1,1,[747],[],[],1,1);
        var start=CampaignStats.Profile(spec,1,[]);
        Check(start is {Hp:76,Mana:78,Hit:18} && start.Skills.Select(a=>a.Rank).Order().SequenceEqual([5176,5185,20549]),
            "Fresh tauren druid");
        // Both spell books appear in the archived level 6 field observations.
        var before=CampaignStats.Profile(spec,6,[]);
        var after=CampaignStats.Profile(spec,6,[5177,1126,467,774,8921,5178]);
        Check(before is {Hp:153,Mana:165} && before.Skills.Single(a=>a.Base==5176) is {Rank:5176,Cost:8,CastMs:1500},
            "Level alone must not teach Wrath");
        Check(after.Skills.Single(a=>a.Base==5176) is {Rank:5177,Cost:9,CastMs:1700} &&
            after.Skills.Single(a=>a.Base==467).Cost==17 && after.Skills.Single(a=>a.Base==774).Cost==18 &&
            after.Skills.Single(a=>a.Base==1126).Cost==24 && after.Skills.Single(a=>a.Base==8921).Cost==18,
            "Learned ranks and base mana");
        var max=CampaignStats.Profile(spec,30,[5180,5178,5179,5189,5234,6756,5195,1075,2091,8927]);
        Check(max is {Level:30,Hp:668,Mana:1069,Hit:139} && max.Skills.Single(a=>a.Base==5176).Cost==67 &&
            max.Skills.Single(a=>a.Base==1126).Rank==5234 && max.Skills.Single(a=>a.Base==5185).CastMs==3000 &&
            max.Skills.Length==8 && max.Quests==spec.Quests,"Level 30 book and preserved itinerary");
        var random=new Random(1234);
        foreach(var (level,id,low,high) in new[]{(1,5176,17,19),(6,5177,32,36),(14,5178,49,57),
            (22,5179,68,78),(30,5180,130,148),(30,5176,18,20),(30,5179,74,84)})
        {
            var rolls=Enumerable.Range(0,256).Select(_=>CampaignStats.Hit(level,id,random)).ToArray();
            Check(rolls.Min()==low && rolls.Max()==high,$"Wrath range {level}/{id}");
        }
        Check(CampaignStats.Damage(2956,6)==8 && CampaignStats.Damage(2958,6)==6,
            "Creature swing time must affect damage per hit");
    }
}
