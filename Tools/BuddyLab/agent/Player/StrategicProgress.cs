// One instance per active character and replay. The objective key is taken from
// the journal, never a mob GUID, route number or spinner. This class accounts
// for elapsed intervals; the existing movement watchdog diagnoses local paths.
internal sealed partial class StrategicProgress
{
    private readonly Dictionary<int,ObjectiveBudget> history=[];
    private Snapshot? last;
    private Goal? focus;
    private float? remaining;
    private ActionPlan? plan;
    private ulong opening;
    private bool side;
    private double sentAt;
    private long lastDispatch=-1,revision;
    private ObjectiveBudget? suspended;
    private double? absentSince;
    internal ObjectiveBudget? Current {get;private set;}
    internal ObjectiveBudget? Parent=>Current??suspended;
    internal void Leveling(){suspended=null;absentSince=null;}
    internal void Withdraw(int quest)
    {
        if(Current?.Primary==quest) Current=null;
        if(suspended?.Primary==quest) Leveling();
        history.Remove(quest);
    }
    internal int Count=>history.Count;
    internal bool Voluntary=>side && opening!=0;
    internal bool Continuing(ulong target)=>opening!=0 && opening==target;
    internal ObjectiveBudget? Find(int quest)=>history.GetValueOrDefault(quest);

    internal void Observe(Snapshot s,int primary,Goal? goal=null,float? left=null)
    {
        if(!double.IsFinite(s.Time) || last!=null && (s.Seq<=last.Seq || s.Time<last.Time)) return;
        var changes=ProgressDelta.Between(last,s);
        if(last!=null)
        {
            Receipt? r=s.Last is {Issued:true} candidate && candidate.Seq>lastDispatch &&
                candidate.Seq==last.Seq && (plan==null || CommandMatch.Same(candidate.Command,plan)) ? candidate:null;
            if(r!=null)
            {
                lastDispatch=r.Seq;
                Register(last,r);
            }
            Charge(last,s,changes);
            bool interrupted=s.Blocked || s.Dead || s.LinkRecovering || last.Map!=s.Map ||
                FieldProgress.DisconnectedLeg(last.Time,last.Pos,s);
            if(opening!=0 && (interrupted || !s.Combat && !s.Casting && !s.Units.Any(u=>u.Attacker && !u.Dead) &&
                (s.Units.Any(u=>u.Id==opening && u.Dead) || s.Time-sentAt>6)))
            {
                opening=0;
                side=false;
            }
        }
        Select(s,primary,changes);
        last=s;
        focus=goal;remaining=left;plan=null;
    }
    internal void Select(Snapshot s,int primary,ProgressDelta[]? changes=null)
    {
        if(primary<=0)
        {
            if(Current!=null) suspended=Current;
            Current=null;
            if(suspended is {} previous)
            {
                var phase=s.Status(previous.Primary);
                if(!QuestAgenda.FreshJournal(s)){absentSince=null;return;}
                if(phase==Stage.Absent)
                {
                    absentSince??=s.Time;
                    if(s.Time-absentSince>=QuestAgenda.MissingSeconds) Withdraw(previous.Primary);
                    return;
                }
                absentSince=null;
                if(phase is Stage.Rewarded or Stage.Failed or Stage.Ready)
                    Leveling();
                else if(changes!=null) previous.Read(s,changes,ref revision);
            }
            return;
        }
        Leveling();
        if(!history.TryGetValue(primary,out var account))
        {
            if(history.Count>=64) history.Remove(history.MinBy(p=>p.Value.Last).Key);
            account=new(primary,IntentJournal.Read(s,primary),s.Time,++revision);
            history.Add(primary,account);
        }
        if(Current!=account)
        {
            account.Tick(s.Time,Effort.Away);
            account.Note("selected");
            Current=account;
        }
        else if(changes==null) return;
        account.Read(s,changes??[],ref revision);
    }
    internal void Plan(Snapshot s,ActionPlan a,Goal? goal=null,float? left=null)
    {
        if(last?.Seq!=s.Seq) return;
        plan=a;focus=goal;remaining=left;
    }
    internal bool MayDivert(Snapshot s,int primary)
    {
        var task=primary>0?Find(primary):suspended;
        return task==null || !task.Exhausted && s.Time-task.Last+task.SinceResult<ObjectiveBudget.ReviewAge;
    }
    internal static bool Objective(Snapshot s,int primary,Actor enemy,int quest=0)=>
        primary>0 && (quest==primary || s.Wants(primary,enemy.Entry));

    private void Register(Snapshot before,Receipt sent)
    {
        var a=sent.Command;
        if(a.Op is not (Op.Cast or Op.Melee) || before.Combat ||
            a.Op==Op.Cast && a.Forecast==null && !a.ExperiencePull ||
            before.Units.FirstOrDefault(u=>u.Id==a.Id) is not {Dead:false,Attacker:false} mob ||
            before.Units.Any(u=>u.Attacker && !u.Dead) || Continuing(a.Id)) return;
        opening=mob.Id;
        sentAt=sent.At;
        side=Parent!=null && !Objective(before,Parent.Primary,mob,a.Quest);
        if(side) Parent!.Begin();
    }
    private void Charge(Snapshot from,Snapshot s,ProgressDelta[] changes)
    {
        if(Parent is not {} task) return;
        var kind=Classify(from,s,task.Primary);
        if(Current==null && kind is Effort.Work or Effort.Travel or Effort.Search) kind=Effort.Away;
        task.Tick(s.Time,kind);
        if(from.Map!=s.Map || from.Pos.Flat(s.Pos)>45) task.Route.Reset();
        foreach(var d in changes)
            if(d.Kind=="xp") task.Character(d.Units);
        if(kind!=Effort.Gap) task.Stock(from,s);
        if(kind==Effort.Search && focus!=null) task.Search(from,s,focus,remaining);
    }
    private Effort Classify(Snapshot from,Snapshot s,int primary)
    {
        if(FieldProgress.DisconnectedLeg(from.Time,from.Pos,s) || from.Map!=s.Map ||
            from.Blocked || s.Blocked || from.Dead || s.Dead || from.LinkRecovering || s.LinkRecovering) return Effort.Gap;
        bool hostile=s.Combat || from.Combat || s.Units.Any(u=>u.Attacker && !u.Dead);
        if(hostile && (opening==0 || s.Units.Any(u=>u.Attacker && !u.Dead && u.Id!=opening))) return Effort.Defense;
        if(FieldProgress.Paused(s)) return Effort.Gap;
        if(opening!=0) return side?Effort.Diversion:Effort.Work;
        if(s.Bag is {Eating:true} or {Drinking:true} || from.Bag is {Eating:true} or {Drinking:true} ||
            s.Casting || from.Casting || plan?.Op is Op.Heal or Op.Drink or Op.Eat or Op.Bandage) return Effort.Recovery;
        if(s.Ui.Pane!=Pane.None || from.Ui.Pane!=Pane.None || focus?.Job is
            Job.Water or Job.Trainer or Job.Vendor or Job.Bag or Job.Inn or Job.Cook or Job.Recipe or Job.Study ||
            plan?.Op is Op.VisitVendor or Op.VisitTrainer or Op.StockWater or Op.Sell or Op.Learn) return Effort.Service;
        if(focus?.Job==Job.Loot || plan?.Op is Op.TakeLoot or Op.LeaveLoot) return Effort.Recovery;
        if(plan is {HuntApproach:true} approach && approach.Quest!=primary) return Effort.Diversion;
        if(focus is {Job:Job.Search or Job.Gather or Job.Hunt} && focus.Quest==primary)
            return IntentJournal.Read(s,primary,Current?.Objective?.Key)==null?Effort.Gap:Effort.Search;
        return plan?.Op==Op.Walk || s.Moving?Effort.Travel:Effort.Work;
    }
}
