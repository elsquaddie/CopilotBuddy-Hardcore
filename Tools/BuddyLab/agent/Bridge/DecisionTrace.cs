using Styx.WoWInternals;

namespace BuddyLab;

// The field log is sampled. This separate stream retains each decision and subsequent readback.
internal sealed class DecisionTrace
{
    private const string CombatEvent="COMBAT_LOG_EVENT_UNFILTERED";
    private readonly ExecutionLane lane;
    private readonly EffectLedger ledger=new();
    private readonly SignalBuffer signals=new();
    private readonly Dictionary<long,Guid?> builds=[];
    private Snapshot? previous;
    private Guid? player;
    private CombatTotals? totals;
    internal CombatTotals? FinalTotals=>Volatile.Read(ref totals);
    internal long LostSignals {get {lock(signals) return signals.Lost;}}
    private readonly TelemetryQueue log;
    private readonly string session,hero;
    private readonly ulong owner;
    private readonly object sync=new();
    private bool ended;
    private long lastWritten=long.MinValue;
    private ulong hitter;
    private double hitAt;
    private readonly Func<double> now;
    public DecisionTrace(TelemetryQueue output,string session,ulong owner,string key,Func<double> now)
    {
        this.now=now;
        this.session=session;
        this.owner=owner;
        hero=key;
        log=output;
        lane=new(key,session);
        try {totals=new();Lua.Events.AttachEvent(CombatEvent,OnCombat);}
        catch {lane.Dispose();throw;}
    }
    private void OnCombat(object sender,LuaEventArgs args)
    {
        var signal=SpellSignal.Decode(args.Args,owner);
        lock(signals)
        {
            totals=totals?.Include(args.Args,owner);
            if(SpellSignal.DirectAttacker(args.Args,owner) is >0 and var source)
            {
                hitter=source;
                hitAt=now();
            }
            if(signal!=null) signals.Add(signal);
        }
    }
    public Snapshot Observe(Snapshot s)
    {
        lock(sync)
        {
            if(ended) return s;
            lock(signals)
            {
                s=s with {Signals=signals.Take(),CombatTotals=totals,LostSignals=signals.Lost};
                if(hitter!=0)
                {
                    double age=s.Time-hitAt;
                    if(age>2) hitter=0;
                    else if(s.Combat && age>=0) s=s with {HitBy=hitter,MobHitAt=hitAt};
                }
            }
            foreach(var row in ledger.Observe(s)) Write(row,s.Seq,s.Time);
            var progress=ProgressDelta.Between(previous,s);
            previous=s;
            if(progress.Length>0) log.TryPost(new(TelemetryKind.Progress,new
            {
                schema_version=DecisionV2.Schema,source="bridge",run=session,hero_id=hero,
                bridge_mvid=FieldBuild.Here.Module,player_mvid=player,seq=s.Seq,
                snapshot_id=DecisionV2.Id(s.Seq),ms=s.Time*1000,@event="progress",progress
            }));
            return s;
        }
    }
    public Receipt Dispatch(Snapshot sent,Snapshot live,Answer answer,double age,bool invalid,
        Func<ActionPlan,string> send,Func<double> clock,bool preview,Func<bool> cancelled)
    {
        lock(sync)
        {
            bool obsolete=sent.Seq<=lastWritten || session!=answer.Run || sent.Seq!=answer.Seq;
            void Record(Receipt item)
            {
                lastWritten=sent.Seq;
                player=answer.PlayerBuild?.Module;
                log.TryPost(new(TelemetryKind.Decision,new TelemetryDecision(sent,item,session,hero,
                    item.AgeMs??age,answer,FieldBuild.Here)));
            }
            string Execute(ActionPlan command)
            {
                double start=clock();
                try {return send(command);}
                catch
                {
                    // An interrupted adapter call does not reveal delivery.
                    // Preserve the original failure for the host and RunShutdown.
                    Record(new(sent.Seq,command,"adapter_exception",clock(),(start-sent.Time)*1000));
                    throw;
                }
            }
            var receipt=lane.Run(sent,live,answer,age,invalid || obsolete,Execute,clock,preview,cancelled);
            if(ended || obsolete) return receipt;
            Record(receipt);
            if(DecisionV2.Outcome(receipt)=="pending") builds[receipt.Seq]=player;
            ledger.Start(receipt,live);
            return receipt;
        }
    }
    private void Write(Resolution row,long? snapshot,double time)
    {
        var command=DecisionV2.Id(row.Seq);
        var module=builds.GetValueOrDefault(row.Seq);
        if(row.Final) builds.Remove(row.Seq);
        log.TryPost(new(TelemetryKind.Effect,new
        {
            schema_version=DecisionV2.Schema,source="bridge",run=session,hero_id=hero,seq=snapshot,@event="effect",
            bridge_mvid=FieldBuild.Here.Module,player_mvid=module,
            command_id=command,snapshot_id=snapshot.HasValue?DecisionV2.Id(snapshot.Value):null,ms=time*1000,
            effect_id=$"{session}/{command}/effect/{row.Revision}",revision=row.Revision,
            previous=row.Previous,final=row.Final,late=row.Late,
            result=row.Result,evidence=row.Evidence
        }));
    }
    public void Cancel()=>lane.Cancel();
    internal TelemetryShutdown Footer(ShutdownRecord record)=>
        new(session,hero,FieldBuild.Here.Module,player,LostSignals,record);
    public void End(string status,double now,long? awaiting,System.Action release)
    {
        Cancel();
        lock(sync)
        {
            if(ended) return;
            ended=true;
            try
            {
                try {release();}
                finally
                {
                    if(awaiting is long seq && seq>lastWritten)
                        log.TryPost(new(TelemetryKind.Decision,new
                        {
                            schema_version=DecisionV2.Schema,source="bridge",run=session,hero_id=hero,
                            bridge_mvid=FieldBuild.Here.Module,player_mvid=(Guid?)null,@event="reply_missing",
                            seq,snapshot_id=DecisionV2.Id(seq),command_id=(string?)null,ms=now*1000,
                            result=status=="stopped"?"cancelled":"unknown",evidence="worker_reply_missing"
                        }));
                    foreach(var row in ledger.End(status)) Write(row,null,now);
                }
            }
            finally
            {
                try {Lua.Events.DetachEvent(CombatEvent,OnCombat);}
                finally {lane.Dispose();}
            }
        }
    }
}
