using System.Globalization;

// All IDs in the v2 ledger are strings except catalogued spell/quest IDs.
// Snapshot.Time and Receipt.At retain the v1 monotonic seconds on the wire.
internal sealed record ControlTicket(string Name,int Seconds)
{
    public static ControlTicket? Parse(string text,string session,int pid,long now)
    {
        var parts=text.Trim().Split(' ');
        if(parts.Length!=5 || parts[0]!=session || parts[1]!=pid.ToString(CultureInfo.InvariantCulture) ||
            !long.TryParse(parts[2],out var expires) || expires<now || expires>now+15 ||
            !int.TryParse(parts[4],out var seconds)) return null;
        if(parts[3]!="stop" && (seconds<1 || seconds>(parts[3]=="level"?900:180))) return null;
        return new(parts[3],seconds);
    }
}

internal enum Failure { None, Immune, Resisted, Interrupted, Obstacle, NoLos }

internal static class DecisionV2
{
    public const int Schema=2;
    public static string Gate(double ageMs,bool sameSnapshot,bool connected=true,bool stopped=false,
        bool blocked=false,bool visible=true)
    {
        if(stopped) return "stopped";
        if(!connected) return "disconnected";
        if(!sameSnapshot || !(ageMs>=0 && ageMs<=250)) return "stale";
        if(blocked) return "obstacle";
        return visible?"ready":"no_los";
    }
    public static string Resolve(string gate,bool sent,bool accepted,bool confirmed,Failure failure=Failure.None)
    {
        if(gate!="ready") return gate;
        if(failure!=Failure.None) return failure==Failure.NoLos?"no_los":failure.ToString().ToLowerInvariant();
        if(!sent) return "dropped";
        if(!accepted) return "rejected";
        return confirmed?"confirmed":"pending";
    }

    public static bool Cooling(Ability k,double at)=>k.CooldownMs is >0 &&
        (k.CooldownAt==null || (at-k.CooldownAt.Value)*1000<k.CooldownMs);
    // This is the observed capability set, not a claim that a tactical branch ran.
    internal static string? Unavailable(Ability k,Vital v,Snapshot s,double? now=null)
    {
        if(!k.Ready || v.Gcd || Cooling(k,now??s.Time)) return "cooldown";
        if(k.RequiredForm!=null && k.RequiredForm!=s.Form) return "form";
        if(v.Mana<k.Cost) return "mana";
        if(v.Stunned || v.Silenced || s.Casting) return "busy";
        if(k.CastMs>0 && s.Moving) return "moving";
        if(k.Base==20549 && !s.CanStomp) return "stomp_conditions";
        return null;
    }

    public static string Outcome(Receipt r)
    {
        if(r.Command.Op is Op.Wait or Op.Done or Op.Stop) return r.Effect=="idle"?"idle":r.Effect;
        return r.Effect switch
        {
            "stale" or "disconnected" or "stopped" or "no_los" or "preview"=>r.Effect,
            "blocked" or "exit-blocked" or "jump-failed"=>"obstacle",
            "following" or "jump-pending" or "jump-airborne" or "jump-landed" or "arrived"=>"continuing",
            "face" or "target"=>"preparing",
            _=>Resolve("ready",r.Issued || r.Effect=="cast-rejected",r.Issued,false)
        };
    }
    public static string Id(long seq)=>seq.ToString(CultureInfo.InvariantCulture);
    private static string? Target(ActionPlan a,string hero)=>a.Op is Op.Heal or Op.Stomp?hero:
        a.Id==0?null:a.Id.ToString(CultureInfo.InvariantCulture);
    public static object Describe(Snapshot s,Receipt r,string run,string hero,double ageMs)
    {
        var a=r.Command;
        var k=s.Vitals?.Skills.FirstOrDefault(x=>x.Rank==a.Spell);
        var result=Outcome(r);
        var alternatives=s.Vitals?.Skills.Where(x=>x.Rank!=a.Spell).Select(x=>new
        {
            spell_id=x.Base,rank_spell_id=x.Rank,reason=Unavailable(x,s.Vitals,s)??"not_selected"
        }).ToArray();
        // A deterministic policy has no calibrated confidence. Do not copy its risk estimate.
        var unavailable=new List<string>{"confidence","server_threat","rng"};
        if(s.Vitals==null) unavailable.Add("alternatives");
        if(s.Signals==null) unavailable.Add("combat_log");
        if(k!=null && k.CooldownMs==null) unavailable.Add("cooldown_ms");
        if(k!=null && k.RequiredForm==null) unavailable.Add("required_form");
        var id=Id(r.Seq);
        return new
        {
            schema_version=Schema,source="bridge",run,hero_id=hero,seq=s.Seq,snapshot_id=Id(s.Seq),@event="decision",
            decision_id=id,command_id=id,ms=r.At*1000,snapshot_ms=s.Time*1000,
            age_ms=double.IsFinite(ageMs)?(double?)ageMs:null,action=a.Op.ToString(),reason=a.Reason,
            alternatives,confidence=(double?)null,reconsider="next_snapshot_or_stop",target_id=Target(a,hero),
            quest_id=a.Quest>0?(int?)a.Quest:null,destination_yd=a.Point,
            spell_id=k?.Base,rank_spell_id=a.Spell>0?(int?)a.Spell:null,rank=k?.RankLabel,
            form=s.Form,required_form=k?.RequiredForm,cost=k?.Cost,cooldown_ms=k?.CooldownMs,
            cooldown_age_ms=(s.Time-k?.CooldownAt)*1000,cast_ms=k?.CastMs,range_yd=k?.Range,unavailable,
            sent=result is "pending" or "rejected",accepted=result=="pending",adapter=r.Effect,result
        };
    }
}

// A named handle enforces one adapter per character even across processes. Unlike
// ownership of a thread mutex, the lifetime of this handle can end on the Stop thread.
internal sealed class ExecutionLane : IDisposable
{
    private readonly Mutex lease;
    private readonly object sync=new();
    private volatile bool stopped;
    public ExecutionLane(string key)
    {
        lease=new Mutex(false,"BuddyLab.Decision."+key,out bool first);
        if(first) return;
        lease.Dispose();
        throw new InvalidOperationException("Character already has an executor.");
    }
    public void Dispose()
    {
        stopped=true;
        lock(sync) lease.Dispose();
    }
    internal static bool Current(Snapshot s,Snapshot f,Answer answer)
    {
        if(answer.Seq!=s.Seq || f.Seq<=s.Seq || !double.IsFinite(f.Time) || f.Time<s.Time || f.Dead || f.Blocked ||
            !(s.Pos.Distance(f.Pos)<=2) || s.Map!=f.Map || s.Zone!=f.Zone || s.Chief!=f.Chief ||
            s.Blocked!=f.Blocked || s.Returning!=f.Returning || s.Guarding!=f.Guarding ||
            s.Combat!=f.Combat || s.Hunt!=f.Hunt || s.Delivery!=f.Delivery || s.Rite!=f.Rite ||
            s.Ui.Pane!=f.Ui.Pane || s.Ui.Quest!=f.Ui.Quest || s.Form!=f.Form ||
            !(s.Journal??[]).SequenceEqual(f.Journal??[])) return false;
        var a=answer.Action;
        if(a.Op is Op.Cast or Op.Focus or Op.Melee && !f.Units.Any(u=>u.Id==a.Id && !u.Dead)) return false;
        if(a.Op is not (Op.Heal or Op.Cast or Op.Stomp)) return true;
        var skill=f.Vitals?.Skills.FirstOrDefault(k=>k.Rank==a.Spell);
        return skill!=null && skill.Ready && skill.Cost<=f.Vitals!.Mana &&
            s.Vitals?.Skills.Any(k=>k.Rank==a.Spell && k.Base==skill.Base)==true;
    }
    // No adapter or clock reads. Offline replay uses this same final guard.
    internal static string Check(Snapshot f,ActionPlan a,double now,double ageMs,bool valid,bool stopped)
    {
        var gate=DecisionV2.Gate(ageMs,valid,stopped:stopped);
        if(gate=="ready" && a.Op is Op.Cast or Op.Heal or Op.Stomp &&
            f.Vitals?.Skills.FirstOrDefault(k=>k.Rank==a.Spell) is { } spell)
        {
            // The fresh observation can acquire a stun or silence after planning.
            // Do not send or start an effect ledger for a blocked capability.
            return DecisionV2.Unavailable(spell,f.Vitals!,f,now)??gate;
        }
        return gate;
    }

    public Receipt Run(Snapshot s,Snapshot f,Answer answer,double ageMs,bool invalid,Func<ActionPlan,string> send,
        Func<double>? clock=null,bool preview=false,Func<bool>? cancelled=null)
    {
        lock(sync)
        {
            bool valid=!invalid && Current(s,f,answer);
            bool cancelledNow=cancelled?.Invoke()==true;
            double now=clock?.Invoke()??(s.Time+ageMs/1000);
            if(clock!=null) ageMs=(now-s.Time)*1000;
            var a=answer.Action;
            var gate=Check(f,a,now,ageMs,valid,stopped || cancelledNow);
            string effect=gate!="ready"?gate:preview?"preview":send(a);
            return new(s.Seq,answer.Action,effect,clock?.Invoke()??now,ageMs);
        }
    }
}
