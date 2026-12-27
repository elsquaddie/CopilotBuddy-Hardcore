internal static class DeliveryTurnTests
{
    private static void Check(bool condition,string message)
    {
        if(!condition) throw new InvalidDataException("Delivery turns: "+message);
    }

    private static Snapshot Scene(int seq,double time,Point pos)=>
        new(seq,time,pos,Stage.Absent,Stage.Absent,[],new(),Level:7,Moving:true,
            Journal:[new(756,Stage.Ready)],Completed:[],Work:[],Sources:[]);

    private static void Recorded()
    {
        // Actual side-step endpoints after the broad detour at Seq 21956.
        // The turn points wander, though the middle of the passage repeats.
        var goal=new Goal(Job.HandIn,756,new(-2341.4f,-445.449f,-6.4173f),0,"delivery",3.5f);
        var start=Scene(21956,756.435,new(-1936.956f,-138.173f,-11.977f));
        Snapshot[] turns=[
            Scene(22347,769.194,new(-1876.121f,-107.223f,-8.653f)),
            Scene(22876,786.542,new(-1974.266f,-167.626f,-9.171f)),
            Scene(23162,798.776,new(-1925.752f,-131.507f,-12.140f)),
            Scene(23371,807.923,new(-1968.367f,-169.671f,-10.077f))];
        var travel=new Travel(true);
        travel.EnterMap(start.Map);
        travel.Arrive(goal);
        Check(travel.TryDetour(start,goal),"allow a real alternate route");
        foreach(var frame in turns)
        {
            var result=travel.Reroute(frame,goal);
            Check(result.Op==Op.Halt,"never issue a blind turn "+frame.Seq);
            Check(travel.Allowed(goal.Key,frame.Time)==(frame!=turns[^1]),"unexpected route expiry "+frame.Seq);
        }
        Check(travel.Allowed(goal.Key,turns[^1].Time+FieldProgress.DeliveryRetry+.1),"retry remains available");
    }

    private static void OtherDelivery()
    {
        var goal=new Goal(Job.HandIn,72,new(-200,0,0),99,"second",3);
        bool Loop(Point end,Goal other)
        {
            var record=new DetourProgress();
            Check(!record.Repeated(goal,new(80,0,0),1) &&
                !record.Repeated(goal,new(0,0,0),13) &&
                !record.Repeated(goal,new(60,1,0),23),"allow the first reversal");
            return record.Repeated(other,end,35);
        }
        Check(Loop(new(4,-2,0),goal),"repeated traversal with displaced corners");
        Check(!Loop(new(-22,0,0),goal),"a detour which got past the obstruction");
        Check(!Loop(new(4,33,0),goal),"different side of the hill");
        Check(!Loop(new(4,-2,0),goal with {Quest=73}),"new delivery to same receiver");
    }

    private static void Rejoin()
    {
        var goal=new Goal(Job.HandIn,756,new(100,0,0),0,"receiver",3);
        var edge=new Point(.5f,0,0);
        var moving=Scene(4,4,default) with {Motion=new(edge,edge,"advancing",3,21,[],1)};
        var next=new Point(8,1,0);
        Check(Travel.CanResumeDelivery(moving,goal,next),"resume a safe forward corridor");
        Check(!Travel.CanResumeDelivery(moving,goal,new(-8,0,0)),"do not retain a reversing stride");
        foreach(var invalid in new[]{moving with {Combat=true},moving with {Returning=true},
            moving with {LinkRecovering=true},moving with {Parking=true},moving with {Blocked=true},
            moving with {Motion=moving.Motion! with {State="blocked"}},
            moving with {Journal=[]},moving with {Units=[new(17,9,new(27,0,0),Hostile:true,Aggro:16)]}})
            Check(!Travel.CanResumeDelivery(invalid,goal,next),"unsafe corridor retained");
    }

    public static void Run()
    {
        Recorded();
        OtherDelivery();
        Rejoin();
        Console.WriteLine("PASS delivery 21956..23371, different receiver, progress, sidestep and danger");
    }
}
