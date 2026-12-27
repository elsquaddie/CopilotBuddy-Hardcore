using System.IO;
using System.Text;
using System.Text.Json;
using Styx.WoWInternals;

namespace BuddyLab;

// The field log is sampled. This separate stream retains each decision and subsequent readback.
internal sealed class DecisionTrace
{
    private const string CombatEvent="COMBAT_LOG_EVENT_UNFILTERED";
    private readonly ExecutionLane lane;
    private readonly EffectLedger ledger=new();
    private readonly List<SpellSignal> signals=[];
    private CombatTotals? totals;
    internal CombatTotals? FinalTotals=>Volatile.Read(ref totals);
    private readonly StreamWriter log;
    private readonly string session,hero;
    private readonly ulong owner;
    private readonly object sync=new();
    private bool ended;
    private ulong hitter;
    private double hitAt;
    private readonly Func<double> now;
    public DecisionTrace(string path,string session,ulong owner,string key,Func<double> now)
    {
        this.now=now;
        this.session=session;
        this.owner=owner;
        hero=key;
        lane=new(key);
        try
        {
            log=new(path,true,new UTF8Encoding(false));
            try {Lua.Events.AttachEvent(CombatEvent,OnCombat);totals=new();}
            catch {log.Dispose();throw;}
        }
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
            if(signal==null) return;
            if(signals.Count==64) signals.RemoveAt(0);
            signals.Add(signal);
        }
    }
    public Snapshot Observe(Snapshot s)
    {
        lock(sync)
        {
            if(ended) return s;
            lock(signals)
            {
                s=s with {Signals=signals.ToArray(),CombatTotals=totals};
                if(hitter!=0)
                {
                    double age=s.Time-hitAt;
                    if(age>2) hitter=0;
                    else if(s.Combat && age>=0) s=s with {HitBy=hitter,MobHitAt=hitAt};
                }
                signals.Clear();
            }
            foreach(var row in ledger.Observe(s)) Write(row,s.Seq,s.Time);
            return s;
        }
    }
    public Receipt Dispatch(Snapshot sent,Snapshot live,Answer answer,double age,bool invalid,
        Func<ActionPlan,string> send,Func<double> clock,bool preview,Func<bool> cancelled)
    {
        lock(sync)
        {
            var receipt=lane.Run(sent,live,answer,age,invalid,send,clock,preview,cancelled);
            if(ended) return receipt;
            log.WriteLine(JsonSerializer.Serialize(DecisionV2.Describe(sent,receipt,session,hero,receipt.AgeMs??age)));
            if(receipt.Issued) log.Flush();
            ledger.Start(receipt,live);
            return receipt;
        }
    }
    private void Write(Resolution row,long? snapshot,double time)
    {
        log.WriteLine(JsonSerializer.Serialize(new
        {
            schema_version=DecisionV2.Schema,source="bridge",run=session,hero_id=hero,seq=snapshot,@event="effect",
            command_id=DecisionV2.Id(row.Seq),snapshot_id=snapshot?.ToString(),ms=time*1000,
            result=row.Result,evidence=row.Evidence
        }));
    }
    public void End(string status,double now,long? awaiting,System.Action? release=null)
    {
        try
        {
            lock(sync)
            {
                ended=true;
                try {release?.Invoke();}
                finally {lane.Dispose();}
                using(log)
                {
                    if(awaiting.HasValue) Write(new(awaiting.Value,status,"worker_reply_missing"),null,now);
                    foreach(var row in ledger.End(status)) Write(row,null,now);
                }
            }
        }
        finally {Lua.Events.DetachEvent(CombatEvent,OnCombat);}
    }
}
