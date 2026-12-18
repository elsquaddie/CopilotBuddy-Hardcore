internal static class CampaignExperienceTests
{
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidOperationException(why);
    }

    public static void Run()
    {
        var fresh=new CampaignExperience();
        Check(fresh.Level==1 && fresh.Current==0 && fresh.Total==0 && fresh.Required==400,"fresh character");
        for(int i=0;i<8;i++) Check(fresh.Kill(1)==50,"level-one ordinary kill");
        Check(fresh.Level==2 && fresh.Current==0 && fresh.Required==900 && fresh.Total==400,"exact crossing");
        Check(fresh.Kill(3)==58 && fresh.Current==58,"higher opponent rounds up");
        Check(fresh.Kill(6)==66 && fresh.Kill(9)==66,"higher opponent bonus capped at four levels");

        Check(CampaignExperience.KillXp(5,1)==14 && CampaignExperience.KillXp(6,1)==0,"first gray opponent");
        Check(CampaignExperience.KillXp(10,4)==0 && CampaignExperience.KillXp(10,5)==27,"green boundary at ten");
        var final=new CampaignExperience(29,36299);
        Check(final.Kill(29)==190 && final.Level==30 && final.Current==189 && final.Required==38800 &&
            final.Total==440989,"carry into level thirty");
        Check(final.Kill(22)==0 && final.Total==440989 && final.Kill(23)==81,"gray and green at thirty");

        int[] known=[747,752,753,755,757,3376,749,751,844,913];
        Check(known.All(CampaignExperience.CanReward),"Mulgore and Barrens reward data");
        var hero=new CampaignExperience(1,380);
        Check(hero.Reward(747)==220 && hero.Level==2 && hero.Current==200 && hero.Total==600,
            "quest level and difficulty, not minimum pickup level");
        Check(hero.Reward(747)==0 && !CampaignExperience.CanReward(-1) && hero.Reward(-1)==0 &&
            hero.Total==600,"duplicate and unknown rewards");
        Check(hero.Reward(752)==85 && hero.Reward(753)==250,"distinct rewards in one chain");
        Check(new CampaignExperience(7).Reward(747)==220 && new CampaignExperience(8).Reward(747)==170 &&
            new CampaignExperience(12).Reward(747)==20,"overlevel reduction and minimum factor");
        Check(new CampaignExperience(12).Reward(844)==900 && new CampaignExperience(20).Reward(913)==1950,
            "larger reward rounding");
        Check(new CampaignExperience(16).Reward(27)==120 && new CampaignExperience(20).Reward(27)==160,
            "scaling quest uses current level");
    }
}
