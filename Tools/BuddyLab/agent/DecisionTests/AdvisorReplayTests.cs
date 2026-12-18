internal static class AdvisorReplayTests
{
    public static void Run()
    {
        var item=AdvisorCases.Load().First();
        var map=AreaIndex.Load(item.Spec.Map);
        var a=new AdvisorReplay(item,map,new());
        var b=new AdvisorReplay(item,map,new());
        var other=new AdvisorReplay(item with {Seed=item.Seed+1},map,new());
        if(a.Catalog!=b.Catalog || a.Initial==other.Initial)
            throw new Exception("The initial observation and random stream must be reproducible");
        if(a.Play(a.Control)!=b.Play(b.Control)) throw new Exception("Unstable control replay");
        try {other.Play("unlisted");}
        catch(InvalidDataException) {return;}
        throw new Exception("Accepted an unknown action");
    }
}
