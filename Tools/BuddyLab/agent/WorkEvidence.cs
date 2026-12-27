internal sealed record ObjectiveSpec(int Quest,int Item,int Need,int[] Creatures,int[] Objects,
    Point[] Sites,int? SiteMap=null);

// An item identifies its own objective and can have several sources. Two
// kill counters of equal size cannot be assigned to different NPCs by order.
internal static class WorkEvidence
{
    internal static ObjectiveSpec[] Catalog(ObjectiveSpec[] profile,QuestPart[] data)
    {
        var indexed=data.Where(p=>p.Item>0).ToLookup(p=>(p.Quest,p.Item,p.Need));
        var locations=profile.ToLookup(p=>(p.Quest,p.Item,p.Need));
        var selected=profile.Where(p=>p.Item==0 || !indexed.Contains((p.Quest,p.Item,p.Need))).ToList();
        foreach(var group in indexed)
        {
            var (quest,item,need)=group.Key;
            var creatures=group.SelectMany(p=>p.Creatures).Distinct().Order().ToArray();
            var objects=group.SelectMany(p=>p.Objects).Distinct().Order().ToArray();
            if(!locations.Contains(group.Key)) selected.Add(new(quest,item,need,creatures,objects,[]));
            foreach(var spec in locations[group.Key]) selected.Add(spec with {Creatures=creatures,Objects=objects});
        }
        // The client marks monster counters explicitly. Only a second
        // non-item objective can make a simple kill of the same size ambiguous.
        var known=selected.Where(t=>t.Item==0).Select(t=>(t.Quest,t.Need)).ToHashSet();
        foreach(var part in QuestPart.SimpleKills(data.Where(p=>p.Item==0)))
            if(!known.Contains((part.Quest,part.Need)))
                selected.Add(new(part.Quest,0,part.Need,part.Creatures,[],[]));
        return selected.ToArray();
    }

    internal static IEnumerable<QuestPart> Resolve(ObjectiveSpec[] candidates,Objective[] counts,
        IReadOnlyDictionary<int,int> inventory,int map)
    {
        foreach(var group in candidates.GroupBy(p=>(p.Quest,p.Item,p.Need)))
        {
            var (quest,item,need)=group.Key;
            var matches=counts.Where(c=>c.Id==quest && c.Need==need && c.Monster==(item==0)).ToArray();
            if(matches.Length==0 || matches.All(c=>c.Current>=need)) continue;
            var creatures=group.SelectMany(p=>p.Creatures).Distinct().Order().ToArray();
            var objects=group.SelectMany(p=>p.Objects).Distinct().Order().ToArray();
            int current;
            if(item==0)
            {
                if(matches.Length!=1 || creatures.Length!=1 || objects.Length!=0) continue;
                current=matches[0].Current;
            }
            else
            {
                current=inventory.GetValueOrDefault(item);
                // With equal requirements, only the bag distinguishes the two
                // items. A missing counter or conflicting quantity is ambiguous.
                var peers=candidates.Where(p=>p.Quest==quest && p.Need==need && p.Item>0)
                    .Select(p=>p.Item).Distinct().ToArray();
                if((peers.Length>1 || matches.Length>1) && (peers.Length!=matches.Length ||
                    !peers.Select(i=>Math.Min(need,inventory.GetValueOrDefault(i))).Order()
                        .SequenceEqual(matches.Select(c=>c.Current).Order()))) continue;
            }
            if(current<0 || current>=need) continue;
            var sites=group.Where(p=>p.SiteMap==map).SelectMany(p=>p.Sites).Distinct().ToArray();
            yield return new(quest,item,current,need,creatures,objects,sites);
        }
    }

    // Old recordings and synthetic frames can contain repeated source rows.
    // Collapse identical work before evaluating completion bonuses or votes.
    internal static QuestPart[] Pending(Snapshot s,int[]? allowed=null)
    {
        var rows=s.Work?.Where(p=>p.Quest>0 && p.Need>0 && (allowed==null || allowed.Contains(p.Quest)))
            .GroupBy(p=>(p.Quest,p.Item,p.Need));
        if(rows==null) return [];
        List<QuestPart> result=[];
        foreach(var group in rows)
        {
            var p=group.First();
            if(p.Current<0 || p.Current>=p.Need || s.Status(p.Quest)!=Stage.Active ||
                s.CanTurnIn(p.Quest) || group.Any(other=>other.Current!=p.Current)) continue;
            if(group.Count()>1)
            {
                var creatures=group.SelectMany(t=>t.Creatures).Distinct().Order().ToArray();
                if(p.Item==0 && group.Any(t=>!creatures.SequenceEqual(t.Creatures.Distinct().Order()))) continue;
                p=p with {Creatures=creatures,Objects=group.SelectMany(t=>t.Objects).Distinct().ToArray(),
                    Sites=group.SelectMany(t=>t.Sites).Distinct().ToArray()};
            }
            result.Add(p);
        }
        return result.OrderBy(p=>p.Quest).ThenBy(p=>p.Item).ThenBy(p=>p.Need).ToArray();
    }
}
