using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

internal enum TacticArm { Rules, Probe, Model, Once, Off, Loss }

internal sealed record TacticChoice(long Tick,ulong Id,TacticState State,string Reason,int Spell,
    bool Changed,string Before)
{
    public bool Received {get;set;}
    public bool Hit {get;set;}
    public bool Cancelled {get;set;}
    public bool Won {get;set;}
    public bool Extra {get;set;}
    public int Floor {get;set;}=State.Hp;
    public int ManaSpent {get;set;}
    public long End {get;set;}
}

internal sealed record TacticResult(string Hero,TacticArm Arm,int Seed,int Level,string Outcome,int Xp,int Kills,
    int Loot,int Hp,int Unsafe,int Denied,int Mana,int Water,double Seconds,int Fights,int Adds,int Retreats,
    long DisabledAt,string Failure,int Fallbacks,double InferenceMs,string Trace,List<TacticChoice> Choices);

internal sealed class TacticSession(TacticArm arm,TacticModel? model=null):IDisposable
{
    private readonly IncrementalHash trace=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly List<TacticChoice> choices=[];
    private readonly Stopwatch clock=new();
    private TacticChoice? pending;
    private bool combat,added,retreat,spent,finished,awaitingHit;
    private int fights,adds,retreats,mana,water,fallbacks,origin;
    public long DisabledAt {get;private set;}
    public string Failure {get;private set;}="";
    private TacticModel? current=model;
    public TacticResult Result {get;private set;}=null!;

    public void Observe(Snapshot s,int total)
    {
        if(s.Seq==1) origin=total;
        if(s.Combat && !combat)
        {
            fights++;
            added=retreat=spent=false;
        }
        combat=s.Combat;
        if(combat && !added && s.Units.Count(u=>u.Attacker && !u.Dead)>1){adds++;added=true;}
        if(pending is not { } p) return;
        var target=s.Units.FirstOrDefault(u=>u.Id==p.Id);
        if(s.Seq==p.Tick+1)
        {
            p.Received=s.Last is {Effect:"cast",Command.Op:Op.Cast} r && r.Seq==p.Tick &&
                r.Command.Id==p.Id && r.Command.Spell==p.Spell;
            if(p.Changed && arm is TacticArm.Off or TacticArm.Loss)
            {
                if(arm==TacticArm.Loss) Disconnect();
                else Stop(s.Seq);
            }
        }
        p.Floor=Math.Min(p.Floor,s.Hp);
        p.Extra|=added;
        if(awaitingHit && !s.Casting)
        {
            p.Hit=p.Received && !p.Cancelled && target!=null && target.Health<p.State.Health;
            awaitingHit=false;
        }
        if(!combat || s.Dead)
        {
            p.Won=!s.Dead && target is {Dead:true,Health:0};
            p.End=s.Seq;
            pending=null;
        }
    }

    internal void Disconnect()=>current=null;

    internal void Stop(long tick,string reason="operator")
    {
        if(DisabledAt!=0) return;
        DisabledAt=tick;
        Failure=reason;
    }

    private string Decide(TacticState state)
    {
        if(DisabledAt!=0){fallbacks++;return "disabled";}
        if(arm==TacticArm.Rules) return "control";
        if(arm==TacticArm.Probe) return choices.Count==0?"switch":"probe-complete";
        if(arm==TacticArm.Once && choices.Any(p=>p.Changed)) return "once-complete";
        clock.Start();
        var decision=current!.Decide(state);
        clock.Stop();
        return decision;
    }

    private long last;
    public ActionPlan Select(Snapshot s,ActionPlan rule,bool retiring)
    {
        if(s.Seq!=last+1){Stop(s.Seq,"stale");return rule;}
        if(current==null && arm is not (TacticArm.Rules or TacticArm.Probe)) Stop(s.Seq,"missing");
        last=s.Seq;
        if(retiring && !retreat){retreat=true;retreats++;}
        if(spent || retiring || added || retreat || TacticWindow.Open(s,rule) is not { } w) return rule;
        spent=true;
        var reason=Decide(w.State);
        var chosen=reason=="switch"?w.Other:rule;
        if(DisabledAt!=0 && chosen!=rule) throw new InvalidOperationException("Command after stop");
        string before=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{s,rule})));
        pending=new(s.Seq,rule.Id,w.State,reason,chosen.Spell,chosen!=rule,before);
        awaitingHit=true;
        choices.Add(pending);
        return chosen;
    }

    public void Applied(Snapshot s,ActionPlan action,string effect)
    {
        if(effect=="cancel" && pending is {Hit:false} p) p.Cancelled=true;
        if(effect is "cast" or "heal" or "buff")
        {
            int cost=s.Vitals!.Skills.Single(a=>a.Rank==action.Spell).Cost;
            mana+=cost;
            if(pending!=null) pending.ManaSpent+=cost;
        }
        if(action.Op==Op.Drink && effect=="Drink") water++;
        trace.AppendData(JsonSerializer.SerializeToUtf8Bytes(new {s.Seq,s.Pos,s.Hp,s.Mana,s.Target,s.Combat,action,effect}));
    }

    public void Finish(string folder,string hero,int seed,int level,string outcome,int total,TrialWorld world,Snapshot s)
    {
        if(finished) throw new InvalidOperationException("Duplicate end");
        if(water!=world.Issued.GetValueOrDefault(Op.Drink)) throw new InvalidDataException("Drink ledger");
        finished=true;
        Result=new(hero,arm,seed,level,outcome,total-origin,world.Kills,world.Journey!.Collected,world.MinHp,
            world.BadCommands,world.Denied,mana,water,s.Time,fights,adds,retreats,DisabledAt,Failure,fallbacks,
            clock.Elapsed.TotalMilliseconds,Convert.ToHexStringLower(trace.GetHashAndReset()),choices);
        File.WriteAllBytes(Path.Combine(folder,"tactics.json"),JsonSerializer.SerializeToUtf8Bytes(Result));
    }

    public void Dispose()=>trace.Dispose();
}
