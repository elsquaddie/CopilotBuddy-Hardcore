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
    private readonly StreamWriter log;
    private readonly string session,hero;
    private readonly ulong owner;
    private readonly object sync=new();
    private bool ended;
    public DecisionTrace(string path,string session,ulong owner,string key)
    {
        this.session=session;
        this.owner=owner;
        hero=key;
        lane=new(key);
        try
        {
            log=new(path,true,new UTF8Encoding(false));
            try {Lua.Events.AttachEvent(CombatEvent,OnCombat);}
            catch {log.Dispose();throw;}
        }
        catch {lane.Dispose();throw;}
    }
    private void OnCombat(object sender,LuaEventArgs args)
    {
        if(SpellSignal.Decode(args.Args,owner) is not { } signal) return;
        lock(signals)
        {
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
                s=s with {Signals=signals.ToArray()};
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
    public void End(string status,double now,long? awaiting)
    {
        lane.Dispose();
        try
        {
            lock(sync)
            {
                ended=true;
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
