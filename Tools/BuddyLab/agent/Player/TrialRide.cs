// Offline passenger simulation. A stationary mesh is used only for approaches.
// The platform position between the two stops comes from TransportAnimation.
internal sealed record RidePlan(LiftTrials.Curve Curve,Point Top,Point Bottom,Point Exit)
{
    private static (Point dock,Point exit) Approach(Terrain terrain,Point center)
    {
        // Find an apron with supported space to wait and a connected walk-out.
        for(int i=0;i<=16;i++)
        for(int j=0;j<64;j++)
        {
            float angle=j*MathF.PI/32;
            Point At(float d)=>new(center.X+d*MathF.Cos(angle),center.Y+d*MathF.Sin(angle),center.Z);
            float r=2.75f+.25f*i;
            var rim=At(r);
            if(!terrain.TrialFloor(rim)) continue;
            try
            {
                var dock=terrain.Ground(rim);
                if(Math.Abs(center.Z-dock.Z)>.95f) continue;
                var exit=terrain.Ground(At(r+8));
                if(Math.Abs(exit.Z-dock.Z)>3 || !terrain.Straight(dock,exit) ||
                   !Footing.Sweep(exit,dock,.35f).All(terrain.TrialFloor)) continue;
                return (dock,exit);
            }
            catch(InvalidDataException) { }
        }
        throw new InvalidDataException($"No confirmed approach near {center}");
    }

    public static RidePlan Create(int map,int entry,Point near)
    {
        var curve=LiftTrials.Nearest(map,entry,near);
        var mesh=new Terrain(Paths.Maps,curve.Origin,curve.Origin,map);
        var upper=Approach(mesh,curve.Origin with {Z=curve.Top});
        var lower=Approach(mesh,curve.Origin with {Z=curve.Bottom});
        return new(curve,upper.dock,lower.dock,lower.exit);
    }
}

internal sealed record RideStats(int Entry,bool Down,string State,int WaitMs,int RideMs,bool Arrived);
internal sealed class TrialRide(RidePlan plan,bool down,int seed)
{
    private enum Phase { Approach,Waiting,Boarding,Riding,Leaving,Arrived }
    private Phase phase;
    private readonly LiftTrials.Curve lift=plan.Curve;
    private readonly int offset=new Random(seed).Next(plan.Curve.Period);
    private float From=>down?lift.Top:lift.Bottom;
    private float To=>down?lift.Bottom:lift.Top;
    private Point Landing=>down?plan.Bottom:plan.Top;
    private int started,boarded,finished;
    public bool Active=>phase is not (Phase.Approach or Phase.Arrived);
    public bool Arrived=>phase==Phase.Arrived;
    public RideStats Stats=>new(lift.Entry,down,phase.ToString(),Math.Max(0,boarded-started),
        Math.Max(0,finished-boarded),Arrived);

    public void Request(double time)
    {
        if(phase!=Phase.Approach) return;
        started=(int)Math.Round(time*1000);
        phase=Phase.Waiting;
    }

    public Point Advance(Point feet,double time,double dt)
    {
        int now=(int)Math.Round(time*1000),t=offset+now;
        Point center=lift.Origin with {Z=lift.Height(t)};
        static int Crossing(Point a,Point b)=>(int)Math.Ceiling(a.Distance(b)/7*1000)+250;
        Point Walk(Point p)=>feet.Toward(p,(float)(7*dt));
        if(now-started>3*lift.Period) throw new InvalidDataException("Lift missed its stop");
        switch(phase)
        {
            case Phase.Waiting:
                if(!lift.Stable(From,t,Crossing(feet,center))) return feet;
                if(!Footing.Supports(feet.Z,true,center.Z)) throw new InvalidDataException("Unsafe boarding");
                boarded=now;
                phase=Phase.Boarding;
                return feet;
            case Phase.Boarding:
                if(Math.Abs(center.Z-From)>.07f) throw new InvalidDataException("Platform departed during boarding");
                var step=Walk(center);
                if(step.Distance(center)<.01f) phase=Phase.Riding;
                return step;
            case Phase.Riding:
                if(!Footing.Supports(feet.Z,true,center.Z)) throw new InvalidDataException("Passenger lost support");
                if(lift.Stable(To,t,Crossing(center,Landing))) phase=Phase.Leaving;
                return center;
            case Phase.Leaving:
                if(Math.Abs(center.Z-To)>.07f || !Footing.Supports(Landing.Z,true,center.Z))
                    throw new InvalidDataException("Unsafe dismount");
                var last=Walk(Landing);
                if(last.Distance(Landing)<.01f){finished=now;phase=Phase.Arrived;}
                return last;
            default: throw new InvalidOperationException("Not on a ride");
        }
    }
}
