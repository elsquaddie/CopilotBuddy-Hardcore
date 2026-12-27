// Observation owns the flight. Waiting for another Walk misses short jumps
// when the planner is rebuilding the corridor.
internal sealed class JumpLifecycle(Snapshot launch,Point exit)
{
    private bool airborne;
    internal bool HoldForward(double now)=>now-launch.Time is >=0 and <.55;

    private bool Safe(Snapshot s)=>s.Map==launch.Map && s.Time-launch.Time is >=0 and <2 &&
        s.Calm && s.Hp>=80 && !s.LinkRecovering && !s.Casting && s.Ui.Pane==Pane.None &&
        s.Vitals is not ({Rooted:true} or {Stunned:true}) &&
        s.Travel is {Swimming:false,Active:false,Summoning:false} and not {Taxi.Flying:true} &&
        !Passage.Unsafe(s,exit);

    internal bool KeepFlight(Snapshot s,ActionPlan a)=>airborne &&
        a is {Op:Op.Halt,PlanningRoute:true} && s.Travel is {Grounded:false} && Safe(s);

    internal string Observe(Snapshot s)
    {
        if(!Safe(s)) return "jump-cancelled";
        if(!s.Travel!.Grounded)
        {
            airborne=true;
            return "jump-airborne";
        }
        if(!airborne && HoldForward(s.Time)) return "jump-pending";
        return airborne && s.Pos.Flat(launch.Pos)>3.2f && Passage.Clearance(s.Pos,launch.Pos,exit)<1.45f &&
            s.Pos.Flat(exit)<launch.Pos.Flat(exit) ? "jump-landed" : "jump-failed";
    }

    // A new landing suggestion is permission to re-probe, never to jump.
    internal static bool ReuseBlock(MotionReport report,Point from,Point at,double now,Point? prior,Point? next)=>
        now-report.Start is >=0 and <.65 && from.Distance(at)<.55f &&
        (next==null || prior is {} p && p.Distance(next.Value)<.55f);
}
