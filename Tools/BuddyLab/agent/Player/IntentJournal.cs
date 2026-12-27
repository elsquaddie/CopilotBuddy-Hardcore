internal sealed record QuestStep(int Quest,string Key,int Current,int Need,Stage Phase);

internal static class IntentJournal
{
    public static QuestStep? Read(Snapshot s,int quest,string? preferred=null)
    {
        if(quest<=0) return null;
        var entries=s.Journal?.Where(j=>j.Id==quest).Take(2).ToArray()??[];
        if(entries.Length>1) return null;
        var entry=entries.FirstOrDefault();
        bool paid=s.Completed?.Contains(quest)==true;
        // Status can fall back to legacy route fields when modern observations are missing.
        if(entry==null && !paid && (s.Journal==null || s.Completed==null)) return null;
        if(entry!=null && s.Completed!=null && paid!=(entry.Phase==Stage.Rewarded)) return null;

        var phase=s.Status(quest);
        return phase switch
        {
            Stage.Absent=>new(quest,"accept",0,1,phase),
            Stage.Failed=>new(quest,"failed",0,0,phase),
            Stage.Rewarded=>new(quest,"turn-in",1,1,phase),
            // Active delivery and work can coexist. An issued collection owns
            // its exact counter, including the last increment before Ready.
            Stage.Active when s.CanTurnIn(quest) && preferred is not (null or "accept" or "turn-in")=>
                ReadWork(s.Work,quest,preferred,exact:true),
            Stage.Ready or Stage.Active when s.CanTurnIn(quest)=>new(quest,"turn-in",0,1,phase),
            Stage.Active=>ReadWork(s.Work,quest,preferred),
            _=>null
        };
    }

    // A source can satisfy several counters. Keep the current one when possible.
    public static QuestStep? ForSource(Snapshot s,int quest,string? preferred,int entry,bool resource)
    {
        if(s.Work==null || !s.Wants(quest,entry,resource)) return null;
        var parts=s.Work.Where(p=>p.Quest==quest).ToArray();
        var keys=parts.Where(p=>p.Current<p.Need && (resource?p.Objects:p.Creatures).Contains(entry))
            .Select(p=>Key(p,parts)).OfType<string>().OrderByDescending(k=>k==preferred)
            .ThenBy(k=>k,StringComparer.Ordinal);
        return keys.FirstOrDefault() is string key ? Read(s,quest,key) : null;
    }

    private static QuestStep? ReadWork(QuestPart[]? work,int quest,string? preferred,bool exact=false)
    {
        if(work==null) return null;
        var parts=work.Where(p=>p.Quest==quest).ToArray();
        var steps=new Dictionary<string,QuestStep>(StringComparer.Ordinal);
        foreach(var part in parts)
        {
            if(part.Need<=0 || part.Current<0 || part.Current>part.Need) return null;
            var key=Key(part,parts);
            if(key==null || !steps.TryAdd(key,new(quest,key,part.Current,part.Need,Stage.Active))) return null;
        }

        // The adapter can omit unresolved counters. Losing a row alone proves nothing.
        if(preferred is not (null or "accept"))
        {
            if(!steps.TryGetValue(preferred,out var prior)) return null;
            if(exact || prior.Current<prior.Need) return prior;
        }
        return steps.Values.Where(p=>p.Current<p.Need).MinBy(p=>p.Key,StringComparer.Ordinal);
    }

    private static string? Key(QuestPart part,QuestPart[] parts)
    {
        if(part.Item>0) return $"item:{part.Item}";
        // WorkCatalog resolves a monster counter only when its required count is unique.
        if(part.Item!=0 || part.Creatures is not [>0] || part.Objects is not []) return null;
        if(parts.Count(p=>p.Need==part.Need)!=1) return null;
        return $"kill:{part.Creatures[0]}";
    }
}
