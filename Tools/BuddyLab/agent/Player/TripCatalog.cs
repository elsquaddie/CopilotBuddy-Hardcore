using System.Collections.Concurrent;
using System.Text.Json;

// Map facts last for the immutable offline dataset. A live match belongs to
// one Snapshot only, and never turns a stale coordinate into a command.
[Flags]
internal enum TripOrigin { None=0,World=1,Profile=2,Frame=4 }
internal sealed record TripLead(Contact At,bool Return,TripOrigin Origin,bool Optional);
internal sealed record TripSurvey(long Seq,int Map,int Quest,Point? At,TripOrigin Origin,
    int Nearby,int Strong,string Reason,TripPath? Route=null);
// This is the static list price, never a verified board or a payable fare.
internal sealed record TripFlightHint(int From,int To,int Price,int Yards);

internal sealed record TripQuest(int Map,QuestEligibility.Rule Rule,int[] Previous,int[] Next,
    TripLead[] Leads,QuestPart[] Work)
{
    internal Contact[] Starts {get;}=Leads.Where(x=>!x.Return).Select(x=>x.At).ToArray();
    internal Contact[] Ends {get;}=Leads.Where(x=>x.Return).Select(x=>x.At).ToArray();
    internal bool Delivery=>Rule.Delivery && Work.Length==0;
    internal int? Xp(int level)=>CampaignExperience.Forecast(Rule.Id,level);
}

// Load XML, SQL and tables explicitly, outside the decision loop. A partial
// load is never published. Find only joins pre-indexed, in-memory relations
// for one quest on one map. Unknown and not-yet-loaded maps have no opinion.
internal static class TripCatalog
{
    private sealed class Relations
    {
        internal readonly QuestEligibility Rules=QuestEligibility.Load();
        internal readonly ILookup<int,(int Quest,int Entry,bool Return)> Links=
            WorldCompiler.QuestLinks().ToLookup(x=>x.Quest);
        internal readonly ILookup<int,QuestPart> Work;
        internal readonly ILookup<int,int> Next,Items;
        internal readonly ILookup<(int Map,int Node),TripFlightHint> Flights=FlightIndex();
        internal readonly Dictionary<(int,int),double> Rates=[];

        internal Relations()
        {
            CampaignExperience.WarmRewards();
            if(File.Exists(WorldCompiler.TrialFile))
            {
                using var tables=File.OpenRead(WorldCompiler.TrialFile);
                if(JsonSerializer.Deserialize<TrialTables>(tables) is {} trials)
                {
                    var drops=trials.Drops.Where(d=>d.Chance is >0 and <=100).ToLookup(d=>d.Loot);
                    foreach(var mob in trials.Mobs.Where(m=>m.Loot>0))
                    foreach(var item in drops[mob.Loot].GroupBy(d=>d.Item))
                        Rates[(mob.Entry,item.Key)]=item.Max(d=>d.Chance)/100d;
                }
            }
            using var file=File.OpenRead(AreaIndex.Objectives);
            Work=(JsonSerializer.Deserialize<QuestPart[]>(file)??throw new InvalidDataException("Missing objectives"))
                .ToLookup(w=>w.Quest);
            // Negative links require an active predecessor, not its reward.
            // RewardNext adds a lead, never a new eligibility requirement.
            Next=Rules.Rules.SelectMany(q=>Rules.Prerequisites(q.Id).Where(id=>id>0)
                .Select(id=>(Before:id,After:q.Id)))
                .Concat(Rules.Rules.Where(q=>q.RewardNext>0).Select(q=>(Before:q.Id,After:q.RewardNext)))
                .Distinct().ToLookup(x=>x.Before,x=>x.After);
            Items=Rules.Rules.Where(q=>q.StartItem>0).ToLookup(q=>q.StartItem,q=>q.Id);
        }

        private static ILookup<(int,int),TripFlightHint> FlightIndex()
        {
            // Warm both existing zone and station indexes here, not on a tick.
            _=LocalServiceCatalog.At(0,0);
            var stations=LocalServiceCatalog.Sites.Where(p=>p.Node>0).ToDictionary(p=>p.Node,p=>p.Map);
            var file=Path.Combine(AreaIndex.Folder,"local-flights.json");
            var links=File.Exists(file)?JsonSerializer.Deserialize<TripFlightHint[]>(File.ReadAllBytes(file))??[]:[];
            return links.Where(f=>f.Price>0 && f.Yards>0 && f.From!=f.To &&
                stations.TryGetValue(f.From,out int map) && stations.TryGetValue(f.To,out int other) && map==other)
                .ToLookup(f=>(stations[f.From],f.From));
        }
    }

    private sealed class District(int map,AreaIndex area,Relations graph)
    {
        private readonly ILookup<int,Listing> profiles=QuestCatalog.Known(map).ToLookup(c=>c.Quest);
        private readonly ConcurrentDictionary<int,TripQuest> cache=new();
        internal AreaIndex Area=>area;

        internal TripQuest? Find(int id)=>graph.Rules.Find(id)==null?null:cache.GetOrAdd(id,Bind);

        private TripQuest Bind(int id)
        {
            Dictionary<(Contact At,bool Return),TripLead> leads=[];
            foreach(var link in graph.Links[id])
            foreach(var spawn in area.Sources(link.Entry))
            {
                var site=new Contact(Math.Abs(link.Entry),link.Entry<0,spawn.Pos);
                leads[(site,link.Return)]=new(site,link.Return,TripOrigin.World,spawn.Optional);
            }
            void Profile(Contact? at,bool hand)
            {
                if(at==null) return;
                var existing=leads.GetValueOrDefault((at,hand));
                leads[(at,hand)]=new(at,hand,TripOrigin.Profile|(existing?.Origin??0),existing?.Optional??false);
            }
            foreach(var p in profiles[id])
            {
                Profile(p.Start,false);
                Profile(p.End,true);
            }
            return new(map,graph.Rules.Find(id)!,graph.Rules.Prerequisites(id).Distinct().Order().ToArray(),
                graph.Next[id].Order().ToArray(),leads.Values.ToArray(),graph.Work[id].ToArray());
        }
    }

    private static readonly Lazy<Relations> graph=new(()=>new());
    private static readonly ConcurrentDictionary<int,District> maps=new();
    internal static void Warm(int map,AreaIndex? area=null)
    {
        if(map<0) throw new ArgumentOutOfRangeException(nameof(map));
        if(area==null && !File.Exists(AreaIndex.PathFor(map))) return;
        maps.GetOrAdd(map,id=>new(id,area??AreaIndex.Load(id),graph.Value));
    }

    internal static TripQuest? Find(int map,int quest)=>maps.TryGetValue(map,out var district)?district.Find(quest):null;
    internal static double? DropRate(int entry,int item)=>graph.IsValueCreated &&
        graph.Value.Rates.TryGetValue((entry,item),out double rate)?rate:null;

    // A shared start item is a lead for investigation only. Never transfer
    // the live state or pickup provider of one quest to another.
    internal static IEnumerable<int> StartsWith(int item)=>graph.IsValueCreated?graph.Value.Items[item]:[];
    internal static IEnumerable<LocalSite> Services(int map,int zone)=>
        maps.ContainsKey(map)?LocalServiceCatalog.At(map,zone):[];
    internal static IEnumerable<TripFlightHint> Flights(int map,int node)=>
        maps.ContainsKey(map)?graph.Value.Flights[(map,node)]:[];

    // The journal replaces template objectives when it has current data.
    // AreaIndex groups signed sources and overlays nearby visible actors.
    internal static IEnumerable<Region> Areas(Snapshot s,int quest,float radius)
    {
        if(!QuestAgenda.FreshJournal(s) || Find(s.Map,quest) is not {} q ||
            s.Status(quest) is Stage.Ready or Stage.Rewarded or Stage.Failed) return [];
        var work=s.Status(quest)==Stage.Active?s.Work??[]:q.Work;
        return work.Where(w=>w.Quest==quest && w.Current<w.Need)
            .SelectMany(w=>maps[s.Map].Area.Rank(w,s.Pos,s.Level,s.GroupMask,radius,s.Units,p=>Pilot.Inside(s.Map,p)));
    }

    internal static IEnumerable<TripSurvey> Survey(Snapshot s,int quest,bool hand,TripMetric? measure=null)
    {
        var leads=Find(s.Map,quest)?.Leads.Where(l=>l.Return==hand).ToArray();
        if(leads is not {Length:>0})
        {
            yield return new(s.Seq,s.Map,quest,null,TripOrigin.None,0,0,leads==null?"unknown":"no-source");
            yield break;
        }
        foreach(var lead in leads) yield return Observe(s,quest,lead,measure);
    }

    private static TripSurvey Observe(Snapshot s,int quest,TripLead lead,TripMetric? measure)
    {
        var at=lead.At;
        // Use the same bounded identity search as LocalSite.Visible. Even a
        // stationary provider may be offset relative to the installed world.
        var seen=(s.Sources??[]).Where(c=>c.Id!=0 && at.Matches(c) &&
            c.Pos.Distance(at.Pos)<=35).Take(2).ToArray();
        bool fresh=QuestAgenda.FreshJournal(s);
        var live=fresh && seen is [var one] && s.Sources!.Count(c=>c.Id==one.Id)==1?one:null;
        var target=live?.Pos??at.Pos;
        var origin=live==null?lead.Origin:lead.Origin|TripOrigin.Frame;
        var (nearby,strong)=Neighbors(s,target,fresh);
        string? reason=!fresh?"stale":lead.Return
            ?(s.CanTurnIn(quest)?null:"not-ready"):graph.Value.Rules.Reject(s,quest);
        reason??=QuestApproach.Assess(s,target).Reason;
        var path=reason==null?measure?.Invoke(s.Pos,target):null;
        if(reason==null && measure!=null && path is not {Pass:true})
            reason=path?.Reason is {Length:>0} why?why:path==null?"unknown-route":"blocked";
        reason??=live==null?(seen.Length>0?"ambiguous":"unseen"):
            (lead.Return?!live.TurnIn:!live.Available || live.Unavailable)?"unavailable":
            !live.Reach?"approach":"inspect";
        return new(s.Seq,s.Map,quest,target,origin,nearby,strong,reason,path);
    }

    private static (int Nearby,int Strong) Neighbors(Snapshot s,Point target,bool fresh)
    {
        const int radius=45;
        var units=fresh?s.Units.Where(u=>u.Pos.Distance(target)<radius).ToArray():[];
        var remaining=maps[s.Map].Area.Around(target,radius).Where(p=>p.Hostile(s.GroupMask)).ToList();
        // A single actor can replace at most one spawn estimate in a pack.
        foreach(var unit in units)
        {
            var closest=remaining.Where(p=>p.Entry==unit.Entry && unit.Pos.Distance(p.Pos)<15)
                .OrderBy(p=>unit.Pos.Distance(p.Pos)).FirstOrDefault();
            if(closest.Entry>0) remaining.Remove(closest);
        }
        var guards=units.Where(u=>!u.Dead && (u.Hostile || u.Attacker)).ToArray();
        return (guards.Length+remaining.Count,guards.Count(u=>u.Elite || u.Level>s.Level+1)+
            remaining.Count(p=>p.Elite || p.High>s.Level+1));
    }
}
