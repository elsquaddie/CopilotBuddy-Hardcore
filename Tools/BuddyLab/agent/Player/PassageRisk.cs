// Offline estimate for a straight run at ordinary speed. Conservative ability
// timings are opportunities, not predicted hits. Spell reach never starts aggro.
internal readonly record struct PassageRisk(int Contacts,int Shooters,double ExposedSeconds,double HoldSeconds)
{
    private const double Speed=7;
    // Start looking for a way around before the next short stride would enter
    // the aggro buffer. Leave a brief graze to the ordinary clearance check.
    public const float Horizon=35;
    public bool Danger=>HoldSeconds>0 || (Contacts>1 || Shooters>0) && ExposedSeconds>=1;

    private readonly record struct Run(double Closest,double Offset2,double End)
    {
        public static Run To(Point a,Point b,Point enemy,double length)
        {
            double x=enemy.X-a.X,y=enemy.Y-a.Y,z=enemy.Z-a.Z;
            double along=(x*(b.X-a.X)+y*(b.Y-a.Y)+z*(b.Z-a.Z))/length;
            return new(along/Speed,Math.Max(0,x*x+y*y+z*z-along*along),length/Speed);
        }

        private double HalfWidth(double radius)=>Math.Sqrt(Math.Max(0,radius*radius-Offset2))/Speed;
        public (double start,double stop) Window(double radius)
        {
            double span=HalfWidth(radius);
            return (Math.Max(0,Closest-span),Math.Min(End,Closest+span));
        }

        public bool CanLand(ThreatAbility spell,double pull)
        {
            var (start,stop)=Window(spell.Range);
            double ready=Math.Max(start,pull+spell.Delay);
            double near=HalfWidth(spell.MinRange);
            if(Math.Abs(ready-Closest)<near) ready=Closest+near;
            double launch=ready+spell.Cast;
            if(launch>=stop || Math.Abs(launch-Closest)<near) return false;
            double offset=(Closest-launch)*Speed;
            double flight=spell.Speed>0 ? Math.Sqrt(Offset2+offset*offset)/spell.Speed : 0;
            return launch+flight<=End;
        }
    }

    public static PassageRisk Assess(Snapshot s,Point end,ulong allowed=0)
    {
        double length=s.Pos.Distance(end);
        if(length<.01) return default;
        int shooters=0;
        double hold=0;
        List<(double start,double stop)> windows=[];
        foreach(var unit in s.Units)
        {
            if(unit.Dead || !unit.Hostile || unit.Id==allowed) continue;
            double radius=unit.Aggro>0?unit.Aggro:Math.Clamp(18+unit.Level-s.Level,9,24);
            bool shooting=false;
            (double start,double stop) longest=default;
            void Consider(Point enemy)
            {
                var run=Run.To(s.Pos,end,enemy,length);
                if(run.Closest<=0) return; // Already moving away.
                var (start,stop)=run.Window(radius);
                if(stop<=start) return;
                if(stop-start>longest.stop-longest.start) longest=(start,stop);
                foreach(var spell in ThreatBook.For(unit.Entry))
                {
                    if(!run.CanLand(spell,start)) continue;
                    shooting|=spell.Ranged;
                    hold=Math.Max(hold,spell.Hold);
                }
            }
            Consider(unit.Pos);
            if(s.Ahead(unit) is var next && next!=unit.Pos) Consider(next);
            if(longest.stop>0) windows.Add(longest);
            if(shooting) shooters++;
        }
        // Union of aggro intervals, so overlapping enemies do not create extra
        // elapsed time. Report the longest possible control separately.
        windows.Sort();
        double exposed=0,until=0;
        foreach(var (start,stop) in windows)
        {
            exposed+=Math.Max(0,stop-Math.Max(until,start));
            until=Math.Max(until,stop);
        }
        return new(windows.Count,shooters,exposed,hold);
    }
}
