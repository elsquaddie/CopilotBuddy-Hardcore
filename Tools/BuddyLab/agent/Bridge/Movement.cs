using Styx.Logic.Pathing;
using Styx.WoWInternals;
using Styx.WoWInternals.World;
using Styx.WoWInternals.WoWObjects;

internal sealed class Movement(bool field,RunShutdown run,Func<bool>? cancelled)
{
    private static WoWPoint ToGame(Point p)=>new(p.X,p.Y,p.Z);
    private Point start,goal;
    private double lastIssue,lastMotion,nextJump;
    private JumpLifecycle? flight;
    private Point? blockedExit;
    private Point? approachEnd;
    private double approachUntil;
    private Point strideFrom,latest;
    private double strideAt=-1,latestAt=-1;
    public MotionReport? Report {get;private set;}

    // A short forward sweep covers the shoulders, chest and the next two footholds.
    // Probe only when the agent changes its destination, never on an idle pulse.
    public static bool CanWithdraw(Point from,Point to,LocalPlayer me)=>
        !me.IsFalling && !me.IsSwimming && Check(from,to,me,out _).Length==0;

    private static Point[] Check(Point at,Point to,LocalPlayer me,out bool low,float? water=null)
    {
        low=false;
        float d=at.Flat(to);
        if(d<.35f) return [];
        float radius=Math.Clamp(me.BoundingRadius,.28f,.71f);
        float x=-(to.Y-at.Y)/d*radius,y=(to.X-at.X)/d*radius;
        var a=ToGame(at);
        var b=ToGame(to);
        var lines=new List<WorldLine>();
        var masks=new List<GameWorld.CGWorldFrameHitFlags>();
        var floor=GameWorld.CGWorldFrameHitFlags.HitTestGround|GameWorld.CGWorldFrameHitFlags.HitTestWMO;
        foreach(float side in new[]{0f,-1f,1f})
        {
            lines.Add(new(a.Add(x*side,y*side,.85f),b.Add(x*side,y*side,.85f)));
            masks.Add(floor|GameWorld.CGWorldFrameHitFlags.HitTestBoundingModels);
        }
        lines.Add(new(a.Add(0,0,1.75f),b.Add(0,0,1.75f)));
        masks.Add(floor|GameWorld.CGWorldFrameHitFlags.HitTestBoundingModels);
        lines.Add(new(a.Add(0,0,.44f),b.Add(0,0,.44f)));
        masks.Add(floor|GameWorld.CGWorldFrameHitFlags.HitTestBoundingModels);
        // A missing support is never a low obstacle to jump over.
        var samples=Footing.Sweep(at,to,radius).Select(ToGame).ToArray();
        foreach(var p in samples)
        {
            lines.Add(new(p.Add(0,0,1.8f),p.Add(0,0,-2.5f)));
            masks.Add(floor);
        }
        if(water is {} level)
            foreach(var p in samples)
            {
                lines.Add(new(new(p.X,p.Y,level+1.5f),new(p.X,p.Y,level-1.5f)));
                masks.Add(GameWorld.CGWorldFrameHitFlags.HitTestLiquid);
            }
        GameWorld.MassTraceLine(lines.ToArray(),masks.ToArray(),out var hits,out var pts);
        if(hits.Length!=lines.Count || pts.Length!=lines.Count) return [to];
        var barriers=new List<Point>();
        for(int i=0;i<5;i++) if(hits[i])
        {
            var q=Observation.At(pts[i]);
            barriers.Add(q.Flat(at)<d+1 ? q with {Z=q.Z-(i==3?1.75f:i==4?.44f:.85f)}:to);
        }
        for(int i=0;i<samples.Length;i++)
        {
            if(Footing.Supports(samples[i].Z,hits[5+i],pts[5+i].Z)) continue;
            int w=5+samples.Length+i;
            if(water is not {} surface || !Footing.Water(samples[i].Z,surface,hits[w],pts[w].Z)) return [to];
        }
        low=!hits[3] && barriers.Count>0;
        return barriers.ToArray();
    }

    // A foot-level hit is only a candidate. Check head clearance, obstacle width,
    // and a strip of landing points across the intended route before taking off.
    private string? TryJump(Snapshot s,Point request,Point to,LocalPlayer me,Point[] obstacles)
    {
        float distance=to.Flat(s.Pos);
        if(me.IsSwimming || !me.IsOutdoors || me.IsMounted || s.Time<nextJump || s.Vitals?.Stunned==true ||
            !float.IsFinite(distance) || distance is <6 or >13.5f || !Pilot.Inside(s.Map,to) || Passage.Unsafe(s,to) ||
            Math.Abs(s.Pos.Z-to.Z)>.95f || s.Hp<80 || s.Combat || s.Units.Any(u=>u.Attacker) ||
            s.Ui.Pane!=Pane.None || s.Casting || obstacles.Length==0) return null;
        float x=(to.X-s.Pos.X)/distance,y=(to.Y-s.Pos.Y)/distance;
        var impacts=obstacles.Select(p=>(p.X-s.Pos.X)*x+(p.Y-s.Pos.Y)*y).ToArray();
        float near=impacts.Min(),far=impacts.Max();
        bool aligned=strideAt>=0 && JumpWindow.Advancing(strideFrom,strideAt,s,to);
        float approach=JumpWindow.RunUp(near,far,distance,aligned);
        if(approach<0) return null;
        float offset=approach>0?Math.Max(0,far-2.65f):0;
        var origin=s.Pos.Toward(to,offset);
        var at=ToGame(origin);
        var rays=new List<WorldLine>();
        var flags=new List<GameWorld.CGWorldFrameHitFlags>();
        var mask=GameWorld.CGWorldFrameHitFlags.HitTestGround|GameWorld.CGWorldFrameHitFlags.HitTestWMO|
            GameWorld.CGWorldFrameHitFlags.HitTestBoundingModels;
        foreach(float side in new[]{0f,-.55f,.55f})
        {
            var p=at.Add(-y*side,x*side,0);
            foreach(float height in new[]{1.15f,2.4f,3.5f})
                rays.Add(new(p.Add(0,0,height),p.Add(5.8f*x,5.8f*y,height)));
            rays.Add(new(p.Add(2.7f*x,2.7f*y,1.2f),p.Add(2.7f*x,2.7f*y,3.8f)));
            foreach(float d in new[]{3.7f,4.5f,5.3f,5.9f})
                rays.Add(new(p.Add(x*d,y*d,1.3f),p.Add(x*d,y*d,-1.5f)));
        }
        flags.AddRange(Enumerable.Repeat(mask,rays.Count));
        GameWorld.MassTraceLine(rays.ToArray(),flags.ToArray(),out var hit,out var pos);
        if(hit.Length!=rays.Count || pos.Length!=rays.Count) return null;
        for(int i=0;i<hit.Length;i++)
            if(i%8<4?hit[i]:!hit[i] || Math.Abs(pos[i].Z-at.Z)>.6f) return null;
        if(approach>0)
        {
            // Never issue a walk through the barrier. Re-probe from the live
            // position on every steering update before committing to takeoff.
            var runUp=s.Pos.Toward(to,approach);
            if(approachEnd is { } current && current.Flat(runUp)<.65f)
                return s.Time<approachUntil?"jump-approach":null;
            if(Check(s.Pos,runUp,me,out _).Length!=0) return null;
            if(!StartClick()) return run.Denial;
            approachEnd=goal=runUp;
            approachUntil=s.Time+Math.Min(2,approach/4+.65);
            start=s.Pos;
            lastMotion=lastIssue=s.Time;
            Report=new(request,runUp,"jump-approach",s.Time,null,obstacles,1);
            WoWMovement.ClickToMove(ToGame(runUp));
            return "jump-approach";
        }
        var forward=WoWMovement.MovementDirection.Forward;
        bool ownForward=!WoWMovement.ActiveInputControl.Flags.HasFlag(forward);
        if(ownForward?!run.BeginInput(OwnedInput.Forward,cancelled):!run.CanSend(cancelled)) return run.Denial;
        approachEnd=null;
        nextJump=s.Time+3;
        goal=to;
        start=s.Pos;
        flight=new(s,to);
        lastMotion=lastIssue=s.Time;
        Report=new(request,to,"jump-request",s.Time,null,obstacles,1);
        // A replacement click can brake at a short approach endpoint. Keep
        // the actual run through takeoff and release only our own forward bit.
        try
        {
            if(ownForward) WoWMovement.Move(forward|WoWMovement.MovementDirection.JumpAscend,true);
            else WoWMovement.Jump();
        }
        catch {ReleaseForward();throw;}
        return "jump";
    }

    private bool StartClick()=>run.BeginInput(OwnedInput.Click,cancelled);

    internal void ReleaseForward()=>run.Release(OwnedInput.Forward,
        ()=>WoWMovement.MoveStop(WoWMovement.MovementDirection.Forward));

    private bool KeepHeading(Point at,Point to)
    {
        float left=at.Flat(goal),desired=at.Flat(to);
        if(left<4 || desired<left || Math.Abs(to.Z-goal.Z)>1.5f) return false;
        float dot=(goal.X-at.X)*(to.X-at.X)+(goal.Y-at.Y)*(to.Y-at.Y);
        return dot>left*desired*.995f;
    }

    // Only cancel this lane's own pending click. Do not reset the user's keys.
    public void CancelField()
    {
        try {run.Release(OwnedInput.Click,()=>WoWMovement.ClickToMoveStop());}
        finally {Release();}
    }

    public void Release()
    {
        ReleaseForward();
        strideAt=latestAt=-1;
        // We issue only bounded destinations. On release let the current short step expire.
        // No global key reset or synchronous Stop call while the game may be unresponsive.
        Report=null;
        flight=null;
        blockedExit=null;
        approachEnd=null;
    }

    public bool KeepFlight(Snapshot s,ActionPlan a)=>flight?.KeepFlight(s,a)==true;

    public MotionReport? Observe(Snapshot s)
    {
        if(flight!=null && Report is {} launched)
        {
            string phase=flight.Observe(s);
            bool complete=phase is not ("jump-pending" or "jump-airborne");
            if(complete || !flight.HoldForward(s.Time)) ReleaseForward();
            if(complete)
            {
                Release();
                return launched with {State=phase,Issued=null};
            }
            return Report=launched with {State=phase};
        }
        if(latestAt<0 || s.Time-latestAt>.32 || !s.Moving)
        {
            strideAt=latestAt=s.Time;
            strideFrom=latest=s.Pos;
        }
        else if(s.Time-latestAt>=.055)
        {
            strideAt=latestAt;strideFrom=latest;
            latestAt=s.Time;latest=s.Pos;
        }
        if(Report is not { } r || r.Issued==null) return Report;
        if(s.Pos.Flat(start)>.15f)
        {
            lastMotion=s.Time;
            start=s.Pos;
            Report=r with {State="advancing",FirstMoveMs=r.FirstMoveMs??Math.Round((s.Time-r.Start)*1000,2)};
        }
        else if(s.Pos.Flat(goal)<.65f)
        {
            run.Arrived();
            Report=r with {State="arrived"};
        }
        else if(s.Time-lastMotion>.78)
            Report=r with {State="stalled",Obstacles=[goal]};
        return Report;
    }

    public string Request(Point p,Snapshot s,LocalPlayer me,Point? jumpExit=null,float? water=null)
    {
        if(s.Vitals?.Rooted==true) return "immobile";
        if(flight!=null) return me.IsFalling?"jump-airborne":"jump-pending";
        if(me.IsFalling) return "immobile";
        if(s.Motion is {State:"jump-landed" or "jump-failed"} terminal && !TravelState.Danger(s))
            return terminal.State;
        bool same=approachEnd==null && Report!=null && p.Distance(goal)<.55f;
        if(same && Report!.State=="stalled") return Report.State;
        if(same && Report!.State=="blocked")
        {
            if(JumpLifecycle.ReuseBlock(Report,start,s.Pos,s.Time,blockedExit,jumpExit)) return "blocked";
            same=false;
        }
        if(same && Report!.State=="arrived")
        {
            if(s.Pos.Flat(p)<.6f) return "arrived";
            same=false;
        }
        if(s.Time-lastIssue<.085) return "following";
        int tries=1;
        if(same)
        {
            if(s.Moving || s.Time-lastMotion<.36 || Report!.Tries>=2) return "following";
            tries=2;
        }
        if(approachEnd==null && s.Moving && Report?.Issued!=null && (jumpExit==null || jumpExit==p) &&
            (s.Combat || s.Units.Any(u=>u.Attacker)
                ? KeepHeading(s.Pos,p) && s.SafeEscape(goal)
                : Passage.KeepStride(s,goal,p))) return "following";
        var walls=Check(s.Pos,p,me,out bool low,water);
        if(water==null && low && (!field || jumpExit!=null && s.Travel?.Active!=true))
        {
            var exit=p;
            var impacts=walls;
            bool candidate=true;
            if(s.Pos.Flat(p)<6 && jumpExit is { } landing && landing.Distance(s.Pos)<=13.5f &&
                Passage.Clearance(p,s.Pos,landing)<=1.45f && Pilot.Inside(s.Map,landing))
            {
                exit=landing;
                impacts=Check(s.Pos,exit,me,out candidate);
            }
            if(candidate && TryJump(s,p,exit,me,impacts) is { } result) return result;
        }
        approachEnd=null;
        if(walls.Length>0)
        {
            Release();
            start=s.Pos;
            blockedExit=jumpExit;
            goal=p;
            // Preserve the original checked heading across the next frame.
            // Missing floor and head-level contacts are never run-up candidates.
            Report=new(p,null,"blocked",s.Time,null,walls,0)
                {Runway=low && water==null && s.Time>=nextJump?jumpExit:null};
            return "blocked";
        }
        if(!StartClick()) return run.Denial;
        if(!same)
        {
            lastMotion=s.Time;start=s.Pos;
            Report=new(p,p,"issued",s.Time,null,[],1);
        }
        else Report=Report! with { Tries=tries };
        WoWMovement.ClickToMove(ToGame(p));
        lastIssue=s.Time;goal=p;
        return tries==1?"walk":"retry";
    }
}
