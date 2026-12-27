// Closed observations and elapsed effort only. In particular, no previous
// snapshot, life id, proposal, pursuit, search geometry or dispatch survives.
internal sealed record BudgetState(int Quest,QuestStep? Step,long Revision,double[] Totals,
    double SinceResult,double Spent,int Starts,int Credits,long Xp,int Water,int Skills,int Cooking,
    int Kills,int Drops,double? ConfirmedAgo,double? RetryIn,bool Reviewed)
{
    internal bool Valid()
    {
        if(Quest<=0 || Revision is <=0 or >long.MaxValue/2 || Totals is not {Length:9} ||
            Totals.Any(t=>!double.IsFinite(t) || t is <0 or >1e10)) return false;
        double age=Totals.Sum();
        if(SinceResult<0 || SinceResult>age+.001 || Spent<0 || Spent>Totals[(int)Effort.Diversion]+.001 ||
            Starts is <0 or >ObjectiveBudget.MaxStarts || Credits<0 || Xp<0 || Water<0 || Skills<0 ||
            Cooking<0 || Kills<0 || Drops<0 || Drops>Kills || ConfirmedAgo<0 || ConfirmedAgo>age+.001 ||
            RetryIn is <0 or >3600) return false;
        if(Step==null) return true;
        if(Step.Quest!=Quest || Step.Current<0 || Step.Need<=0 || Step.Current>Step.Need || string.IsNullOrEmpty(Step.Key)) return false;
        if(Step.Key=="turn-in") return Step.Phase is Stage.Active or Stage.Ready && Step is {Current:0,Need:1};
        return Step.Phase==Stage.Active && Step.Key.Split(':') is ["item" or "kill",var id] &&
            int.TryParse(id,out int code) && code>0;
    }
}

internal sealed partial class ObjectiveBudget
{
    internal BudgetState Capture(double at)
    {
        double away=Math.Max(0,at-Last);
        double[] totals=[..time];
        totals[(int)Effort.Away]+=away;
        return new(Primary,Objective,Revision,totals,SinceResult+away,Spent,starts,Credits,Xp,
            water,skills,cooking,kills,drops,Last+away-ConfirmedAt,
            RetryAt>at?Math.Min(3600,RetryAt.Value-at):null,Reviewed);
    }

    internal ObjectiveBudget(BudgetState saved,double now,double offline)
        :this(saved.Quest,saved.Step,now,saved.Revision)
    {
        saved.Totals.CopyTo(time,0);
        // A relaunched process has a new monotonic clock. Offline time can
        // expire a wait but is never reported as playing or travelling.
        created=now-time.Sum();
        epoch=now-saved.SinceResult;
        diversionBase=time[(int)Effort.Diversion]-saved.Spent;
        starts=saved.Starts; Credits=saved.Credits; Xp=saved.Xp;
        water=saved.Water; skills=saved.Skills; cooking=saved.Cooking;
        kills=saved.Kills; drops=saved.Drops;
        ConfirmedAt=now-saved.ConfirmedAgo;
        Reviewed=saved.Reviewed;
        Note("resumed","fresh-journal",saved.RetryIn>offline?now+saved.RetryIn-offline:null);
    }
}

internal sealed partial class StrategicProgress
{
    internal BudgetState[] Capture(double at)=>history.Values
        .Where(b=>last?.Status(b.Primary) is Stage.Active or Stage.Ready ||
            b==Parent && last!=null && !QuestAgenda.FreshJournal(last))
        .OrderByDescending(b=>b==Parent).ThenByDescending(b=>b.Last).Take(25)
        .Select(b=>b.Capture(at)).ToArray();

    internal void Resume(Snapshot s,BudgetState[] accounts,int primary,int suspendedQuest,double offline)
    {
        foreach(var item in accounts)
        {
            if(s.Status(item.Quest) is not (Stage.Active or Stage.Ready) || history.ContainsKey(item.Quest)) continue;
            var account=new ObjectiveBudget(item,s.Time,offline);
            revision=Math.Max(revision,item.Revision);
            history.Add(item.Quest,account);
            account.Read(s,[],ref revision);
            // Re-selecting an already resumed account would erase the remaining
            // retry deadline by replacing its reason with "selected".
            if(item.Quest==primary) Current=account;
            else if(item.Quest==suspendedQuest && !s.CanTurnIn(item.Quest)) suspended=account;
        }
    }
}
