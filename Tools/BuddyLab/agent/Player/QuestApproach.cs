internal sealed record ApproachRisk(double Penalty,string? Reason);

// AreaIndex already prices the catalog and recent sightings. Add only the
// current exposure. A dangerous chord may still have a safe mesh detour.
internal static class QuestApproach
{
    public static ApproachRisk Assess(Snapshot s,Point target,ulong targetId=0)
    {
        // Only a hunting goal supplies its actor ID. A provider, resource or
        // search site needs a safe destination all the way to the contact.
        var mob=targetId==0?null:s.Units.FirstOrDefault(u=>u.Id==targetId && !u.Dead);
        if(targetId!=0 && mob==null) return new(0,"цель больше не видна");
        var stop=mob==null?target:Passage.CastingStep(s.Pos,target,mob);
        double cost=0;
        foreach(var u in s.Units)
        {
            if(u.Dead) continue;
            if(u.Attacker) return new(0,"сначала отбить нападение");
            if(!u.Hostile || targetId!=0 && u.Id==targetId) continue;
            var next=s.Ahead(u);
            float buffer=Passage.Buffer(u);
            float group=Math.Min(target.Flat(u.Pos),target.Flat(next));
            if(group<(mob==null?buffer:14))
                return new(0,mob==null?"противник у точки подхода":"рядом с целью плотная группа");

            // One enemy contributes once, even when it guards both the road
            // and the destination or has a second, predicted position.
            float road=Math.Min(Passage.Clearance(u.Pos,s.Pos,stop),Passage.Clearance(next,s.Pos,stop));
            float margin=Math.Min(road,group)-buffer;
            double severity=u.Elite || u.Level>s.Level+1?2:u.Level>s.Level?1.5:1;
            cost+=2*Math.Max(0,8-margin)*severity;
        }
        return new(cost,null);
    }
}
