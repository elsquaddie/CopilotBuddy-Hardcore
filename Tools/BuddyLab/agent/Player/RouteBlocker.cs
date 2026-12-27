// The straight line to a distant quest giver can miss a bend, or pass through
// a camp that the chosen route never enters. Inspect only the upcoming lane.
internal static class RouteBlocker
{
    internal static (ulong Id,Point End)? Find(Snapshot s,Point step,ReadOnlySpan<Point> path)
    {
        if(!s.CarefulHunt || path.IsEmpty || s.Pos.Flat(step)<.5f || !s.Units.Any(u=>u.Blocker && u.Free &&
            u.Sight && u.Hostile && !u.Dead && u.Aggro>0 && u.Pos.Distance(s.Pos)<=s.OpeningRange+6)) return null;
        Point from=s.Pos;
        float left=s.OpeningRange+10;
        bool aligned=false;
        foreach(var corner in path)
        {
            float length=from.Distance(corner);
            if(!float.IsFinite(length)) return null;
            if(length<.1f) continue;
            Point end=length>left?from.Toward(corner,left):corner;
            if(!aligned)
            {
                aligned=Passage.Clearance(step,from,end)<=1.5f;
                if(!aligned && s.Pos.Distance(end)>s.Pos.Distance(step)+2) return null;
            }
            if(aligned)
            {
                Actor? first=null;
                foreach(var u in s.Units)
                {
                    if(!u.Blocker || u.Id==0 || !u.Sight || !u.Free || !u.Hostile || u.Dead || u.Elite ||
                        u.Pos.Distance(s.Pos)>s.OpeningRange+6 || u.Aggro<=0 ||
                        Passage.Clearance(u.Pos,from,end)>=u.Aggro || !Passage.BlocksRoad(s,u,end)) continue;
                    float x=end.X-from.X,y=end.Y-from.Y;
                    float t=Math.Clamp(((u.Pos.X-from.X)*x+(u.Pos.Y-from.Y)*y)/Math.Max(.01f,x*x+y*y),0,1);
                    if(Math.Abs(u.Pos.Z-(from.Z+t*(end.Z-from.Z)))>3) continue;
                    if(first==null || u.Pos.Distance(s.Pos)<first.Pos.Distance(s.Pos)) first=u;
                }
                if(first!=null) return (first.Id,end);
            }
            left-=length;
            if(left<=0) break;
            from=corner;
        }
        return null;
    }
}

internal sealed partial class Director
{
    private ActionPlan? OpenPassage(Snapshot s,Goal leg,ActionPlan walk)=>
        OpenPassage(s,leg,walk,travel.Upcoming);

    internal ActionPlan? OpenPassage(Snapshot s,Goal leg,ActionPlan walk,ReadOnlySpan<Point> upcoming)
    {
        if(walk is {Op:Op.Walk,Point:Point step,JumpExit:null,WaterLevel:null} &&
            s.Travel is not ({Grounded:false} or {Swimming:true} or {Active:true}) &&
            RouteBlocker.Find(s,step,upcoming) is {} crossing)
        {
            // Keep Travel.Focus and the agenda on the original destination.
            // The local endpoint is only the proof carried by the combat order.
            return OpenRoad(s,leg with {Target=crossing.End},walk,null,blocker:crossing.Id);
        }
        return OpenRoad(s,leg,walk,travel.Remaining);
    }
}
