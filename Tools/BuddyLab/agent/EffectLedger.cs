using System.Globalization;

// Small, non-identifying subset of Wrath combat events. Ignore unknown formats.
// Destination 0 is self. Null is reserved for an interrupted own cast with no target in the event.
internal sealed record SpellSignal(int Rank,ulong? Target,string Kind)
{
    private static bool GuidValue(object value,out ulong guid)
    {
        guid=0;
        return value is string id && id.StartsWith("0x",StringComparison.OrdinalIgnoreCase) &&
            ulong.TryParse(id.AsSpan(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out guid);
    }
    public static SpellSignal? Decode(object[] args,ulong owner)
    {
        if(args.Length<11 || args[1] is not string kind || !GuidValue(args[5],out var target)) return null;
        if(kind=="SPELL_INTERRUPT" && target==owner && args.Length>11 && args[11] is double interrupted)
            return new((int)interrupted,null,"interrupted");
        if(!GuidValue(args[2],out var source) || source!=owner || args[8] is not double rank) return null;
        var effect=kind switch
        {
            "SPELL_HEAL"=>"heal",
            "SPELL_DAMAGE"=>"damage",
            "SPELL_AURA_APPLIED" or "SPELL_AURA_REFRESH"=>"aura",
            "SPELL_MISSED" when args.Length>11 && args[11] is "IMMUNE"=>"immune",
            "SPELL_MISSED" when args.Length>11 && args[11] is "RESIST"=>"resisted",
            _=>null
        };
        return effect==null?null:new((int)rank,target==owner?0:target,effect);
    }
}

internal sealed record Resolution(long Seq,string Result,string Evidence);
internal sealed class EffectLedger
{
    private sealed record Pending(Receipt Receipt,Snapshot Before,double Until);
    private readonly List<Pending> pending=[];
    public void Start(Receipt r,Snapshot before)
    {
        if(DecisionV2.Outcome(r)!="pending") return;
        double cast=(before.Vitals?.Skills.FirstOrDefault(k=>k.Rank==r.Command.Spell)?.CastMs??0)/1000d;
        pending.Add(new(r,before,r.At+cast+3));
    }
    public IEnumerable<Resolution> End(string reason)
    {
        var rows=pending.Select(p=>new Resolution(p.Receipt.Seq,reason,"ended_before_readback")).ToArray();
        pending.Clear();
        return rows;
    }
    public IEnumerable<Resolution> Observe(Snapshot s)
    {
        if(pending.Count==0) yield break;
        // Each combat signal can settle at most one command.
        var signals=s.Signals?.ToList()??[];
        foreach(var item in pending.ToArray())
        {
            var r=item.Receipt;
            if(s.Seq<=item.Before.Seq || s.Time<=r.At) continue;
            var outcome=s.Time>item.Until?new Resolution(r.Seq,"unknown","expired"):Read(item,s,signals);
            if(outcome==null) continue;
            pending.Remove(item);
            yield return outcome;
        }
    }
    private static Resolution? Read(Pending p,Snapshot s,List<SpellSignal> signals)
    {
        var r=p.Receipt;
        var a=r.Command;
        var before=p.Before;
        if(a.Spell>0)
        {
            ulong target=a.Op is Op.Heal or Op.Stomp?0:a.Id;
            var signal=signals.FirstOrDefault(e=>e.Rank==a.Spell &&
                (e.Target==target || e is {Target:null,Kind:"interrupted"}));
            if(signal!=null)
            {
                signals.Remove(signal);
                var failure=signal.Kind switch {
                    "immune"=>Failure.Immune,"resisted"=>Failure.Resisted,"interrupted"=>Failure.Interrupted,_=>Failure.None};
                return new(r.Seq,DecisionV2.Resolve("ready",true,true,signal.Kind is "heal" or "aura" or "damage",failure),
                    "combat_log_"+signal.Kind);
            }
        }
        string? proof=a.Op switch
        {
            Op.Heal or Op.Cast=>Aura(a,before,s),
            Op.Focus when before.Target!=a.Id && s.Target==a.Id=>"target_changed",
            Op.Accept when before.Status(a.Quest)==Stage.Absent && s.Status(a.Quest) is Stage.Active or Stage.Ready=>"journal_added",
            Op.Claim when before.Status(a.Quest) is Stage.Active or Stage.Ready && s.Status(a.Quest)==Stage.Rewarded=>"rewarded",
            Op.Walk or Op.Kite or Op.Escape when a.Point is Point goal && before.Map==s.Map &&
                before.Pos.Distance(goal)-s.Pos.Distance(goal)>.5f=>"progress_yd",
            Op.Drink when before.Bag?.Drinking==false && s.Bag?.Drinking==true=>"drinking",
            Op.Eat when before.Bag?.Eating==false && s.Bag?.Eating==true=>"eating",
            Op.Halt when before.Moving && !s.Moving=>"halted",
            _=>null
        };
        return proof==null?null:new(r.Seq,"confirmed",proof);
    }
    private static string? Aura(ActionPlan a,Snapshot before,Snapshot now)
    {
        var skill=before.Vitals?.Skills.FirstOrDefault(k=>k.Rank==a.Spell);
        var old=before.Units.FirstOrDefault(u=>u.Id==a.Id);
        var next=now.Units.FirstOrDefault(u=>u.Id==a.Id);
        return skill?.Base switch
        {
            774 when before.Vitals?.Hot==false && now.Vitals?.Hot==true=>"hot_applied",
            467 when before.Vitals?.Thorns==false && now.Vitals?.Thorns==true=>"thorns_applied",
            1126 when before.Vitals?.Mark==false && now.Vitals?.Mark==true=>"mark_applied",
            339 when old?.Rooted==false && next?.Rooted==true=>"root_applied",
            8921 when old?.Dotted==false && next?.Dotted==true=>"dot_applied",
            _=>null
        };
    }
}
