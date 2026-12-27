internal static class JumpLifecycleTests
{
    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException("Jump lifecycle: "+reason);
    }

    public static void Run()
    {
        // Rounded field samples 8580, 8581, 8600, 8606. No simulated game inputs.
        Point exit=new(-2094.19f,-432.64f,-7.83f);
        var start=new Snapshot(8580,310.66,new(-2104.21f,-436.60f,-7.25f),Stage.Absent,Stage.Absent,[],new(),
            Moving:true,Travel:new(true,true,false,false,false,0,0,0,0,0));
        var air=start with {Seq=8581,Time=310.75,Pos=new(-2103.51f,-436.32f,-7.01f),
            Travel=start.Travel! with {Grounded=false}};
        var wait=new ActionPlan(Op.Halt,"pending route"){PlanningRoute=true};
        var jump=new JumpLifecycle(start,exit);
        Check(jump.Observe(air)=="jump-airborne" && jump.KeepFlight(air,wait),"route wait must not brake takeoff");
        Check(!jump.KeepFlight(air,wait with {PlanningRoute=false}) &&
            !jump.KeepFlight(air,wait with {Op=Op.Stop}),"ordinary halt or stop");
        foreach(var bad in new[]{air with {Combat=true},air with {Blocked=true},air with {LinkRecovering=true},
            air with {Units=[new(5,1,exit,Hostile:true)]},air with {Hp=50},air with {Dead=true}})
            Check(!jump.KeepFlight(bad,wait) && new JumpLifecycle(start,exit).Observe(bad)=="jump-cancelled",
                "safety interruption");
        var high=air with {Seq=8600,Time=311.36,Pos=new(-2099.57f,-434.77f,-5.97f)};
        Check(jump.Observe(high)=="jump-airborne" && !jump.HoldForward(high.Time),"bounded forward input");
        var landed=start with {Seq=8606,Time=311.54,Pos=new(-2098.55f,-434.4f,-6.92f)};
        Check(jump.Observe(landed)=="jump-landed","observed crossing");
        Check(new JumpLifecycle(start,exit).Observe(landed)=="jump-failed","walk is not a jump");
        jump=new(start,exit);
        jump.Observe(air);
        Check(jump.Observe(landed with {Pos=start.Pos})=="jump-failed","no crossing");
        Check(new JumpLifecycle(start,exit).Observe(air with {Time=start.Time+3})=="jump-cancelled","stale flight");

        // The same blocked request was returned for nine seconds near the bridge.
        var from=new Point(-2098.94f,-423.73f,-5.44f);
        var blocked=new MotionReport(new(-2100.11f,-418.36f,-6.39f),null,"blocked",286.689,null,[],0);
        Check(JumpLifecycle.ReuseBlock(blocked,from,from,286.84,null,null) &&
            !JumpLifecycle.ReuseBlock(blocked,from,from,289.86,null,null) &&
            !JumpLifecycle.ReuseBlock(blocked,from,from,286.84,null,exit) &&
            !JumpLifecycle.ReuseBlock(blocked,from,exit,286.84,null,null),"bounded blocked probe");
    }
}
