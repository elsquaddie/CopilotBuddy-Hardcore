// Reverse index avoids expanding millions of reference-table combinations.
// These are catalog hints only. Object type or a drop row cannot authorize
// interaction with a locked/quest/occupied node or another player's loot.
internal sealed class TradeLoot
{
    private const int MaxReferences=6;
    internal sealed record Edge(TradeOrigin? Kind,int Entry,int Item,int Reference,int Min,int Max,
        double? Chance,int? Skill=null,int? Required=null,int? Input=null);
    private readonly ILookup<int,Edge> byItem,parents;
    private readonly ILookup<int,TradeSource> vendors;

    internal TradeLoot(IEnumerable<Edge> rows,IEnumerable<TradeSource> offers)
    {
        var links=rows.ToArray();
        byItem=links.Where(x=>x.Reference==0).ToLookup(x=>x.Item);
        parents=links.Where(x=>x.Reference>0).ToLookup(x=>x.Reference);
        vendors=offers.ToLookup(x=>x.Item);
    }

    internal IReadOnlyList<TradeSource> For(int item)
    {
        if(item<=0) return [];
        HashSet<TradeSource> result=[..vendors[item]];
        HashSet<int> ancestors=[];
        void Visit(Edge row,int min,int max,double? chance)
        {
            if(row.Kind is { } kind)
            {
                result.Add(new(kind,row.Entry,item,min,max,Chance:chance,Skill:row.Skill,Required:row.Required,Input:row.Input));
                return;
            }
            if(ancestors.Count>=MaxReferences || !ancestors.Add(row.Entry)) return;
            foreach(var next in parents[row.Entry])
            {
                // Referenced rows may be drawn repeatedly. Min and Max are
                // per draw, never a promise of success on all draws.
                Visit(next,min,max,next.Max==1?chance*next.Chance:null);
            }
            ancestors.Remove(row.Entry);
        }
        foreach(var edge in byItem[item]) Visit(edge,edge.Min,edge.Max,edge.Chance);
        return result.ToArray();
    }
}
