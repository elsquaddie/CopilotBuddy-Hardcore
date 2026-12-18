// Compare only legal approaches. Distances are yards, preferences are bounded
// discounts in the same units. No bonus can make a forbidden target eligible.
internal static class QuestRanking
{
    private readonly record struct Option(int Quest,Point At,double Cost);
    private static IEnumerable<Option> Options(Snapshot s,int[] work,Travel travel,IntentPlanner planner)
    {
        foreach(var u in planner.Targets(s,work,travel))
            foreach(int id in work.Where(q=>s.Wants(q,u.Entry)))
                yield return new(id,u.Pos,planner.Cost(s,u));
        foreach(var r in (s.Resources??[]).Where(r=>CanGather(s,r,travel,planner.District)))
            foreach(int id in work.Where(q=>s.Wants(q,r.Entry,true)))
                yield return new(id,r.Pos,s.Pos.Distance(r.Pos)+(planner.District?.Cost(s,r.Pos)??0));
        foreach(var site in planner.Areas(s,work))
            if(travel.Allowed(site.Key,s.Time) && Pilot.Inside(s.Map,site.Target,30))
                yield return new(site.Quest,site.Target,s.Pos.Distance(site.Target)+site.Priority);
    }

    public static bool CanGather(Snapshot s,Resource r,Travel travel,QuestDistrict? district=null)=>
        r.Id!=0 && !r.Cache && s.Slots>0 && travel.Allowed("resource"+r.Id,s.Time) &&
        (district?.Safe(s,r.Pos) ??
         !s.Units.Any(e=>e.Hostile && !e.Dead && Math.Min(e.Pos.Flat(r.Pos),s.Ahead(e).Flat(r.Pos))<Passage.Buffer(e)));

    public static (int quest,string reason) Choose(Snapshot s,int[] work,Travel travel,IntentPlanner planner,CampaignStrategy? strategy=null)
    {
        var options=Options(s,work,travel,planner).GroupBy(x=>x.Quest)
            .SelectMany(g=>g.OrderBy(x=>x.Cost).Take(4)).ToArray();
        strategy?.Ranked(options.Select(o=>o.Quest).Distinct().Count());
        var choice=(quest:0,reason:"");
        double best=double.PositiveInfinity;
        foreach(var group in options.GroupBy(x=>x.Quest).OrderBy(g=>g.Key))
        {
            var parts=s.Work!.Where(p=>p.Quest==group.Key).ToArray();
            int remaining=parts.Sum(p=>Math.Max(0,p.Need-p.Current));
            int total=parts.Sum(p=>p.Need);
            double progress=1-remaining/(double)Math.Max(1,total);
            double finish=24*progress+(remaining==1?20:0);
            foreach(var o in group)
            {
                int nearby=options.Where(x=>x.Quest!=o.Quest && o.At.Distance(x.At)<65)
                    .Select(x=>x.Quest).Distinct().Take(3).Count();
                double score=o.Cost-finish-nearby*5;
                if(strategy!=null) score=strategy.QuestCost(score,remaining,total);
                if(score>=best) continue;
                best=score;
                choice=(o.Quest,$"осталось {remaining}, рядом других заданий {nearby}, оценка {score:F1}");
            }
        }
        return choice;
    }
}
