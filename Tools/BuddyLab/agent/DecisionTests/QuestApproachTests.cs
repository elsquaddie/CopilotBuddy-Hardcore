internal static class QuestApproachTests
{
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidOperationException(why);
    }

    public static void Run()
    {
        var near=new Actor(1,800,new(50,0,0),10,Hostile:true);
        var far=near with {Id=2,Pos=new(0,64,0)};
        var other=near with {Id=3,Entry=801,Pos=new(50,18,0)};
        var frame=new Snapshot(1,1,default,Stage.Active,Stage.Unknown,[near,far,other],new(),Level:10);
        var pack=QuestApproach.Assess(frame,near.Pos,near.Id);
        var single=QuestApproach.Assess(frame,far.Pos,far.Id);
        Check(pack.Reason==null && single.Reason==null &&
            frame.Pos.Distance(near.Pos)+pack.Penalty>frame.Pos.Distance(far.Pos)+single.Penalty,
            "prefer the isolated member of the same species despite the longer walk");
        Check(single.Penalty==0,"do not count the selected target as its own neighbor");
        Check(QuestApproach.Assess(frame,near.Pos).Reason!=null,"contact requires a clear destination");
        Check(QuestApproach.Assess(frame with {Units=[near,other with {Pos=new(60,0,0)}]},
            near.Pos,near.Id).Reason!=null,"do not pull a tight pack");

        var site=new Point(90,0,0);
        var alternative=new Point(0,-102,0);
        var guard=other with {Pos=new(44,0,0)};
        var road=frame with {Units=[guard]};
        var exposed=QuestApproach.Assess(road,site);
        var safe=QuestApproach.Assess(road,alternative);
        Check(exposed.Reason==null && safe.Reason==null && 90+exposed.Penalty>102+safe.Penalty,
            "prefer the safer region without ruling out a detour");
        Check(QuestApproach.Assess(road with {Units=[guard with {Elite=true}]},site).Penalty>exposed.Penalty,
            "elite on the route");
        Check(QuestApproach.Assess(road with {Units=[guard with {Level=13}]},site).Penalty>exposed.Penalty,
            "stronger guard on the route");

        var patrol=other with {Pos=new(44,26,0)};
        var now=frame with {Units=[patrol]};
        var crossing=now with {ForecastPositions=new Dictionary<ulong,Point>{{patrol.Id,new(44,20,0)}}};
        Check(QuestApproach.Assess(crossing,site).Penalty>QuestApproach.Assess(now,site).Penalty,
            "patrol moving across the road");
        var contact=new Point(44,2,0);
        Check(QuestApproach.Assess(now,contact).Reason==null && QuestApproach.Assess(crossing,contact).Reason!=null,
            "patrol entering the interaction zone");
        var attack=other with {Hostile=false,Attacker=true};
        Check(QuestApproach.Assess(frame with {Units=[near,attack]},near.Pos,near.Id).Reason!=null,
            "attack preempts a new pull even before the hostility flag");
        Check(QuestApproach.Assess(crossing with {Units=[patrol with {Dead=true}]},contact)==new ApproachRisk(0,null),
            "dead patrol has no influence even with a remaining forecast");
        Check(QuestApproach.Assess(crossing with {Units=[]},contact)==new ApproachRisk(0,null),
            "reassess on disappearance");
    }
}
