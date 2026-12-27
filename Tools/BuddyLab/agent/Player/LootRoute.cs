internal static class LootRoute
{
    // A waypoint is only a candidate. Travel still checks MMAP and each issued stride.
    internal static bool BothWays(Snapshot s,Point end)=>!Passage.Unsafe(s,end) &&
        !Passage.Unsafe(s with {Pos=end},s.Pos);
    internal static Point? Approach(Snapshot s,Actor u)
    {
        if(s.CanLoot(u)) return FieldSafety.BodyAccess(s,u)?u.Pos:null;
        if(BothWays(s,u.Pos)) return u.Pos;
        if(s.Pos.Distance(u.Pos)<3.75f) return null;
        var edge=u.Pos.Toward(s.Pos,2.85f);
        if(BothWays(s,edge)) return edge;
        Point? best=null;float cost=float.MaxValue;
        for(int i=0;i<8;i++)
        {
            float angle=MathF.Tau*i/8;
            var p=u.Pos with {X=u.Pos.X+2.85f*MathF.Cos(angle),Y=u.Pos.Y+2.85f*MathF.Sin(angle)};
            if(s.Pos.Distance(p)<cost && BothWays(s,p)){best=p;cost=s.Pos.Distance(p);}
        }
        if(best!=null) return best;
        // Walk around a screening patrol only if the rest of the corridor is clear.
        var delta=u.Pos.Flat(s.Pos);
        if(delta<8) return null;
        foreach(var mob in s.Units.Where(x=>x.Hostile && !x.Dead &&
            Passage.Clearance(x.Pos,s.Pos,edge)<Passage.Buffer(x)).Take(2))
        {
            foreach(int side in new[]{1,-1})
            {
                float r=side*(Passage.Buffer(mob)+4)/delta;
                var p=mob.Pos with {X=mob.Pos.X+(u.Pos.Y-s.Pos.Y)*r,Y=mob.Pos.Y-(u.Pos.X-s.Pos.X)*r};
                float yards=s.Pos.Flat(p)+p.Flat(edge);
                if(yards<cost && yards<delta+25 && BothWays(s,p) && BothWays(s with {Pos=p},edge))
                {best=p;cost=yards;}
            }
        }
        return best;
    }

    internal static bool Screens(Snapshot s,Actor mob,Point body)=>mob.Pos.Flat(body)<s.Pos.Flat(body) &&
        Math.Min(Passage.Clearance(mob.Pos,s.Pos,body),Passage.Clearance(s.Ahead(mob),s.Pos,body))<Passage.Buffer(mob);
}
