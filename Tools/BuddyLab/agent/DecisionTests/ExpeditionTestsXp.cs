// In these fixed-level simulations Xp is cumulative. Confirm each payment at the
// observation where it arrives. A later overpayment must never hide a missing one.
internal sealed class TrialXpProof(TrialData data,Snapshot initial)
{
    private readonly HashSet<int> paid=[];
    private readonly HashSet<ulong> bodies=[];
    private uint previous=initial.Xp??throw new InvalidDataException("missing initial XP");
    private int kills;
    internal int Payments=>paid.Count;
    internal uint KillXp {get;private set;}
    internal uint QuestXp {get;private set;}

    internal void Observe(Snapshot s,TrialWorld world)
    {
        if(s.Level!=initial.Level || s.Xp is not {} current || current<previous)
            throw new InvalidDataException("unobserved XP boundary in fixed-level trial");
        uint combat=0,reward=0;
        foreach(var u in s.Units)
        {
            if(!u.Dead) { bodies.Remove(u.Id); continue; }
            if(!u.OwnLoot || !bodies.Add(u.Id)) continue;
            kills++;
            combat=checked(combat+(uint)Math.Max(0,CampaignExperience.KillXp(initial.Level,u.Level)));
        }
        if(world.Kills!=kills) throw new InvalidDataException("unmatched kill XP source");
        var now=world.Paid;
        int quest=0;
        if(now.Length!=paid.Count)
        {
            var added=now.Where(q=>!paid.Contains(q)).ToArray();
            if(now.Length!=paid.Count+1 || added.Length!=1 || s.Completed==null)
                throw new InvalidDataException("ambiguous payment window");
            quest=added[0];
            if(s.Status(quest)!=Stage.Rewarded || !s.Completed.Contains(quest) ||
                !data.RewardExperience.TryGetValue(quest,out var amount) || amount<=0 || !paid.Add(quest))
                throw new InvalidDataException("payment lacks completed quest and price");
            reward=(uint)amount;
        }
        if(now.Any(q=>!paid.Contains(q)) || current-previous!=checked(combat+reward))
            throw new InvalidDataException($"XP transition seq={s.Seq} quest={quest} actual={current-previous} "+
                $"reward={reward} kills={combat} before={previous} after={current}");
        previous=current;
        KillXp=checked(KillXp+combat);
        QuestXp=checked(QuestXp+reward);
    }
}
