using System.Globalization;

// All IDs in the v2 ledger are strings except catalogued spell/quest IDs.
// Snapshot.Time and Receipt.At retain the v1 monotonic seconds on the wire.
internal sealed record ControlTicket(string Name,int Seconds)
{
    public static ControlTicket? Parse(string text,string session,int pid,long now,bool allowDelayedStop=false)
    {
        var parts=text.Trim().Split(' ');
        if(parts.Length!=5 || parts[0]!=session || parts[1]!=pid.ToString(CultureInfo.InvariantCulture) ||
            !long.TryParse(parts[2],out var expires) || expires>now+15 ||
            expires<now && !(allowDelayedStop && parts[3]=="stop") ||
            !int.TryParse(parts[4],out var seconds)) return null;
        if(parts[3]!="stop" && !(parts[3] is "f31" or "field-external" && seconds==0) && (seconds<1 || seconds>(parts[3]=="level"?900:180))) return null;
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
            age_ms=double.IsFinite(ageMs)?(double?)ageMs:null,action=a.Op.ToString(),reason=a.Reason,episode=a.Episode,
            combat=s.Combat,hp_pct=s.Hp,mana_pct=s.Mana,damage_events=s.CombatTotals?.DamageEvents,
            damage_total=s.CombatTotals?.Damage,self_healing=s.CombatTotals?.SelfHealing,
            direct_source_id=s.RecentEnemyHit?s.HitBy.ToString(CultureInfo.InvariantCulture):null,hit_ms=s.RecentEnemyHit?s.MobHitAt*1000:(double?)null,
            casting_id=s.Vitals?.CastingId,stunned=s.Vitals?.Stunned,rooted=s.Vitals?.Rooted,
            gcd=s.Vitals?.Gcd,auto_attack=s.AutoAttacking,
            alternatives,confidence=(double?)null,reconsider="next_snapshot_or_stop",target_id=Target(a,hero),
            quest_id=a.Quest>0?(int?)a.Quest:null,destination_yd=a.Point,
            spell_id=k?.Base,rank_spell_id=a.Spell>0?(int?)a.Spell:null,rank=k?.RankLabel,
            form=s.Form,required_form=k?.RequiredForm,cost=k?.Cost,cooldown_ms=k?.CooldownMs,
            cooldown_age_ms=(s.Time-k?.CooldownAt)*1000,cast_ms=k?.CastMs,range_yd=k?.Range,unavailable,
            sent=result is "pending" or "rejected",accepted=result=="pending",adapter=r.Effect,result
        };
    }
}

// The GCD can appear before CastingId. During that gap a move cancels a
// stationary heal. Dispatch is evidence of an attempt, never of HP restored.
internal sealed class HealStartup
{
    internal const double StartWindow=.48;
    private int rank,map;
    private double until;

    internal void Sent(Snapshot s,Receipt receipt)
    {
        if(!receipt.Issued || receipt.Command.Op!=Op.Heal ||
            s.Vitals?.Skills.FirstOrDefault(k=>k.Rank==receipt.Command.Spell) is not
                {Base:5185 or 8936,CastMs:>0} skill) return;
        rank=skill.Rank;
        map=s.Map;
        until=receipt.At+StartWindow;
    }

    internal bool Pending(Snapshot s)
    {
        if(rank==0) return false;
        if(s.Map==map && s.Time<until && !s.Casting && !s.Dead &&
            s.Vitals is {Stunned:false,Silenced:false} &&
            s.Signals?.Any(e=>e.Rank==rank && (e is {Target:0,Kind:"heal"} or {Kind:"interrupted"}))!=true)
            return true;
        rank=0;
        return false;
    }
}

// A named handle enforces one adapter per character even across processes. Unlike
// ownership of a thread mutex, the lifetime of this handle can end on the Stop thread.
internal sealed class ExecutionLane : IDisposable
{
    private readonly Mutex lease;
    private readonly HealStartup healing=new();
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
    // Restoring the second game tick must not discard a freshly validated
    // self-heal. A lost tick or a change of window mode still invalidates it.
    internal static bool SameWindow(Snapshot s,Snapshot f,ActionPlan action)=>s.Window==f.Window ||
        action is {TelemetryDefense:true,Op:Op.Heal,Id:0} &&
        (s.Window,f.Window) is (FieldWindow.TelemetryPending,FieldWindow.TelemetryReady) or
            (FieldWindow.MinimizedPending,FieldWindow.MinimizedReady) &&
        FieldSafety.Background(f) && FieldSafety.DefenseAllowed(s,action) && FieldSafety.DefenseAllowed(f,action);

    internal static bool Current(Snapshot s,Snapshot f,Answer answer)
    {
        if(answer.Seq!=s.Seq || f.Seq<=s.Seq || !double.IsFinite(f.Time) || f.Time<s.Time || f.Dead || f.Blocked ||
            !(s.Pos.Distance(f.Pos)<=2) || s.Map!=f.Map || s.Zone!=f.Zone || s.Chief!=f.Chief ||
            s.Blocked!=f.Blocked || s.Returning!=f.Returning || s.Guarding!=f.Guarding ||
            s.Combat!=f.Combat || s.Hunt!=f.Hunt || s.Delivery!=f.Delivery || s.Rite!=f.Rite ||
            s.Ui.Pane!=f.Ui.Pane || s.Ui.Quest!=f.Ui.Quest || s.Form!=f.Form ||
            !(s.Journal??[]).SequenceEqual(f.Journal??[])) return false;
        var a=answer.Action;
        if(a.Op==Op.Kite && s.Units.Any(u=>u.Id==a.Id && u.Rooted) &&
            (!f.Units.Any(u=>u.Id==a.Id && u.Attacker && !u.Dead && u.Rooted) ||
             !f.Units.Any(u=>u.Id!=a.Id && u.Attacker && !u.Dead))) return false;
        if(a.Op is Op.MakeRoom or Op.MergeWater or Op.Potion or Op.Bandage or Op.OpenAid or Op.MakeBandage or Op.CloseAid &&
            (!FieldSafety.Allowed(s,a) || !FieldSafety.Allowed(f,a))) return false;
        if(!SameWindow(s,f,a) || s.Window is FieldWindow.MinimizedReady or FieldWindow.TelemetryReady &&
            (!FieldSafety.Background(s) || !FieldSafety.Background(f))) return false;
        if((a.HuntApproach || a.Op==Op.Walk && a.GuardedSource!=0) &&
            (a.Op!=Op.Walk || !FieldSafety.Allowed(f,a))) return false;
        if(a.Op==Op.CloseRange && (!FieldSafety.Allowed(s,a) || !FieldSafety.Allowed(f,a))) return false;
        if(LootEvidence.Owned(s,a) && (!LootEvidence.Owned(f,a) || f.LinkRecovering ||
            !f.Units.Any(u=>u.Id==a.Id && u.Reach && u.Pos.Distance(f.Pos)<=3.75f) ||
            !FieldSafety.Allowed(f,a))) return false;
        if(a.Op==Op.Cast && a.Forecast!=null)
        {
            // Never convert an obsolete opener into a defensive cast. An
            // attacker can be visible one pulse before the Combat flag.
            var before=s.Units.FirstOrDefault(u=>u.Id==a.Id);
            var mob=f.Units.FirstOrDefault(u=>u.Id==a.Id);
            if(before==null || mob==null || before.Entry!=mob.Entry || before.Level!=mob.Level ||
                s.Level!=f.Level || s.CarefulHunt!=f.CarefulHunt || f.Hp<s.Hp ||
                f.HealthPoints<s.HealthPoints || f.Moving || f.Combat || f.Units.Any(u=>u.Attacker && !u.Dead) ||
                !FieldSafety.Opening(s,a) || !FieldSafety.Opening(f,a) ||
                f.Vitals?.Skills.Any(k=>k.Rank==a.Spell && k.Base is 5176 or 8921 &&
                    k.InRange(f.Pos.Distance(mob.Pos),a.GuardedSource==0))!=true) return false;
        }
        if(a.TrailOrigin!=null && (s.HitBy!=f.HitBy || !FieldSafety.Allowed(f,a))) return false;
        if(a.TelemetryDefense && (!FieldSafety.DefenseAllowed(s,a) || !FieldSafety.DefenseAllowed(f,a))) return false;
        if(a.Op is Op.Cast or Op.Focus or Op.Melee && !f.Units.Any(u=>u.Id==a.Id && !u.Dead)) return false;
        if(a.Op is not (Op.Heal or Op.Cast or Op.Stomp)) return true;
        var skill=f.Vitals?.Skills.FirstOrDefault(k=>k.Rank==a.Spell);
        // An already active fight may acquire another attacker without a
        // Combat transition. Reconsider damage spells before a new rescue
        // window is lost. Keep heals, control and withdrawal independent.
        if(a is {Op:Op.Cast,Forecast:null} && skill?.Base is 5176 or 8921 &&
            (s.Combat || s.Units.Any(u=>u.Attacker && !u.Dead)) &&
            (f.Hp<s.Hp || f.HealthPoints<s.HealthPoints ||
             f.Units.Any(u=>u.Attacker && !u.Dead && !s.Units.Any(old=>old.Id==u.Id && old.Attacker && !old.Dead))))
            return false;
        if(a.Op==Op.Heal && skill?.Base==774 && !FieldSafety.SelfHeal(f,774)) return false;
        return skill!=null && skill.Ready && skill.Cost<=f.Vitals!.Mana &&
            s.Vitals?.Skills.Any(k=>k.Rank==a.Spell && k.Base==skill.Base)==true;
    }
    // No adapter or clock reads. Offline replay uses this same final guard.
    internal static string Check(Snapshot f,ActionPlan a,double now,double ageMs,bool valid,bool stopped)
    {
        var gate=DecisionV2.Gate(ageMs,valid && (!a.TelemetryDefense || ageMs<250),stopped:stopped);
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
            bool starting=healing.Pending(f);
            if(gate=="ready" && a.Op is Op.Walk or Op.Kite or Op.Escape or Op.CloseRange && (starting || f.Casting))
                gate="busy";
            string effect=gate!="ready"?gate:preview?"preview":send(a);
            var receipt=new Receipt(s.Seq,answer.Action,effect,clock?.Invoke()??now,ageMs);
            healing.Sent(f,receipt);
            return receipt;
        }
    }
}
