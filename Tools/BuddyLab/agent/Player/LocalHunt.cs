using System.Text.Json;

// Only order candidates after tactical screening. Utilities are equivalent
// seconds saved, never permission to cast. The navmesh cache stores distance
// only. Ownership, sight, forecast, patrol and exit are fresh on every pulse.
internal sealed class LocalHunt
{
    internal sealed record Option(Actor Mob,int Quest,bool Shot,double Value,double Seconds,double Risk,string Basis)
    {
        internal double Score=>Value-Seconds-12*Risk;
    }
    private readonly Dictionary<ulong,(Point from,Point to,double until,double yards)> lengths=[];
    private int map=-1;
    private ulong incumbent;
    private double keepUntil;

    // The field index contains only independent quest drops. Missing, grouped
    // and ambiguous entries carry a conservative prior, never certain credit.
    private static readonly Lazy<Dictionary<(int,int),double>> drops=new(ReadDrops);
    private static Dictionary<(int,int),double> ReadDrops()
    {
        try
        {
            using var input=File.OpenRead(WorldCompiler.TrialFile);
            var tables=JsonSerializer.Deserialize<TrialTables>(input);
            if(tables is not {Mobs:not null,Drops:not null}) return [];
            var rates=tables.Drops.Where(d=>d.Chance is >0 and <=100).ToLookup(d=>d.Loot);
            return tables.Mobs.SelectMany(m=>rates[m.Loot],(m,d)=>(m.Entry,d.Item,d.Chance))
                .GroupBy(x=>(x.Entry,x.Item)).ToDictionary(g=>g.Key,g=>g.Min(x=>x.Chance)/100.0);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException)
        {return [];}
    }

    private static (double value,string basis) Benefit(Snapshot s,Actor u,int[] work)
    {
        double value=u.Experience?CampaignExperience.KillXp(s.Level,u.Level)*.10:0;
        string basis="kill";
        foreach(var part in s.Work!.Where(p=>p.Current<p.Need && p.Creatures.Contains(u.Entry) &&
            work.Contains(p.Quest) && s.Status(p.Quest)==Stage.Active && !s.CanTurnIn(p.Quest))
            .DistinctBy(p=>(p.Quest,p.Item,p.Need)))
        {
            double chance=1;
            if(part.Item!=0)
            {
                bool known=drops.Value.TryGetValue((u.Entry,part.Item),out chance);
                if(!known) chance=.25;
                basis=known?$"index={chance:F2}":"unknown-drop=.25";
            }
            bool finish=part.Need-part.Current==1 && QuestRanking.NearbyFinish(s,part.Quest);
            value+=chance*(14+(finish?9:0));
        }
        return (value,basis);
    }

    private static Option? Evaluate(Snapshot s,Actor u,int[] work,int primary,Point? resume,
        CombatExperience memory,bool canDivert,bool approach)
    {
        int quest=s.Wants(primary,u.Entry) && work.Contains(primary)?primary:IntentPlanner.For(u,s,work);
        if(quest==0 && s.Objective(u) || !canDivert && quest!=primary) return null;
        bool shot=u.Sight && u.Pos.Distance(s.Pos)<=s.OpeningRange && s.CanEngage(u) && s.CanPullGroup(u);
        if(!shot && !approach) return null;
        var f=BattleForecast.Estimate(s,u,memory);
        if(BattleForecast.Refuse(s,u,f)!=null) return null;
        var (value,basis)=Benefit(s,u,work);
        double distance=s.Pos.Distance(u.Pos);
        // Use the observed site as the outer bound for the drop. The real
        // corpse location replaces it after combat. A detour incurs only
        // additional travel away from the next useful position.
        double back=resume is Point goal && quest!=primary?
            Math.Max(0,goal.Distance(u.Pos)-goal.Distance(s.Pos)):0;
        double rest=Math.Max(f.DamagePct*.12,15.0*f.Mana/s.Vitals!.Max);
        double seconds=f.Seconds+2+rest+(distance+back)/7+(shot?0:u.Sight?.5:2);
        var choice=new Option(u,quest,shot,value,seconds,f.Risk,basis);
        // A speculative uphill interruption must pay for its full cycle.
        // This says nothing about eligibility of an unseen primary target.
        return primary!=0 && quest!=primary && u.Level>s.Level+1 && choice.Score<=0 ? null : choice;
    }

    private double Extra(Snapshot s,Actor u,Terrain? floor)
    {
        if(floor==null) return 0;
        if(!lengths.TryGetValue(u.Id,out var cached) || cached.until<s.Time ||
            cached.from.Flat(s.Pos)>2 || cached.to.Flat(u.Pos)>2)
        {
            double yards;
            try {yards=floor.Route(s.Pos,u.Pos,false).Yards;}
            catch(InvalidDataException){yards=double.PositiveInfinity;}
            if(lengths.Count>=32) lengths.Clear();
            lengths[u.Id]=cached=(s.Pos,u.Pos,s.Time+1,yards);
        }
        return Math.Max(0,cached.yards-cached.from.Distance(cached.to))/7;
    }

    internal Option[] Rank(Snapshot s,IEnumerable<Actor> pool,int[] work,int primary,
        Point? goal,CombatExperience memory,Terrain? floor,bool canDivert,bool approach,ulong prepared)
    {
        if(map!=s.Map || s.Time<keepUntil-2)
        {
            map=s.Map;lengths.Clear();incumbent=0;
        }
        var candidates=pool.DistinctBy(u=>u.Id).OrderBy(u=>s.Pos.Distance(u.Pos)).ThenBy(u=>u.Id).Take(16).ToArray();
        var resume=candidates.FirstOrDefault(u=>s.Wants(primary,u.Entry))?.Pos??goal;
        var best=candidates.Select(u=>Evaluate(s,u,work,primary,resume,memory,canDivert,approach))
            .OfType<Option>().OrderByDescending(o=>o.Score).ThenBy(o=>o.Mob.Id).Take(3);
        double Bias(Option o)=>o.Mob.Id==prepared ? .5 :
            o.Mob.Id==incumbent && s.Time<keepUntil && !FieldProgress.Dropped(s) ? .3 : 0;
        var ranked=best.Select(o=>o with {Seconds=o.Seconds+Extra(s,o.Mob,floor)})
            .Where(o=>double.IsFinite(o.Seconds))
            .OrderByDescending(o=>o.Score+Bias(o)).ThenBy(o=>o.Seconds).ThenBy(o=>o.Mob.Id).ToArray();
        if(ranked.Length>0 && incumbent!=ranked[0].Mob.Id)
        {
            incumbent=ranked[0].Mob.Id;
            keepUntil=s.Time+2;
        }
        return ranked;
    }

    internal static string Explain(Option winner,Option? other)
    {
        string alternative=other==null?"none":$"{other.Mob.Id} dt={winner.Seconds-other.Seconds:F1}s dv={winner.Value-other.Value:F1}s";
        return $"local {winner.Mob.Id} {winner.Basis} seconds={winner.Seconds:F1} risk={winner.Risk:F2} alt={alternative} resume=loot/contact-loss";
    }
}
