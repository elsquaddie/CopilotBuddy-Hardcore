// A changed source alters two edges. Keep the validated remaining method,
// reconnect to its first stop, and keep later legs by reference. A change
// of observations, currency, task identity, threats or map voids this path.
internal static partial class TripSearch
{
    private static bool SameGoal(TripLeaf a,TripLeaf b)=>a.Quest==b.Quest && a.Item==b.Item &&
        a.Needs==b.Needs && a.Count==b.Count && a.Kind==b.Kind && a.Work==b.Work;
    private static bool Equivalent(TripLeaf a,TripLeaf b)=>a with {Sites=b.Sites}==b;

    private static TripRoute Append(TripRoute route,TripLeg leg)
    {
        var leaf=leg.Leaf;
        var gain=leaf.Kind==TripKind.Hunt && leg.Site.Actor!=0 &&
            route.Stops.Any(prior=>prior.Leaf.Kind==TripKind.Hunt && prior.Site.Actor==leg.Site.Actor)?0:leaf.Xp;
        return new([..route.Stops,leg],route.Completed|leg.Credit,route.Rewards+(leaf.Kind==TripKind.Reward?1:0),
            checked(route.Copper+leaf.Copper+leg.Transport.Copper),route.Journey+leg.Transport.Seconds,
            route.Search+leg.Search,route.Service+leaf.Service*leaf.Count,route.Recovery+leaf.Recovery,
            route.Xp+gain,route.Unlock+leaf.Unlock,route.Benefit+leaf.Benefit);
    }

    private static TripRoute? Repair(TripRequest r,Func<Point,Point,bool,TripQuote?> quote,Func<bool> budget,
        int required,int funds,int[] conflicts,ref int expanded)
    {
        if(r.Repair is not {Stops.Length:>=2} prior || prior.Stops.Length>r.Limits.Depth ||
            !prior.Stops[0].Leaf.Work || (prior.Completed&required)!=required ||
            prior.Stops.Skip(1).Any(x=>x.Leaf.Kind is TripKind.Profession or TripKind.Supply or TripKind.Level))
            return null;
        var root=prior.Stops[0];
        int index=Array.FindIndex(r.Actions,a=>a.Work && a.Quest==root.Leaf.Quest && a.Item==root.Leaf.Item &&
            a.Needs==0 && a.Count==root.Leaf.Count);
        if(index<0 || r.Primary>0 && root.Leaf.Quest!=r.Primary) return null;
        TripRoute? chosen=null;
        foreach(var site in r.Actions[index].Sites)
        {
            if(!budget() || expanded>=r.Limits.Expansions) break;
            if(site.Matches(root.Site)) continue;
            expanded++;
            var current=r.Actions[index].AtSite(site);
            if(!Priced(current) || Shared(r.Actions,0,index,site,out int bags)!=root.Credit ||
                bags>0 && r.Frame.Slots-bags<1) continue;
            if(quote(r.Frame.Pos,site.At,true) is not {} first || !budget() || (long)first.Copper+current.Copper>funds) continue;
            double survey=site.Seen?0:2;
            var route=Append(TripRoute.Start,new(current,site,first,survey,
                first.Seconds+survey+current.Service*current.Count+current.Recovery,root.Credit));
            int journal=r.Frame.Journal?.Length??25;
            for(int j=1;j<prior.Stops.Length && budget();j++)
            {
                var old=prior.Stops[j];
                int at=Array.FindIndex(r.Actions,a=>SameGoal(a.AtSite(old.Site),old.Leaf) && a.Sites.Contains(old.Site));
                if(at<0 || !Active(r.Actions,route.Completed,at) || (conflicts[at]&(route.Completed|1<<at))!=0 ||
                    !Equivalent(r.Actions[at].AtSite(old.Site),old.Leaf) ||
                    Shared(r.Actions,route.Completed,at,old.Site,out var more)!=old.Credit) break;
                bags+=more;journal+=old.Leaf.JournalChange;
                if(bags>0 && r.Frame.Slots-bags<1 || journal is <0 or >25) break;
                var leg=old;
                if(j==1)
                {
                    if(quote(site.At,old.Site.At,false) is not {} connection) break;
                    leg=old with {Transport=connection,Seconds=old.Seconds-old.Transport.Seconds+connection.Seconds};
                }
                if((long)route.Copper+leg.Transport.Copper+leg.Leaf.Copper>funds) break;
                route=Append(route,leg);
            }
            if(route.Stops.Length==prior.Stops.Length && route.Completed==prior.Completed && Better(route,chosen,required))
                chosen=route;
        }
        return chosen;
    }
}
