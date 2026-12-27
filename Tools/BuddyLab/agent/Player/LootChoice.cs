// The transit estimate ranks obligations. Current authority, changed patrols
// and the walkable next step are still checked independently at dispatch.
internal sealed partial class Director
{
    private readonly EncounterRoutes lootRoutes=new();
    private Point? resumeAfterLoot;
    private int resumeQuest,resumeMap;

    private Actor? ChooseLoot(Snapshot s,List<Actor> routes,Goal? focus,bool reserve)
    {
        if(routes.Count==0) return null;
        int q=Agenda.Primary;
        if(travel.Focus is {Job:Job.Hunt or Job.Search or Job.Gather} goal && goal.Quest==q)
            resumeAfterLoot=goal.Target;
        else if(focus==null || resumeQuest!=q || resumeMap!=s.Map) resumeAfterLoot=null;
        resumeQuest=q;
        resumeMap=s.Map;
        var here=routes.Where(s.CanLoot).MinBy(u=>
            (reserve && s.Objective(u)?0:1,episodes.Find(u.Id)!.Deadline,s.Pos.Distance(u.Pos),u.Id));
        if(here!=null) return here;

        lootRoutes.Begin(Ground(s),s.Time);
        // An unreachable quarry is not a valid reference for the return cost.
        // Reconsider the main job after pickup when no such route exists.
        var resume=s.Units.Where(u=>!u.Dead && u.Free && s.Wants(q,u.Entry))
            .OrderBy(u=>s.Pos.Distance(u.Pos)).ThenBy(u=>u.Id).Take(16)
            .FirstOrDefault(u=>double.IsFinite(lootRoutes.Yards(s.Pos,u.Pos)))?.Pos;
        if(resume==null && resumeAfterLoot is {} site && double.IsFinite(lootRoutes.Yards(s.Pos,site)))
            resume=site;
        int referenceQueries=lootRoutes.Queries;
        double best=double.PositiveInfinity;
        Actor? selected=null;
        foreach(var u in routes.OrderBy(u=>episodes.Find(u.Id)!.Deadline-s.Time<30?0:1)
            .ThenByDescending(s.Objective).ThenBy(u=>u.Id==focus?.Id?0:1)
            .ThenBy(u=>s.Pos.Distance(u.Pos)).ThenBy(u=>u.Id))
        {
            var b=episodes.Find(u.Id)!;
            var to=LootSpot(s,u);
            if(b.QuoteUntil<=s.Time || b.QuotedFrom?.Distance(s.Pos)>4 ||
                b.QuotedTo!=to || b.QuotedResume!=resume)
            {
                b.QuotedFrom=s.Pos;b.QuotedTo=to;b.QuotedResume=resume;
                b.QuoteUntil=s.Time+1;
                var yards=lootRoutes.Yards(s.Pos,to)+Math.Max(0,to.Distance(u.Pos)-3);
                double back=EncounterCost.RoutedReturn(s.Pos,to,resume,lootRoutes.Yards);
                b.ReturnSeconds=EncounterCost.LootSeconds(yards,back);
            }
            if(!double.IsFinite(b.ReturnSeconds))
                episodes.Note(b,"route",b.QuoteUntil);
            else
            {
                if(b.Access=="route") episodes.Note(b,s.Hp<85 || s.Mana<55?"recover":"reachable");
                double urgency=Math.Clamp(30-(b.Deadline-s.Time),0,30);
                double cost=b.ReturnSeconds-urgency-(b.Objective?(reserve?10:4):0)-(u.Id==focus?.Id?1:0);
                if(cost<best){best=cost;selected=u;}
            }
            // Stored quotes are reusable on the next frame, including
            // negative ones. A distant batch can't monopolize a single tick.
            if(lootRoutes.Queries-referenceQueries>=12) break;
        }
        return selected;
    }

    // A single immediately available step of A may precede a distant,
    // non-quest body. A subsequent passer-by cannot displace it again.
    private ActionPlan? BeforeLoot(Snapshot s,Actor loot)
    {
        if(episodes.Find(loot.Id) is not {Yielded:false,Objective:false,FromClear:false} b ||
            b.Attempts!=0 || b.ReturnSeconds<6 || b.Deadline-s.Time<35 || s.Moving ||
            s.Casting || s.Slots<3 || !s.CarefulHunt || s.MissingBuff || readiness.WantsMeal(s) ||
            Agenda.Primary<=0 || !Agenda.WorkOpen(s,Agenda.Primary)) return null;
        int q=Agenda.Primary;
        var candidates=strategy.Targets(s,[q],travel,true).Where(u=>s.Wants(q,u.Entry));
        var ranked=localHunt.Rank(s,candidates,[q],q,null,Memory,Ground(s),false,false,PreparedShot(s));
        if(ranked.FirstOrDefault() is not {Shot:true} target || target.Seconds>=b.ReturnSeconds ||
            target.Seconds+b.ReturnSeconds+5>=b.Deadline-s.Time) return null;
        var action=Engage(s,target.Mob,[q]);
        if(action.Op!=Op.Cast) return action;
        b.Yielded=true;
        episodes.Note(b,"deferred",s.Time+target.Seconds);
        return action;
    }
}
