// Each bit refers to a leaf index. A self bit forbids accepting this quest
// on the current observation. Other bits are checked against completed steps.
// No projected journal is ever written back to the director.
internal static class TripCompatibility
{
    internal static int[] Exclusions(QuestEligibility rules,Snapshot s,TripLeaf[] leaves)
    {
        var excluded=new int[leaves.Length];
        List<int> possible=[];
        bool fresh=QuestAgenda.FreshJournal(s);
        for(int i=0;i<leaves.Length;i++)
        {
            var leaf=leaves[i];
            if(leaf.Kind!=TripKind.Accept) continue;
            if(!fresh || !Eligible(rules,s,leaf.Quest)) excluded[i]=1<<i;
            else possible.Add(i);
        }
        if(possible.Count==0) return excluded;

        // At most four candidates. Check both orders, while open and after
        // collection. A chain that needs an intervening confirmation will be
        // considered again from the next real journal, never unlocked here.
        foreach(int i in possible)
        {
            int id=leaves[i].Quest;
            var open=s with {Journal=[..s.Journal!,new(id,Stage.Active)]};
            var paid=s with {Completed=[..s.Completed!,id]};
            foreach(int j in possible)
            {
                if(i==j) continue;
                int other=leaves[j].Quest;
                if(Eligible(rules,paid,other) && Eligible(rules,open,other,projected:true)) continue;
                excluded[i]|=1<<j;
                excluded[j]|=1<<i;
            }
        }

        // Turning in an existing quest can invalidate a negative prerequisite.
        // This dependency is directional: the earlier pickup remains legal.
        for(int i=0;i<leaves.Length;i++)
        {
            var step=leaves[i];
            if(step.Kind!=TripKind.Reward || s.Status(step.Quest) is not (Stage.Active or Stage.Ready)) continue;
            var paid=s with {Journal=s.Journal!.Where(j=>j.Id!=step.Quest).ToArray(),Completed=[..s.Completed!,step.Quest]};
            foreach(int j in possible)
                if(!Eligible(rules,paid,leaves[j].Quest)) excluded[j]|=1<<i;
        }
        return excluded;
    }

    private static bool Eligible(QuestEligibility rules,Snapshot s,int id,bool projected=false)
    {
        string? reason=rules.Reject(s,id);
        // A temporary lack of journal space is checked at every search node.
        // The first reward may release the last slot without a pair conflict.
        bool capacity=projected && reason=="journal" && s.Journal!.Length==25 && s.Status(id)==Stage.Absent;
        return (reason==null || capacity) && rules.CanStartTimer(s,id);
    }
}
