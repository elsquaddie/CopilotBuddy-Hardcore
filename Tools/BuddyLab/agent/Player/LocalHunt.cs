using System.Text.Json;

// Utilities are equivalent seconds saved. Only tactical screening and the
// executor can authorize a cast. A GUID contributes at most one fight.
internal sealed class LocalHunt
{
    private const int CandidateLimit=16,Shortlist=3;
    internal sealed record Option(Actor Mob,int Quest,bool Shot,double Value,EncounterCost Cost,
        double Risk,string Basis,int Credits)
    {
        internal double Seconds=>Cost.Seconds;
        internal double Score=>Value-Seconds-12*Risk;
    }

    private readonly EncounterRoutes routes=new();
    internal int RouteQueries=>routes.Queries;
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

    private static (double value,string basis) Benefit(Snapshot s,Actor u,QuestPart[] credits)
    {
        double value=u.Experience?CampaignExperience.KillXp(s.Level,u.Level)*.10:0;
        List<string> basis=[];
        foreach(var part in credits)
        {
            double chance=1;
            if(part.Item!=0)
            {
                bool known=drops.Value.TryGetValue((u.Entry,part.Item),out chance);
                if(!known) chance=.25;
                basis.Add(known?$"index={chance:F2}":"unknown-drop=.25");
            }
            else basis.Add("kill");
            bool finish=part.Need-part.Current==1 && QuestRanking.NearbyFinish(s,part.Quest);
            value+=chance*(14+(finish?9:0));
        }
        return (value,credits.Length==0?"xp":string.Join("+",basis));
    }

    private static Option? Estimate(Snapshot s,Actor u,int primary,CombatExperience memory,
        bool canDivert,bool approach,QuestPart[] credits,int[] allowed,bool objective)
    {
        int quest=allowed.Contains(primary) && credits.Any(p=>p.Quest==primary)?primary:
            credits.FirstOrDefault(p=>allowed.Contains(p.Quest))?.Quest??0;
        if(quest==0 && objective || !canDivert && quest!=primary) return null;
        double distance=s.Pos.Distance(u.Pos);
        bool shot=u.Sight && distance<=s.OpeningRange && s.CanEngage(u) && s.CanPullGroup(u);
        if(!shot && (!approach || !s.CanPosition(u))) return null;
        var f=BattleForecast.Estimate(s,u,memory);
        if(BattleForecast.Refuse(s,u,f)!=null) return null;
        var (value,basis)=Benefit(s,u,credits);
        double rest=EncounterCost.RecoverySeconds(s,f);
        // The observed site bounds travel until the fight supplies a real body.
        // Never charge the short casting stride a second time on the loot leg.
        double stride=Math.Max(0,distance-s.OpeningRange);
        var cost=new EncounterCost(BattleForecast.ExpectedDuration(s,u,f),rest,shot?0:u.Sight?.5:2,stride,distance-stride,0);
        return new(u,quest,shot,value,cost,f.Risk,basis,credits.Length);
    }

    private Option? Price(Snapshot s,Option option,int primary,Point? resume)
    {
        var body=option.Mob.Pos;
        double yards=routes.Yards(s.Pos,body);
        if(!double.IsFinite(yards)) return null;
        double back=option.Quest==primary?0:EncounterCost.RoutedReturn(s.Pos,body,resume,routes.Yards);
        if(!double.IsFinite(back)) return null;
        var cost=option.Cost with {PickupYards=yards-option.Cost.ApproachYards,ExtraReturnYards=back};
        var priced=option with {Cost=cost};
        // An uphill interruption must pay for the whole measured cycle.
        return primary!=0 && option.Quest!=primary && option.Mob.Level>s.Level+1 && priced.Score<=0 ? null : priced;
    }

    // A low-level primary can still be shot from the current, verified floor
    // when the enemy has no mapped support and there is no second valid shot.
    // No approach, diversion or item credit is inferred from that uncertainty.
    private static bool UnmappedShot(Snapshot s,Option option,int primary,Terrain? floor)
    {
        if(s.Level>=Snapshot.SoloHuntStart || primary<=0 || option.Quest!=primary ||
            !option.Shot || floor==null || s.Moving || s.Combat || s.Casting || s.LinkRecovering ||
            s.Units.Any(u=>u.Attacker && !u.Dead)) return false;
        try {floor.Ground(s.Pos);} catch(InvalidDataException){return false;}
        try {floor.Ground(option.Mob.Pos);return false;} catch(InvalidDataException){return true;}
    }

    internal Option[] Rank(Snapshot s,IEnumerable<Actor> pool,int[] work,int primary,
        Point? goal,CombatExperience memory,Terrain? floor,bool canDivert,bool approach,ulong prepared)
    {
        if(map!=s.Map || s.Time<keepUntil-2)
        {
            map=s.Map;
            incumbent=0;
        }
        routes.Begin(floor,s.Time);
        var pending=WorkEvidence.Pending(s);
        var scene=s with {Work=pending};
        var candidates=pool.DistinctBy(u=>u.Id).OrderBy(u=>s.Pos.Distance(u.Pos)).ThenBy(u=>u.Id)
            .Take(CandidateLimit).Select(u=>Estimate(scene,u,primary,memory,canDivert,approach,
                pending.Where(p=>p.Creatures.Contains(u.Entry)).ToArray(),work,s.Objective(u)))
            .OfType<Option>().ToArray();
        var resume=candidates.FirstOrDefault(o=>o.Quest==primary && primary>0 &&
            double.IsFinite(routes.Yards(s.Pos,o.Mob.Pos)))?.Mob.Pos??goal;
        double switchCost=prepared!=0 && s.Vitals?.Skills.FirstOrDefault(k=>k.Base==5176) is {} wrath ?
            BattleForecast.CastTime(wrath):0;
        double Score(Option o)=>o.Score+(o.Mob.Id==prepared ? switchCost :
            o.Mob.Id==incumbent && s.Time<keepUntil && !FieldProgress.Dropped(s) ? .3 : 0);
        IOrderedEnumerable<Option> Best(IEnumerable<Option> options)=>options.OrderByDescending(Score)
            .ThenBy(o=>o.Seconds).ThenBy(o=>o.Mob.Id);

        // An unmeasured route can only get more expensive. Continue beyond the
        // first three when a route fails or a real detour can change the order.
        // At most 16 outbound, 16 directed return and one shared reference path.
        Option[] ranked=[];
        foreach(var candidate in Best(candidates))
        {
            if(ranked.Length==Shortlist && Score(candidate)<Score(ranked[^1])) break;
            if(Price(s,candidate,primary,resume) is not {} priced) continue;
            ranked=Best(ranked.Append(priced)).Take(Shortlist).ToArray();
        }
        if(ranked.Length==0 && candidates is [var lone] && UnmappedShot(s,lone,primary,floor))
        {
            var kills=pending.Where(p=>p.Item==0 && p.Creatures.Contains(lone.Mob.Entry)).ToArray();
            var (value,_)=Benefit(scene,lone.Mob,kills);
            ranked=[lone with {Basis="shot-only/body-unknown",Value=value,Credits=kills.Length}];
        }
        if(ranked.Length>0 && incumbent!=ranked[0].Mob.Id)
        {
            incumbent=ranked[0].Mob.Id;
            keepUntil=s.Time+2;
        }
        return ranked;
    }

    // A model may compare a reserved approach with the current shot.
    // Only like-for-like, no-more-expensive proposals can change the winner.
    internal static bool EquivalentShot(Option winner,Option candidate)=>
        winner.Shot && candidate.Shot && winner.Quest==candidate.Quest &&
        candidate.Value>=winner.Value && candidate.Credits>=winner.Credits &&
        candidate.Seconds<=winner.Seconds && candidate.Risk<=winner.Risk &&
        candidate.Score>=winner.Score;

    internal static string Explain(Option winner,Option? other)
    {
        string alternative=other==null?"none":$"{other.Mob.Id} dt={winner.Seconds-other.Seconds:F1}s dv={winner.Value-other.Value:F1}s";
        var c=winner.Cost;
        return $"local {winner.Mob.Id} {winner.Basis} seconds={winner.Seconds:F1} risk={winner.Risk:F2} "+
            $"fight={c.Fighting:F1}s recovery={c.Recovery:F1}s approach={c.ApproachYards:F1}yd "+
            $"pickup={c.PickupYards:F1}yd return+={c.ExtraReturnYards:F1}yd alt={alternative} resume=loot/contact-loss";
    }
}
