// Regional data is loaded off the control thread. Live positions and temporary
// hazards belong to a map and are discarded on zone transfers between maps.
internal sealed class HuntingGrounds
{
    private readonly Dictionary<ulong,(Actor view,double time)> seen=[];
    private readonly List<(Point pos,double until)> hazards=[];
    private Task<AreaIndex>? index;
    private int map=-1;
    private double next;
    private Goal[] cached=[];
    private string journal="";

    public void Observe(Snapshot s)
    {
        if(s.Work==null || s.Guarding || s.Returning) return;
        if(map!=s.Map)
        {
            map=s.Map;
            seen.Clear();
            hazards.Clear();
            cached=[];
            next=0;
            int current=map;
            index=Task.Run(()=>AreaIndex.Load(current));
        }
        hazards.RemoveAll(h=>h.until<s.Time);
        foreach(var id in seen.Where(kv=>s.Time-kv.Value.time>90).Select(kv=>kv.Key).ToArray()) seen.Remove(id);
        foreach(var u in s.Units)
        {
            if(u.Dead) seen.Remove(u.Id);
            else if(u.Level>0 && (u.Hostile || u.Free || u.Attacker)) seen[u.Id]=(u,s.Time);
        }
    }
    public void Avoid(Point point,double until)
    {
        hazards.Add((point,until));
        next=0;
    }
    public bool Unsafe(Point point,double time)=>hazards.Any(h=>time<h.until && h.pos.Flat(point)<68);
    public IEnumerable<Goal> Areas(Snapshot s,QuestPart[] tasks,int[] unfinished)
    {
        if(index==null || !index.IsCompleted) return [];
        string state=s.Level+"/"+string.Join(';',tasks.Select(t=>$"{t.Quest}/{t.Item}/{t.Current}"));
        if(s.Time>=next || state!=journal)
        {
            var memory=seen.Values.Select(x=>x.view).ToArray();
            var options=new List<Goal>();
            foreach(var part in tasks.Where(t=>unfinished.Contains(t.Quest)))
            {
                int id=part.Item!=0?part.Item:part.Creatures.Length>0?-part.Creatures[0]:-part.Objects[0];
                string key=$"area{s.Map}/{part.Quest}/{id}/";
                var selected=index.GetAwaiter().GetResult().Rank(part,s.Pos,s.Level,s.GroupMask,1800,memory,
                    p=>!Unsafe(p,s.Time)).OrderBy(x=>x.Score).Take(20).ToArray();
                foreach(var area in selected)
                    options.Add(new(Job.Search,part.Quest,area.Point,0,key+area.Key,5,area.Bias));
                // Fall back only for entries with no spawn data, never to override a risk exclusion.
                if(selected.Length==0 && !index.Result.HasSources(part))
                    for(int i=0;i<part.Sites.Length;i++)
                        options.Add(new(Job.Search,part.Quest,part.Sites[i],0,key+"profile"+i,5,35));
            }
            next=s.Time+1.5;
            journal=state;
            cached=options.ToArray();
        }
        return cached.Where(g=>!Unsafe(g.Target,s.Time) && !s.Units.Any(u=>u.Hostile && !u.Dead &&
            u.Pos.Flat(g.Target)<Passage.Buffer(u)));
    }
}
