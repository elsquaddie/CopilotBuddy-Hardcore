internal static class MovingGoalTests
{
    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidDataException("Moving goal: "+message);
    }

    // Reduced geometry of two real turns. The previously issued step is
    // shorter than the planning horizon because the druid is already moving.
    private static void Approach(int seq,Point feet,Point issued,Point anchor,Point now)
    {
        const ulong id=0xF130000000C00001UL;
        var mob=new Actor(id,3035,now,7,Hostile:true,Sight:false,Aggro:17,Health:137,Beast:true);
        var s=new Snapshot(seq,100,feet,Stage.Absent,Stage.Absent,[mob],new(),
            Level:7,Moving:true,Slots:9,Journal:[new(756,Stage.Active)],Completed:[],Sources:[],
            Work:[new(756,4802,2,6,[3035],[],[])],
            Vitals:new(191,191,[new(5176,5177,9,1700,30)],false,false,true,0,false,Mark:true,MaxHealth:201),
            Motion:new(issued,issued,"advancing",99,52,[],1));
        var prior=new Goal(Job.Hunt,756,anchor,id,"hunt"+id,3.5f);
        var next=prior with {Target=now};
        Check(now.Distance(anchor) is >4 and <4.5f && Travel.KeepHuntApproach(s,prior,next),"safe drift "+seq);
        Check(!Travel.KeepHuntApproach(s,prior,next with {Id=id+1}),"different full-width GUID");
        Check(!Travel.KeepHuntApproach(s,prior,next with {Quest=99}),"new objective");
        Check(!Travel.KeepHuntApproach(s,prior with {Job=Job.HandIn},next with {Job=Job.HandIn}),"delivery");
        Check(!Travel.KeepHuntApproach(s,prior with {Target=anchor with {Y=now.Y+15}},next),"unbounded drift");
        Check(!Travel.KeepHuntApproach(s with {Pos=now with {Y=now.Y-30}},prior,next),"at casting position");
        var danger=new Actor(5,2959,issued,7,Hostile:true,Aggro:18);
        foreach(var changed in new[]{s with {Units=[]},s with {Units=[mob with {Free=false}]},
            s with {Units=[mob,danger]},s with {Units=[mob,danger with {Pos=now with {Y=now.Y+100}}],
                ForecastPositions=new Dictionary<ulong,Point>{{5,issued}}},
            s with {Motion=s.Motion! with {State="blocked"}},s with {LinkRecovering=true},
            s with {Combat=true},s with {Work=[]}})
            Check(!Travel.KeepHuntApproach(changed,prior,next),"invalidated approach "+seq);
    }

    public static void Run()
    {
        Approach(17501,new(-1743.9724f,-.0131f,-9.7245f),new(-1741.4342f,-.0117f,-9.6328f),
            new(-1761.0695f,69.7332f,1.5068f),new(-1758.4177f,72.833f,1.5688f));
        Approach(17910,new(-1724.9944f,-2.0255f,-10.2259f),new(-1721.6946f,-2.9098f,-10.1094f),
            new(-1729.6583f,48.7594f,-3.8679f),new(-1730.0323f,44.57f,-3.8623f));
        Console.WriteLine("PASS distant hunting drift and invalidated pursuit at 17501, 17910");
    }
}
