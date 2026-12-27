using System.Diagnostics;

// Each leaf fires at most once in a projection. Only fresh observations can
// remove a leaf from the next decomposition. No predicted journal is published.
internal enum TripKind { Accept, Gather, Hunt, Reward, Level, Supply, Profession }
internal readonly record struct TripSite(int Entry,Point At,bool Seen=false,string Origin="catalog")
{
    internal ulong Actor {get;init;}
    internal Point? Source {get;init;}
    internal double? FightSeconds {get;init;}
    internal double? RecoverSeconds {get;init;}
    internal double? Probability {get;init;}
    internal double Attempts=>Probability is >0 and <=1?1/Probability.Value:1;
    internal int KillXp {get;init;}
    internal bool Matches(TripSite other)=>Entry==other.Entry &&
        (Actor!=0 && other.Actor!=0?Actor==other.Actor:(Source??At).Distance(other.Source??other.At)<2);
}
internal sealed record TripLeaf(TripKind Kind,int Quest,int Needs,TripSite[] Sites,
    double Service,double Recovery=0,int BagCost=0,int Copper=0,double Xp=0,
    double Unlock=0,double Benefit=0,int Count=1,string Method="",bool Optional=false)
{
    internal int JournalChange=>Kind switch {TripKind.Accept=>1,TripKind.Reward=>-1,_=>0};
    internal bool Work=>Kind is TripKind.Gather or TripKind.Hunt;
    internal int Item {get;init;}
    internal bool NextStopOnly {get;init;}
    internal TripLeaf AtSite(TripSite site)=>!Work || site.Entry<=0 ? this :
        this with {Kind=TripKind.Hunt,Service=(site.FightSeconds??9)*site.Attempts,
            Recovery=(site.RecoverSeconds??3)*Count*site.Attempts,Xp=site.KillXp};
}
internal sealed record TripLeg(TripLeaf Leaf,TripSite Site,TripQuote Transport,double Search,double Seconds,int Credit);
internal sealed record TripBudget(int Expansions=384,int Milliseconds=180,int Measures=72,int Depth=14);
internal sealed record TripRequest(Snapshot Frame,TripLeaf[] Actions,TripMetric Metric,TripBudget Limits,
    int Primary=0,int Reserve=0,HomeInn? Inn=null,bool CanLeave=true)
{
    internal QuestEligibility? Rules {get;init;}
    internal long? Started {get;init;}
    internal TripRoute? Repair {get;init;}
}
internal sealed record TripRoute(TripLeg[] Stops,int Completed,int Rewards,int Copper,double Journey,
    double Search,double Service,double Recovery,double Xp,double Unlock,double Benefit)
{
    internal double Seconds=>Journey+Search+Service+Recovery;
    // Convert time and copper to equivalent XP. No price offsets a safety veto.
    internal double Utility=>Xp+Unlock+Benefit-TripUtility.Cost(Seconds,Copper);
    internal static readonly TripRoute Start=new([],0,0,0,0,0,0,0,0,0,0);
}
internal sealed record TripResult(TripRoute? Best,TripRoute? Alternative,int Expanded,int Repeats,int Measures,
    double Elapsed,string End,string[] Refusals)
{
    internal int Retained {get;init;}
    internal int[] Deferred {get;init;}=[];
}

internal static partial class TripSearch
{
    private readonly record struct Key(int Mask,Point At,int Money,string Kills);
    private static Key StateKey(TripRoute route,Point at)=>new(route.Completed,at,route.Copper,
        route.Stops.Any(l=>l.Leaf.Kind==TripKind.Hunt)?
            string.Join(',',route.Stops.Where(l=>l.Leaf.Kind==TripKind.Hunt && l.Site.Actor!=0)
                .Select(l=>l.Site.Actor).Distinct().Order()):"");
    private sealed record State(TripRoute Route,Point At,int Free,int Journal);
    private static bool Valid(TripPath p)=>p.Pass && double.IsFinite(p.Yards+p.Rise+p.WaterYards+p.Exposure) &&
        p.Yards>=0 && p.Rise>=0 && p.WaterYards>=0 && p.WaterYards<=p.Yards+.01 && p.Exposure>=0;
    private static bool Ready(TripLeaf leaf,int mask)=>(mask&leaf.Needs)==leaf.Needs;
    private static bool Active(TripLeaf[] actions,int mask,int i)=>(mask&(1<<i))==0 && Ready(actions[i],mask);
    private static bool Priced(TripLeaf a)=>a.Count>0 && a.Copper>=0 && a.BagCost>=0 &&
        double.IsFinite(a.Service+a.Recovery+a.Xp+a.Unlock+a.Benefit) && a.Service>=0 &&
        a.Recovery>=0 && a.Xp>=0 && a.Unlock>=0 && a.Benefit>=0;

    private static int Shared(TripLeaf[] actions,int mask,int i,TripSite site,out int bags)
    {
        var action=actions[i].AtSite(site);
        int effects=1<<i;
        bags=action.BagCost;
        if(!action.Work) return effects;
        for(int j=0;j<actions.Length;j++)
        {
            if(j==i || !Active(actions,mask,j) || !actions[j].Work) continue;
            var other=actions[j];
            if(other.Count>action.Count || other.Quest==action.Quest && action.Item==other.Item ||
                other.Sites.FirstOrDefault(site.Matches) is not {Entry:not 0} common) continue;
            // A kill and a guaranteed item can share one combat, even in
            // the same quest. Never guarantee a second random drop.
            if(other.AtSite(common).Kind!=action.Kind ||
                common.Entry>0 && other.Item>0 && common.Probability!=1) continue;
            // One shared interaction can affect different counters. Do not
            // multiply XP, coin revenue or the gain from killing a single mob.
            effects|=1<<j;
            bags+=other.BagCost;
        }
        return effects;
    }

    private static bool Better(TripRoute candidate,TripRoute? best,int required)
    {
        if(best==null) return true;
        bool full=(candidate.Completed&required)==required,old=(best.Completed&required)==required;
        if(full!=old) return full;
        // A partial projection with no terminal effect is a lead, not a
        // reward. Prefer a feasible way to deliver actual obligations.
        if(!full && candidate.Rewards!=best.Rewards) return candidate.Rewards>best.Rewards;
        return candidate.Utility>best.Utility+.00001 ||
            Math.Abs(candidate.Utility-best.Utility)<.00001 && candidate.Seconds<best.Seconds;
    }

    internal static TripResult Run(TripRequest request,CancellationToken cancel=default)
    {
        long began=request.Started??Stopwatch.GetTimestamp();
        double Elapsed()=>Stopwatch.GetElapsedTime(began).TotalMilliseconds;
        var s=request.Frame;
        var actions=request.Actions;
        var limits=request.Limits;
        int expanded=0,repeats=0,measures=0,required=0;
        string end="complete";
        HashSet<string> refusals=[];
        HashSet<int> blocked=[],unknown=[];
        void Reject(string why){if(refusals.Count<32) refusals.Add(why);}
        bool Budget()
        {
            cancel.ThrowIfCancellationRequested();
            if(end!="complete") return false;
            if(Elapsed()<limits.Milliseconds) return true;
            end="time";return false;
        }
        if(actions.Length>28 || actions.Any(a=>!Priced(a)) || request.Reserve<0 ||
            actions.Where(a=>a.Kind==TripKind.Reward).GroupBy(a=>a.Quest).Any(g=>g.Count()>1))
            throw new InvalidDataException("Invalid trip decomposition");
        int accepted=0,feasible=0;
        var conflicts=request.Rules==null?new int[actions.Length]:TripCompatibility.Exclusions(request.Rules,s,actions);
        var receivers=new int[actions.Length];
        for(int i=0;i<actions.Length;i++)
        {
            if(actions[i].Kind!=TripKind.Accept) continue;
            accepted|=1<<i;
            int target=Array.FindIndex(actions,a=>a.Quest==actions[i].Quest && a.Kind==TripKind.Reward);
            if(target>=0) receivers[i]=1<<target;
        }
        bool Deliverable(int mask)
        {
            for(int left=accepted&mask;left!=0;left&=left-1)
                if((mask&receivers[System.Numerics.BitOperations.TrailingZeroCount((uint)left)])==0) return false;
            return true;
        }
        for(int i=0;i<actions.Length;i++) if(!actions[i].Optional) required|=1<<i;
        int balance=Math.Max(0,(s.Camp?.Coins??0)-request.Reserve);
        Dictionary<(Point,Point),TripPath?> paths=[];
        TripPath? Measure(Point from,Point to)
        {
            if(!Budget()) return null;
            if(paths.TryGetValue((from,to),out var saved)) return saved;
            if(measures>=limits.Measures){end="measurements";return null;}
            measures++;
            var p=request.Metric(from,to);
            if(!Budget()) return null;
            if(p is {} value && value.Pass && !Valid(value)) p=null;
            return paths[(from,to)]=p;
        }
        Dictionary<(Point,Point,bool),TripQuote?> prices=[];
        TripQuote? Quote(Point from,Point to,bool first)
        {
            if(prices.TryGetValue((from,to,first),out var fare)) return fare;
            var path=Measure(from,to);
            if(!Budget()) return null;
            fare=TripTransport.Best(s with {Pos=from},to,path,Measure,request.Inn,
                !request.CanLeave,request.Reserve,groundOnly:!first);
            if(fare!=null && (!double.IsFinite(fare.Seconds) || fare.Seconds<0 || fare.Copper<0 ||
               fare.Mode is TripMode.Walk or TripMode.Mount or TripMode.Form &&
               (path is not {} actual || !Valid(actual)))) fare=null;
            if(fare==null) Reject(path?.Reason is {Length:>0} why?why:"unknown corridor");
            return prices[(from,to,first)]=fare;
        }

        if(request.Repair!=null && Repair(request,Quote,Budget,required,balance,conflicts,ref expanded) is {} local &&
            Budget()) return new(local,null,expanded,0,measures,Elapsed(),"reconnected",[..refusals])
                {Retained=local.Stops.Length-1};
        PriorityQueue<State,(int,double,int)> frontier=new();
        Dictionary<Key,double> bestAt=[];
        Dictionary<(TripKind,int,TripSite),TripRoute> alternatives=[];
        int order=0;
        frontier.Enqueue(new(TripRoute.Start,s.Pos,s.Slots,s.Journal?.Length??25),(0,0,order++));
        while(frontier.TryDequeue(out var node,out _) && Budget())
        {
            var route=node.Route;
            int mask=route.Completed;
            if(bestAt.TryGetValue(StateKey(route,node.At),out double better) && better>route.Utility+.00001)
                {repeats++;continue;}
            if(expanded>=limits.Expansions) {end="expansions";break;}
            expanded++;
            if(route.Stops.Length>=limits.Depth) {Reject("horizon");continue;}
            bool first=mask==0;
            for(int i=0;i<actions.Length && Budget();i++)
            {
                if(!Active(actions,mask,i)) continue;
                var task=actions[i];
                if(task.NextStopOnly && !first) continue;
                if((conflicts[i]&(mask|1<<i))!=0) {Reject("incompatible");continue;}
                if(task.Kind==TripKind.Reward && (s.Completed?.Contains(task.Quest)==true || s.Status(task.Quest)==Stage.Rewarded ||
                    s.Status(task.Quest)==Stage.Absent && !actions.Where((a,k)=>a.Quest==task.Quest &&
                        a.Kind==TripKind.Accept && (mask&(1<<k))!=0).Any()))
                    {Reject("no objective");continue;}
                if(node.Journal+task.JournalChange is <0 or >25) {Reject("journal");continue;}
                if((long)route.Copper+task.Copper>balance){Reject("funds");continue;}
                if(task.Sites.Length==0) Reject("no source");
                foreach(var site in task.Sites)
                {
                    if(!Budget()) break;
                    var leaf=task.AtSite(site);
                    if(!Priced(leaf)) {Reject("invalid price");continue;}
                    int effects=Shared(actions,mask,i,site,out int bags);
                    if(bags>0 && node.Free-bags<1){Reject("bags");continue;}
                    if(first && leaf.Work && request.Primary>0 && leaf.Quest!=request.Primary &&
                        !actions.Where((a,j)=>a.Work && a.Quest==request.Primary && (effects&(1<<j))!=0).Any())
                        continue;
                    var fare=Quote(node.At,site.At,first);
                    if(!Budget()) continue;
                    if(fare==null)
                    {
                        if(paths.GetValueOrDefault((node.At,site.At)) is {Pass:false}) blocked.Add(leaf.Quest);
                        else unknown.Add(leaf.Quest);
                        continue;
                    }
                    if((long)route.Copper+leaf.Copper+fare.Copper>balance){Reject("funds");continue;}
                    double survey=site.Seen?0:2;
                    double service=leaf.Service*leaf.Count;
                    var leg=new TripLeg(leaf,site,fare,survey,fare.Seconds+survey+service+leaf.Recovery,effects);
                    var next=Append(route,leg);
                    var start=next.Stops[0];
                    var key=(start.Leaf.Kind,start.Leaf.Quest,start.Site);
                    if(Deliverable(next.Completed))
                    {
                        feasible|=next.Completed;
                        if(Better(next,alternatives.GetValueOrDefault(key),required)) alternatives[key]=next;
                    }
                    var state=StateKey(next,site.At);
                    if(bestAt.TryGetValue(state,out double known) && known>=next.Utility-.00001) {repeats++;continue;}
                    bestAt[state]=next.Utility;
                    if(next.Completed==(1<<actions.Length)-1) continue;
                    int done=System.Numerics.BitOperations.PopCount((uint)next.Completed);
                    frontier.Enqueue(new(next,site.At,node.Free-bags,node.Journal+leaf.JournalChange),(-done,-next.Utility,order++));
                }
            }
        }
        cancel.ThrowIfCancellationRequested();
        if(end=="time") return new(null,null,expanded,repeats,measures,Elapsed(),end,[..refusals]);
        TripRoute? best=null,other=null;
        foreach(var route in alternatives.Values)
        {
            if(required==0 && route.Utility<=0) continue;
            if(Better(route,best,required)){other=best;best=route;}
            else if(Better(route,other,required)) other=route;
        }
        // Defer proven closures only. Incomplete search, unknown terrain
        // or a mere utility loss cannot suppress ordinary discovery.
        int[] denied=best!=null || end!="complete"?[]:actions
            .Where((a,i)=>a.Kind==TripKind.Accept && (feasible&(1<<i))==0 &&
                blocked.Contains(a.Quest) && !unknown.Contains(a.Quest))
            .Select(a=>a.Quest).Distinct().ToArray();
        return new(best,other,expanded,repeats,measures,Elapsed(),end,[..refusals.Order()]){Deferred=denied};
    }
}
