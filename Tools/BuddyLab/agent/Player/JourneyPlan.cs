// Side opportunities are a bounded discount for the normal planners. A point
// in the catalogue never supplies an NPC identity or authorizes an interaction.
internal sealed class JourneyPlan
{
    private double refresh;
    private static readonly Dictionary<int,ILookup<(int,int),Listing>> districts=[];
    internal TaskOption? Main {get;private set;}
    internal SideTask[] Along {get;private set;}=[];
    internal void Reset(){Main=null;Along=[];refresh=0;}
    internal double Bonus(string kind,int quest,Point at)
    {
        foreach(var side in Along)
            if(side.Stop.Kind==kind && side.Stop.Quest==quest && side.Stop.At.Distance(at)<24)
                return side.Weight*.23;
        return 0;
    }
    private static (int,int) Cell(Point p)=>((int)Math.Floor(p.X/128),(int)Math.Floor(p.Y/128));
    private static IEnumerable<Listing> Starts(Snapshot s)
    {
        ILookup<(int,int),Listing> index;
        lock(districts)
        {
            if(!districts.TryGetValue(s.Map,out var known))
                districts[s.Map]=known=QuestCatalog.For(s.Map).Where(c=>c.Start!=null).ToLookup(c=>Cell(c.Start!.Pos));
            index=known;
        }
        var (x,y)=Cell(s.Pos);
        for(int i=x-2;i<=x+2;i++)
            for(int j=y-2;j<=y+2;j++)
                foreach(var q in index[(i,j)]) yield return q;
    }
    internal void Update(Snapshot s,FieldTasks tasks,QuestAgenda agenda,AtlasStop[] route,
        Travel travel,IntentPlanner planner,Func<Snapshot,int,bool>? canTake,bool force=false)
    {
        if(!force && s.Time<refresh) return;
        refresh=s.Time+1;
        var offers=tasks.Options;
        int primary=tasks.Selected?.Quest??agenda.Primary;
        var main=tasks.Selected??(primary>0 ?
            offers.FirstOrDefault(o=>o.Stop.Quest==primary)?.Stop??
            (Main?.Stop.Quest==primary?Main.Stop:null) : route.FirstOrDefault());
        if(main==null){Main=null;Along=[];return;}
        var ranked=offers.FirstOrDefault(o=>o.Stop.Key==main.Key);
        if(ranked!=null) main=ranked.Stop;
        Main=ranked??new TaskOption(main,0);
        var candidates=new List<SideTask>();
        float trip=s.Pos.Distance(main.At);
        void Add(AtlasStop p,int value,string why,int limit)
        {
            if(p.Key==main.Key || p.Quest!=0 && p.Quest==main.Quest || p.Risk>1) return;
            float d=s.Pos.Distance(p.At);
            if(d>240 || !Pilot.Inside(s.Map,p.At)) return;
            int extra=Math.Max(0,(int)Math.Round(d+p.At.Distance(main.At)-trip));
            if(extra>limit || d>trip+30 && d>55) return;
            int score=value-extra/2-(int)(d/10)-p.Risk*15;
            if(score>0) candidates.Add(new(p,Math.Min(100,score),extra,why));
        }
        foreach(var option in offers)
        {
            var stop=option.Stop;
            if(stop.Kind=="HandIn" && s.CanTurnIn(stop.Quest) && !agenda.Cooling(stop.Quest,s.Time))
                Add(stop,92,"сдать",70);
            if(stop.Kind!="Work" || s.Slots<2 || !agenda.CanFightHere(stop.Quest,s.Time)) continue;
            int left=(s.Work??[]).Where(w=>w.Quest==stop.Quest).Sum(w=>Math.Max(0,w.Need-w.Current));
            if(left>0) Add(stop,(left==1?85:56)+option.Weight/7,"осталось "+left,left==1?62:36);
        }
        if(canTake!=null && s.Slots>=2 && s.Journal?.Length<25)
            foreach(var q in Starts(s))
            {
                var npc=q.Start!;
                if(npc.Pos.Flat(s.Pos)>250 || !q.Possible(s) || !canTake(s,q.Quest) ||
                    planner.District?.CanTake(s,q.Quest)==false || !travel.Allowed("check"+npc.Key,s.Time)) continue;
                var live=s.Sources?.FirstOrDefault(npc.Matches);
                var at=live?.Pos??npc.Pos;
                if(live is {Unavailable:true} or {Available:false} || QuestApproach.Assess(s,at).Reason!=null) continue;
                Add(new("PickUp",q.Quest,at,0,0),live!=null?82:61,live!=null?"взять":"проверить у NPC",40);
            }
        foreach(var mob in s.Units)
        {
            if(mob.OwnLoot && s.Slots>0 && mob.Pos.Distance(s.Pos)<40 && !Passage.Unsafe(s,mob.Pos))
                Add(new("Loot",0,mob.Pos,0,0),100,"своя добыча",80);
            else if(s.Slots>=2 && !s.Objective(mob) && s.ExperienceTarget(mob) && s.CanEngage(mob) &&
                planner.SafeContact(s,mob,travel))
                Add(new("Prey",0,mob.Pos,0,0),52-Math.Max(0,mob.Level-s.Level)*6,"бой по пути",23);
        }
        foreach(var shop in s.Camp?.Shops??[])
            if(shop.Vendor && (s.Slots<=3 || s.Bag?.Water<=4))
                Add(new("Vendor",0,shop.Pos,0,0),s.Slots<=1?100:82,s.Slots<=3?"разгрузка":"вода",80);
        Along=candidates.OrderByDescending(t=>t.Weight).ThenBy(t=>t.ExtraYards)
            .DistinctBy(t=>t.Stop.Key).Take(10).ToArray();
    }
}
