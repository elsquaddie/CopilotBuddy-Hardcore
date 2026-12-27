// One instance per explicitly started field observation. A terminal
// answer latches even if the transport sends another frame before shutdown.
internal sealed class FieldPlayer
{
    private readonly Director director;
    private readonly Func<Snapshot,ActionPlan> plan;
    private readonly FieldTravelPlan travel=new();
    private readonly FieldLearning? learning;
    internal FieldAdvice? Advice=>learning?.Describe(director.Withdrawn,director.Advisor?.Trace);
    private AtlasFeed? feed;
    internal static FieldPlayer Live(string? owner,OpenAiStrategy? advisor)
    {
        var player=new FieldPlayer(new FieldLearning(owner),advisor){feed=AtlasFeed.Live(owner)};
        player.director.Atlas!.Distances=new();
        player.feed?.Restore(player.director.Atlas!);
        return player;
    }
    internal void Publish(Snapshot s,QuestDecision? decision,ActionPlan action)=>feed?.Publish(s,director,decision,action);
    internal FieldPlayer(FieldLearning? learning=null,OpenAiStrategy? advisor=null,Func<Snapshot,ActionPlan>? planner=null)
    {
        this.learning=learning;
        if(advisor!=null) advisor.LocalPolicy=learning?.Neural;
        director=new(false,rite:true,autonomous:true,experience:learning?.Memory)
        {
            Advisor=advisor,Neural=learning?.Neural,FieldQuests=true,FieldStrategy=learning?.Strategy,PreviousJournal=learning?.Prior??[],
            Agenda=new QuestAgenda(learning?.Owner)
        };
        plan=planner??director.Step;
        reserve=new(false,rite:true,autonomous:true){episodes=director.episodes};
    }
    private long sequence;
    internal void Finish()
    {
        terminal??=new(Op.Stop,"исполнитель завершён");
        Agenda.Save(lastTime,flush:true);
        if(learning!=null && int.TryParse(Environment.GetEnvironmentVariable("BUDDYLAB_GAME"),out int pid))
            learning.Memory.CloseSession(Path.Combine(Paths.Root,"datasets","agent","current.json"),
                Environment.GetEnvironmentVariable("BUDDYLAB_SESSION"),learning.Owner,pid,sequence);
    }
    private readonly FieldCamera camera=new();
    private double lastTime;
    private ActionPlan? terminal;
    private Receipt? pendingReceipt;
    private (double until,int state,int level,bool calm)? standby;
    private readonly Director reserve;
    private double faultUntil;
    internal long Plans=>director.Plans;
    internal QuestAgenda Agenda=>director.Agenda;
    internal QuestDecision Describe(Snapshot s,ActionPlan action)=>director.Agenda.Describe(s,action);

    internal ActionPlan Step(Snapshot s)
    {
        if(terminal!=null) return terminal;
        if(!FieldSafety.Eligible(s) || s.Units is not {Length:<=256} || s.Completed==null || s.Work==null || s.Sources==null ||
            !Pilot.Supported(s.Map,s.Zone) || !Pilot.Inside(s.Map,s.Pos) ||
            !double.IsFinite(s.Time) || s.Time<lastTime || s.Seq<=sequence)
            return terminal=new(Op.Stop,"F3.1 · недостоверный снимок или выход из профиля");
        // The bridge sends its first snapshot before the worker loads its models.
        // Do not plan or start the image-loss clock from a queued observation.
        bool starting=learning!=null && sequence==0;
        sequence=s.Seq;
        lastTime=s.Time;
        if(starting) return new(Op.Wait,"F3.1 · жду снимок после загрузки");
        if(s.Window!=FieldWindow.Normal) s=s with {View=null,RepeatingScene=false};
        if(camera.Observe(s.View,s.Time,background:FieldSafety.Background(s)) is { } reason)
            return terminal=new(Op.Stop,reason);
        bool defend=!camera.Ready && camera.Started && FieldSafety.Defending(s);
        if(!camera.Ready && !defend)
        {
            // Carry evidence of the last dispatch across the hold. Do not
            // carry a proposed action or replay a transaction on recovery.
            pendingReceipt??=s.Last;
            string reasonText=camera.Verifying?"F3.1 · пауза до двух свежих кадров игры":
                camera.Started?"F3.1 · жду новый кадр игры":"F3.1 · жду изображение игры";
            return new(s.Moving?Op.Halt:Op.Wait,reasonText);
        }
        if(pendingReceipt!=null)
        {
            s=s with {Last=pendingReceipt};
            pendingReceipt=null;
        }
        if(faultUntil>0)
        {
            if(s.Time<faultUntil || FieldSafety.Defending(s)) return Protect(s);
            faultUntil=0;
        }
        try
        {
            director.Advisor?.Observe(s,camera.Ready);
            if(defend) return Defend(s,director);
            return director.Prepared(s,Plan(s));
        }
        catch(Exception e) when(e is InvalidOperationException or IOException or InvalidDataException or ArgumentException or System.Text.Json.JsonException)
        {
            // No dispatch has taken place. Keep strategy offline through the
            // fight and retry from a new observation, never a queued command.
            Console.Error.WriteLine($"Field planner suspended at {s.Seq}: {e.GetType().Name}");
            faultUntil=s.Time+5;
            return Protect(s);
        }
    }

    private ActionPlan Protect(Snapshot s)
    {
        if(!FieldSafety.Defending(s)) return new(s.Moving?Op.Halt:Op.Wait,"охрана · повтор планирования после ошибки");
        faultUntil=s.Time+5;
        return Defend(s,reserve);
    }

    private ActionPlan Defend(Snapshot s,Director owner)
    {
        if(owner==reserve) director.episodes.Observe(s,Agenda.Primary);
        var response=owner.Defend(s);
        if(response.Op==Op.Stop) return terminal=response;
        var action=travel.Choose(s,response,null);
        if(action.Op==Op.Stop) return terminal=action;
        if(!FieldSafety.DefenseAllowed(s,action))
            action=new(s.Moving?Op.Halt:Op.Wait,"защита · сверяю состояние");
        return owner.Prepared(s,action with {TelemetryDefense=!camera.Ready});
    }

    // Wake an idle field visit on a new local opportunity. XP does not
    // count as progress for an individual quest or its search timeout.
    internal static int StandbyState(Snapshot s)
    {
        var key=new HashCode();
        key.Add(FieldProgress.State(s,0));
        key.Add(s.Xp);
        key.Add(s.Slots);
        if(s.CarefulHunt)
        {
            key.Add(s.LinkRecovering);
            foreach(var u in s.Units)
                if(u.OwnLoot || u.Free && !u.Dead && !u.Elite && u.Level<=Snapshot.ExperienceCeiling(s.Level) &&
                    (u.Experience || s.Objective(u)))
                {
                    key.Add(u.Id);
                    key.Add(u.Sight && u.Pos.Distance(s.Pos)<=s.OpeningRange);
                }
            foreach(var source in s.Sources??[])
                if(source.Reach && (source.Available || source.TurnIn)) key.Add(source.Id);
        }
        return key.ToHashCode();
    }

    private ActionPlan Plan(Snapshot s)
    {
        bool Manual()=>director.Atlas?.Tasks is {Waiting:not null} or {Selected:not null} or {Returning:true};
        if(travel.HandleTaxi(s,director.Destination?.Target,Manual()) is { } taxi)
        {
            if(taxi.Op!=Op.Stop && FieldSafety.Allowed(s,taxi) && !FieldSafety.Defending(s)) return taxi;
            travel.ReleaseBoard(s);
            if(FieldSafety.Defending(s)) return Defend(s,reserve);
            return new(Op.Wait,"полёт · сверяю состояние без повторной оплаты");
        }
        if(s.Parking) standby=null;
        if(standby is { } pause)
        {
            if(s.Time>=pause.until || s.Level!=pause.level || s.Calm!=pause.calm || FieldSafety.Defending(s) ||
                s.Calm && !s.LinkRecovering && Agenda.Delays.Scheduled.Any(d=>d.Suspend && !d.WasOpen && d.Open(s)) ||
                StandbyState(s)!=pause.state) standby=null;
            else s=s with {Guarding=true,Returning=StandbyReturn(s)};
        }
        director.ReconcileJournal(s);
        learning?.Save(s,director.Withdrawn);
        // Camp owns service dialogs, purchases, cooking and their receipts.
        director.Warm(s);
        var goal=plan(s);
        if(learning!=null && goal.Op is Op.Wait or Op.Halt && goal.Quest>0 && Agenda.Primary==0 &&
            s.Calm && s.Hp>=95 && s.Mana>=90 && !s.Guarding && !s.Parking && s.Ui.Pane==Pane.None &&
            Agenda.NextReview(s) is {} due && due.Quest==goal.Quest)
            standby=(Math.Min(s.Time+10,due.Until),StandbyState(s),s.Level,s.Calm);
        if(goal.Op==Op.Done && learning!=null)
        {
            double retry=s.Time+(s.Calm?10:4);
            standby=(Math.Min(retry,Agenda.NextRetry(s)??retry),StandbyState(s),s.Level,s.Calm);
            goal=new(s.Moving?Op.Halt:Op.Wait,"охрана · "+goal.Reason);
        }
        var proposal=travel.Choose(s,goal,director.FieldRemaining,director.Destination?.Target,manual:Manual());
        if(proposal.Op!=goal.Op) director.Replaced(s.Seq,goal);
        // A failed dismount ends this travel attempt only. A genuine planner
        // Stop must still reach the terminal latch below.
        if(proposal.Op==Op.Stop && goal.Op!=Op.Stop)
            return new(Op.Wait,"передвижение · "+proposal.Reason);
        if(learning!=null) proposal=learning.Select(s,proposal,director.Ground(s));
        if(proposal is {Op:Op.Walk,JumpExit:not null} && !FieldSafety.Landing(s,proposal))
            proposal=proposal with {JumpExit=null};
        if(!Enum.IsDefined(proposal.Op)) return terminal=new(Op.Stop,"F3.1 · неизвестная команда");
        if(s.LinkRecovering && !FieldSafety.Defending(s) &&
            (proposal.Op==Op.Cast || proposal.Forecast!=null || proposal.GuardedSource!=0 || proposal.HuntApproach ||
             proposal is {Op:Op.Walk,Point:Point at} && !FieldSafety.ClearWalk(s,proposal,at)))
        {
            director.Replaced(s.Seq,proposal);
            travel.Discard(s);
            return new(s.Moving?Op.Halt:Op.Wait,"защита активна · проверяю устойчивость связи перед боем");
        }
        if(!FieldSafety.Allowed(s,proposal)) return Reconsider(s,proposal);
        if(proposal.Op is Op.Done or Op.Stop) terminal=proposal;
        return proposal;
    }

    // A four-second planner retry is not a request to go back to town.
    // Keep defense in charge and wake up on a new shot or a fresh link.
    internal static bool StandbyReturn(Snapshot s)=>!s.Calm &&
        (!s.CarefulHunt || s.Hp<85 || s.Mana<50 || Passage.Unsafe(s,s.Pos));

    // No command has been dispatched. Never fabricate a receipt or carry a
    // pending cast, purchase or destination through a failed precondition.
    private ActionPlan Reconsider(Snapshot s,ActionPlan proposal)
    {
        director.Replaced(s.Seq,proposal);
        travel.Discard(s);
        if(FieldSafety.Defending(s)) return Defend(s,reserve);
        var reason=director.Declined(s,proposal);
        return new(s.Moving && proposal.Op!=Op.Equip?Op.Halt:Op.Wait,reason,proposal.Quest);
    }
}
