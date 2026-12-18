// Admission is separate from observed journal state. Never re-apply pickup
// prerequisites to work already accepted or to a reward awaiting collection.
internal sealed class QuestEligibility
{
    internal sealed record Rule(int Id,int Level=0,int Minimum=0,int Maximum=0,
        int Info=0,int Suggested=0,uint Flags=0,uint Classes=0,uint Races=0,
        int Previous=0,int Next=0,int Group=0,int Breadcrumb=0,int RewardNext=0);

    // The current lab profile is a Tauren druid. Snapshot.GroupMask is a
    // faction hostility mask, not a race or class. See SharedDefines.h.
    private const uint Druid=1<<(11-1), Tauren=1<<(6-1);
    private static readonly Lazy<QuestEligibility> catalog=new(
        ()=>new(WorldCompiler.QuestRules(),Druid,Tauren));
    public static QuestEligibility Load()=>catalog.Value;

    private readonly uint classMask,raceMask;
    private readonly Dictionary<int,Rule> rules;
    private readonly ILookup<int,int> groups,previous,breadcrumbs;

    internal QuestEligibility(IEnumerable<Rule> data,uint classMask,uint raceMask)
    {
        this.classMask=classMask;
        this.raceMask=raceMask;
        rules=data.ToDictionary(q=>q.Id);
        groups=rules.Values.Where(q=>q.Group!=0).ToLookup(q=>q.Group,q=>q.Id);
        breadcrumbs=rules.Values.Where(q=>q.Breadcrumb!=0).ToLookup(q=>q.Breadcrumb,q=>q.Id);
        // ObjectMgr adds both explicit PrevQuestID and incoming NextQuestID
        // links as alternatives. RewardNextQuest is a separate chain hint.
        previous=rules.Values.Where(q=>q.Previous!=0).Select(q=>(q.Id,q.Previous))
            .Concat(rules.Values.Where(q=>q.Next!=0).Select(q=>(q.Next,q.Id)))
            .ToLookup(link=>link.Item1,link=>link.Item2);
    }

    public string? Reject(Snapshot s,int quest)
    {
        if(!rules.TryGetValue(quest,out var q)) return "unknown_quest";
        if(!s.CanAccept(quest)) return "journal";
        if(s.Level<q.Minimum) return "min_level";
        if(q.Maximum>0 && s.Level>q.Maximum) return "max_level";
        if(Solo(s,q) is string reason) return reason;
        if(q.Classes!=0 && (q.Classes&classMask)==0) return "class";
        if(q.Races!=0 && (q.Races&raceMask)==0) return "race";
        if(q.Group>0 && groups[q.Group].Any(id=>id!=quest && Started(s,id))) return "exclusive";
        if(Started(s,q.Breadcrumb) || Started(s,q.RewardNext) ||
            breadcrumbs[quest].Any(id=>InJournal(s,id))) return "chain";
        if(previous.Contains(quest) && !previous[quest].Any(id=>Satisfied(s,id))) return "prerequisite";
        return null;
    }

    public string? RejectWork(Snapshot s,int quest)
    {
        if(s.CanTurnIn(quest)) return null;
        return rules.TryGetValue(quest,out var q)?Solo(s,q):"unknown_quest";
    }

    private static string? Solo(Snapshot s,Rule q)
    {
        // AzerothCore SharedDefines.h QuestTypes and QuestDef.h QuestFlags.
        if(q.Info is 62 or 81 or 85 or 88 or 89 || (q.Flags&0x40)!=0) return "instance";
        if(q.Info==1 || q.Suggested>1) return "group";
        if(q.Info==41 || (q.Flags&0x2000)!=0) return "pvp";
        return q.Level>=s.Level+5?"red":null;
    }

    private static bool InJournal(Snapshot s,int id)=>s.Status(id) is Stage.Active or Stage.Ready or Stage.Failed;
    private static bool Started(Snapshot s,int id)=>id>0 && s.Status(id) is not (Stage.Absent or Stage.Unknown);

    private bool Satisfied(Snapshot s,int link)
    {
        int id=Math.Abs(link);
        if(!rules.TryGetValue(id,out var prior)) return false;
        bool Met(int part)=>link>0?s.Status(part)==Stage.Rewarded:s.Status(part) is Stage.Active or Stage.Ready;
        return prior.Group<0?groups[prior.Group].All(Met):Met(id);
    }
}

internal static partial class WorldCompiler
{
    internal static IEnumerable<QuestEligibility.Rule> QuestRules()
    {
        static uint Mask(Row row,string key)=>uint.Parse(row.Get(key),System.Globalization.CultureInfo.InvariantCulture);
        var addons=Rows("quest_template_addon").ToDictionary(r=>r.Int("ID"));
        foreach(var q in Rows("quest_template"))
        {
            int id=q.Int("ID");
            var a=addons.GetValueOrDefault(id);
            // quest_template_addon is optional. Its SQL defaults are zero.
            int Extra(string column)=>a?.Int(column)??0;
            yield return new(id,q.Int("QuestLevel"),q.Int("MinLevel"),Extra("MaxLevel"),
                q.Int("QuestInfoID"),q.Int("SuggestedGroupNum"),Mask(q,"Flags"),
                a==null?0:Mask(a,"AllowableClasses"),Mask(q,"AllowableRaces"),Extra("PrevQuestID"),
                Extra("NextQuestID"),Extra("ExclusiveGroup"),Extra("BreadcrumbForQuestId"),
                q.Int("RewardNextQuest"));
        }
    }
}
