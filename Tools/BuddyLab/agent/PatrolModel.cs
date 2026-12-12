// Each side of the bridge owns a tracker. Use the latest local clock for
// execution even when a planner reply is still crossing the process boundary.
internal sealed class PatrolModel
{
    private readonly record struct Sample(Point Anchor,double At,Point Drift,double Seen);
    private readonly Dictionary<ulong,Sample> tracks=[];
    private double last=-1,cleanup;
    private int map=-1;
    private Point origin;

    public Snapshot Update(Snapshot s)
    {
        if(map!=s.Map || s.Time<=last || s.Time-last>1.2 || origin.Distance(s.Pos)>65 || s.Blocked)
        {
            tracks.Clear();
            cleanup=s.Time+2;
            map=s.Map;
        }
        last=s.Time;
        origin=s.Pos;
        if(s.Blocked) return s;
        if(s.Time>=cleanup)
        {
            foreach(var id in tracks.Where(x=>s.Time-x.Value.Seen>1.2).Select(x=>x.Key).ToArray())
                tracks.Remove(id);
            cleanup=s.Time+2;
        }

        Dictionary<ulong,Point>? forecast=null;
        foreach(var actor in s.Units)
        {
            if(actor.Dead || !actor.Hostile || actor.Rooted || actor.Stunned)
            {
                tracks.Remove(actor.Id);
                continue;
            }
            var p=actor.Pos;
            if(!tracks.TryGetValue(actor.Id,out var prev) || s.Time-prev.Seen>.65 || Math.Abs(p.Z-prev.Anchor.Z)>5)
            {
                tracks[actor.Id]=new(p,s.Time,default,s.Time);
                continue;
            }
            double dt=s.Time-prev.At;
            Point drift=prev.Drift;
            if(dt>=.10)
            {
                float distance=p.Flat(prev.Anchor);
                // Ignore jitter, vanished patrols and implausible position jumps.
                if(distance<.08 || distance>dt*15+.45f) drift=default;
                else
                {
                    float scale=Math.Min(6/distance,(float)(1.35/dt));
                    drift=new((p.X-prev.Anchor.X)*scale,(p.Y-prev.Anchor.Y)*scale,0);
                }
                tracks[actor.Id]=new(p,s.Time,drift,s.Time);
            }
            else tracks[actor.Id]=prev with {Seen=s.Time};
            if(drift.X!=0 || drift.Y!=0)
                (forecast??=[])[actor.Id]=new(p.X+drift.X,p.Y+drift.Y,p.Z);
        }
        return forecast==null?s:s with {ForecastPositions=forecast};
    }
}
