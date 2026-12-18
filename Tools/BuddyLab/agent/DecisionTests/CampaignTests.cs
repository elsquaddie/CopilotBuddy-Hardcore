internal static class CampaignTests
{
    public static void Run()
    {
        var origin=new Point(-3835,-1649,92);
        var back=new Spawn(3459,new(-3828,-1646,92),24,25,5,false,false,275);
        if(!CampaignPlan.Threatens(back,158065.2+back.Respawn,origin,158324.6) ||
           !CampaignPlan.Threatens(back with {Entry=3378},150,origin,100) ||
           CampaignPlan.Threatens(back with {EnemyGroups=0},150,origin,100) ||
           CampaignPlan.Threatens(back,161,origin,100) || CampaignPlan.Threatens(back,135,new(0,0,0),100))
            throw new InvalidDataException("Pending hostile respawn");
        var xp=new CampaignExperience();
        if(xp.Total!=0 || xp.Level!=1 || xp.Required!=400) throw new InvalidDataException("Fresh attempt");
        var path=new CampaignLedger("one",xp);
        for(int n=1;n<=8;n++)
        {
            int gain=xp.Kill(1);
            path.Credit("one",n,n,1,0,gain,xp);
        }
        if(xp.Level!=2 || path.Kills!=8) throw new InvalidDataException("Level transition");
        Reject(()=>path.Credit("other",9,9,1,0,xp.Kill(1),xp));
        Reject(()=>path.Credit("one",9,8,1,0,50,xp));
        Reject(()=>path.Credit("one",9,9,1,0,51,xp));
        Reject(()=>path.Credit("one",9,9,1,0,50,new CampaignExperience(10)));
        path.End();
        Reject(()=>path.Credit("one",9,9,1,0,50,xp));
        Console.WriteLine("D continuity checks passed");
    }
    private static void Reject(Action change)
    {
        try {change();}
        catch(InvalidDataException){return;}
        throw new InvalidOperationException("Accepted invalid campaign evidence");
    }
}
