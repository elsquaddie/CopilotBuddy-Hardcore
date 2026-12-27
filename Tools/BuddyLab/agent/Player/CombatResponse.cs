// One clock per director, independent of the selected unit, frame rate and proposal.
// An executor receipt is evidence of an attempt. Only a world change can end a stall.
internal sealed class CombatResponse
{
    private Snapshot? previous;
    private double useful,hit=-10,rate;
    private int denials;
    private ActionPlan? lastAttempt;
    private double retryAt;
    private (ulong id,int spell,double until) facing;
    private bool inCombat,review;
    private (ulong id,double at,int damage)? swing;
    private double? swingRate;
    public bool Review {get;private set;}
    public bool UnexplainedLoss {get;private set;}
    public bool Due {get;private set;}
    public bool Imminent {get;private set;}
    // A one-second alarm asks for a new decision. It is shorter than a
    // normal staff swing or a cast plus projectile travel.
    internal bool Stalled=>denials>=2 || Due && lastAttempt?.Op==Op.Cast ||
        previous!=null && previous.Time-useful>=4;
    internal double SoloRate(double fallback)=>swingRate is double pace && previous!=null &&
        swing is { } last && previous.Time-last.at<=2.6?Math.Min(pace,fallback):fallback;
    public bool Avoid(Op op,int spell=0)=>Due && lastAttempt is { } a && a.Op==op && a.Spell==spell;

    private static bool SameFight(Actor u,Actor old)=>u.Id==old.Id && u.Attacker && old.Attacker && !old.Dead;
    private static bool Effective(Snapshot s,Snapshot before)
    {
        if(s.Signals?.Any(e=>e is {Target:0,Kind:"heal"} ||
            e.Kind is "damage" or "aura" && s.Units.Any(a=>a.Id==e.Target && a.Attacker))==true) return true;
        if(s.Hp>before.Hp || s.HealthPoints>before.HealthPoints ||
            s.CombatTotals?.SelfHealing>before.CombatTotals?.SelfHealing ||
            s.Vitals?.Hot==true && before.Vitals?.Hot!=true) return true;
        if(s.Casting && (!before.Casting || s.Vitals?.CastingId!=before.Vitals?.CastingId) &&
            s.Vitals is { } life && life.Skills.Any(k=>k.Rank==life.CastingId && k.Base is 5176 or 8921 or 339)) return true;
        foreach(var u in s.Units.Where(u=>u.Attacker))
        {
            var old=before.Units.FirstOrDefault(a=>SameFight(u,a));
            if(old==null) continue;
            if(u.Dead || u.Stunned && !old.Stunned || u.Rooted && !old.Rooted ||
                u.Dotted && !old.Dotted || u.Hp<old.Hp || u.Health>0 && u.Health<old.Health ||
                s.AutoAttacking && !before.AutoAttacking && u.Melee && u.Id==s.Target) return true;
        }
        return false;
    }

    private static bool OpeningGap(Snapshot s,Snapshot before)
    {
        if(!s.Moving || s.Pos.Flat(before.Pos)<.25f) return false;
        bool seen=false;
        foreach(var u in s.Units.Where(u=>u.Attacker && !u.Dead))
        {
            var old=before.Units.FirstOrDefault(a=>SameFight(u,a));
            if(old==null || u.Pos.Flat(s.Pos)<=old.Pos.Flat(before.Pos)+.2f) return false;
            seen=true;
        }
        return seen;
    }

    private void Receipt(Snapshot s,Snapshot before)
    {
        if(s.Last is not { } r || r.Seq!=before.Seq || r.Effect is "stale" or "disconnected" or "stopped" or "preview")
            return;
        if(r.Command.Op is not (Op.Cast or Op.Heal or Op.Focus or Op.Stomp or Op.Melee or Op.Escape or Op.Kite or Op.CloseRange)) return;
        // The adapter briefly throttles requests after facing or retargeting.
        // No ability was attempted. The incoming-damage timer still runs.
        if(r.Effect is "target" or "face")
        {
            if(r.Command.Op==Op.Cast) facing=(r.Command.Id,r.Command.Spell,r.At+.35);
            return;
        }
        if(r.Effect=="held" && r.Command.Op==Op.Cast && facing.id==r.Command.Id &&
            facing.spell==r.Command.Spell && s.Time<facing.until) return;
        facing=default;
        lastAttempt=r.Command;
        if(r.Issued) {denials=0;return;}
        if(r.Effect is "busy" or "moving" && (s.Casting || s.Vitals is {Stunned:true} or {Gcd:true})) return;
        if(++denials>=2) retryAt=s.Time+1.5;
    }

    private void Incoming(Snapshot s,Snapshot before)
    {
        var damage=Math.Max(0,before.Hp-s.Hp);
        bool hitNow=damage>0 || s.HealthPoints<before.HealthPoints ||
            s.CombatTotals?.DamageEvents>before.CombatTotals?.DamageEvents ||
            s.RecentEnemyHit && s.MobHitAt>before.MobHitAt;
        if(hitNow)
        {
            // Only two comparable hits from the same isolated enemy describe
            // a swing interval. Never smooth burst damage, a new add or a crit.
            var foe=s.Units.FirstOrDefault(u=>u.Attacker && !u.Dead);
            swingRate=null;
            if(foe is {Melee:true,Elite:false} && damage is >0 and <=10 &&
                (!s.RecentEnemyHit || s.HitBy==foe.Id) &&
                !s.Units.Any(u=>u.Attacker && !u.Dead && u.Id!=foe.Id))
            {
                if(swing is { } old && old.id==foe.Id && s.Time-old.at is >=1.6 and <=2.6 &&
                    Math.Abs(old.damage-damage)<=3)
                    swingRate=Math.Max(old.damage,damage)/(s.Time-old.at-.2);
                swing=(foe.Id,s.Time,damage);
            }
            else swing=null;
            rate=Math.Max(rate*.75,damage/Math.Max(.9,s.Time-before.Time));
            hit=s.Time;
        }
        else if(s.Time-hit>2) rate=0;
    }

    internal void Observe(Snapshot s,bool fighting)
    {
        var before=previous;
        previous=s;
        Review=!fighting && review;
        UnexplainedLoss=!fighting && before!=null && before.Map==s.Map &&
            s.Time-before.Time<=2 && (s.Hp<before.Hp || s.HealthPoints<before.HealthPoints);
        if(!fighting || before==null || before.Map!=s.Map || !inCombat)
        {
            useful=s.Time;
            hit=s.RecentEnemyHit?s.MobHitAt:-10;
            retryAt=0;
            facing=default;
            rate=0;
            swing=null;
            swingRate=null;
            denials=0;
            lastAttempt=null;
            review=false;
            // The first blow may be the transition into combat itself.
            if(fighting && before!=null && before.Map==s.Map && s.Time-before.Time<=2) Incoming(s,before);
        }
        else
        {
            if(s.Time>=retryAt && denials>=2) denials=0;
            Incoming(s,before);
            Receipt(s,before);
            if(Effective(s,before) || OpeningGap(s,before))
            {
                useful=s.Time;
                denials=0;
                lastAttempt=null;
            }
        }
        inCombat=fighting;
        review|=fighting && (s.Ui.Pane!=Pane.None || before is {Ui.Pane:not Pane.None} ||
            s.Last?.Command.Op is Op.Claim or Op.Accept or Op.Gather or Op.TakeLoot or Op.Learn or Op.Sell or Op.Equip);
        Imminent=fighting && rate>0 && s.Hp-rate<=35;
        Due=fighting && (denials>=2 || Imminent || s.Time-hit<=2 && s.Time-useful>=1);
    }
}
