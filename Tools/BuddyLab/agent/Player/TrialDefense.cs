// Local sensitivity study. Neither this policy nor its omniscient metrics
// are part of the client. Timings are in seconds, distances in game yards.
internal sealed record DefenseConditions(double Damage,double Reaction,double RootDuration);

internal sealed partial class TrialWorld
{
    private enum Rescue { Bind, Stomp, Growth }
    private sealed record Missile(Unit Source,ThreatAbility Spell);
    private readonly PriorityQueue<Missile,double> missiles=new();
    private readonly Dictionary<(Unit,int),double> readyAt=[];
    private (Rescue skill,Unit? foe,double end)? rescue;
    private bool bear,opening,renew;
    private int RescueSpell=>rescue?.skill switch
    {
        Rescue.Bind=>1062,Rescue.Stomp=>20549,Rescue.Growth=>8939,_=>0
    };
    private readonly Queue<(double at,double damage)> losses=new();
    private double snared,incapacitated,decisionAt,nextSwing,nextGrowth;
    private int growthTicks;
    private Unit? focus;
    internal int Snares {get;private set;}
    internal int Shots {get;private set;}
    internal int HeldShots {get;private set;}
    internal int Stomps {get;private set;}

    private int Cost(int percent)=>CampaignStats.BaseMana(Spec.Level)*percent/100;
    private void Pay(int percent)
    {
        mana-=Cost(percent);
        if(mana<0) throw new InvalidDataException("Unfunded defense");
        recovery.Spent(now);
    }

    private void Incoming(Unit unit,DefenseConditions conditions)
    {
        double raw=CampaignStats.Damage(unit.State.Entry,unit.State.Level);
        var amount=Math.Max(1,Math.Round(raw*conditions.Damage*(bear?.68:.9)));
        hp-=amount;
        losses.Enqueue((now,amount));
        TrimLosses();
        HitsTaken++;
    }

    private static bool Reaches(ThreatAbility a,double d)=>d>=a.MinRange && d<=a.Range;

    private void AdvanceThreat(Unit u,double d,double dt,DefenseConditions conditions)
    {
        var abilities=ThreatBook.For(u.State.Entry);
        bool holdsRange=false;
        foreach(var spell in abilities)
        {
            var key=(u,spell.Spell);
            if(!readyAt.TryGetValue(key,out double ready))
                readyAt[key]=ready=now+spell.Delay+(spell.MaxDelay-spell.Delay)*random.NextDouble();
            if(!Reaches(spell,d)) continue;
            holdsRange|=spell.Ranged;
            if(now<ready) continue;
            var arrival=now+spell.Cast+(spell.Speed>0?d/spell.Speed:0);
            missiles.Enqueue(new(u,spell),arrival);
            readyAt[key]=spell.Repeat==0?double.PositiveInfinity:
                now+spell.Cast+spell.Repeat+(spell.MaxRepeat-spell.Repeat)*random.NextDouble();
            if(spell.Ranged)
            {
                Shots++;
                if(now<u.RootUntil) HeldShots++;
            }
        }
        if(holdsRange) return;
        if(d>4 && now>=u.RootUntil)
            u.State=u.State with {Pos=u.State.Pos.Toward(pos,(float)Math.Min(u.Speed*dt,d-3))};
        if(d<=4.5 && now>=u.NextHit)
        {
            u.NextHit=now+u.Swing;
            Incoming(u,conditions);
        }
    }

    private void ResolveDefense()
    {
        var scenario=Spec.Encounter!;
        var conditions=scenario.Defense!;
        while(missiles.TryPeek(out var hit,out double dueTime) && now>=dueTime)
        {
            missiles.Dequeue();
            if(hit.Spell.Ranged) Incoming(hit.Source,conditions);
            if(Dead) return;
            if(hit.Spell.Hold<=0) continue;
            destination=null;
            if(hit.Spell.Stun)
            {
                incapacitated=Math.Max(incapacitated,now+hit.Spell.Hold);
                rescue=null;
            }
            else
            {
                snared=Math.Max(snared,now+hit.Spell.Hold);
                Snares++;
            }
        }
        if(growthTicks>0 && now>=nextGrowth)
        {
            hp=Math.Min(Spec.Hp,hp+37);
            growthTicks--;
            nextGrowth+=3;
        }
        if(rescue is not { } cast || now<cast.end) return;
        rescue=null;
        switch(cast.skill)
        {
            case Rescue.Bind:
                if(cast.foe is not {State.Dead:false} foe || pos.Distance(foe.State.Pos)>30) break;
                Pay(7);
                foreach(var other in enemies) other.RootUntil=0;
                foe.RootUntil=now+conditions.RootDuration;
                Roots++;
                break;
            case Rescue.Stomp:
                stompUntil=now+120;
                Stomps++;
                foreach(var u in enemies.Where(u=>!u.State.Dead && pos.Distance(u.State.Pos)<=8).Take(5))
                    u.StunnedUntil=now+2;
                break;
            case Rescue.Growth:
                if(scenario.InterruptHeal && !Interrupted) {Interrupted=true;break;}
                Pay(29);
                hp=Math.Min(Spec.Hp,hp+239+3*(Spec.Level-24)+healing.Next(1,36));
                nextGrowth=now+3;
                growthTicks=7;
                Heals++;
                renew=true;
                break;
        }
    }

    private void Begin(Rescue action,double seconds,Unit? targetUnit=null)
    {
        destination=null;
        rescue=(action,targetUnit,now+seconds);
        if(action!=Rescue.Stomp) gcd=now+1.5;
    }

    private void Shift()
    {
        Pay(35);
        bear=true;
        snared=0;
        gcd=now+1.5;
    }

    // Commit to actual short strides. A request to run cannot end an encounter.
    private void AdvanceTo(Point to)
    {
        if(now<snared) return;
        destination=pos.Toward(to,Math.Min(6,pos.Distance(to)));
        lastMotion=now;
    }

    private void LeaveGroup(Unit[] threats)
    {
        if(now<snared && mana>=Cost(35) && now>=gcd) Shift();
        if(now<snared) return;
        var closest=threats.MinBy(u=>pos.Distance(u.State.Pos))!.State.Pos;
        var away=pos with {X=2*pos.X-closest.X,Y=2*pos.Y-closest.Y};
        AdvanceTo(away);
    }

    // Hold enough for a protected heal. Re-evaluate after a failed cast,
    // and avoid refreshing an active periodic effect.
    private bool Treat(Unit[] threats,int threshold)
    {
        if(renew)
        {
            renew=false;
            if(!recovery.Active && mana>=Cost(18)+Cost(35) && hp<Spec.Hp*.85)
            {
                Pay(18);
                recovery.Apply(2090,now);
                gcd=now+1.5;
                return true;
            }
        }
        if(Percent(hp,Spec.Hp)>threshold || mana<Cost(29) || growthTicks>0 && hp>Spec.Hp*.35) return false;
        if(bear) {bear=false;destination=null;return true;}
        if(now>=stompUntil && threats.Any(u=>pos.Distance(u.State.Pos)<=8))
            Begin(Rescue.Stomp,.5);
        else Begin(Rescue.Growth,2);
        return true;
    }

    // A fallback only for the comparison arm. Use recent losses and already
    // observed mana, never scheduled missiles or future outcomes.
    private void TrimLosses()
    {
        while(losses.TryPeek(out var hit) && now-hit.at>3) losses.Dequeue();
    }

    private bool Losing()
    {
        TrimLosses();
        var damage=losses.Sum(l=>l.damage);
        return damage>0 && hp<=2*damage && (mana<Cost(29) || hp<=damage);
    }

    internal void Defend(int threshold,bool bind,bool leave,bool fallback=false)
    {
        var conditions=Spec.Encounter!.Defense!;
        if(Dead || now<decisionAt || rescue!=null || now<incapacitated || !Fighting) return;
        decisionAt=now+conditions.Reaction;
        var threats=enemies.Where(u=>u.State.Attacker && !u.State.Dead).ToArray();
        if(!opening)
        {
            opening=true;
            var isolate=threats.Where(u=>pos.Distance(u.State.Pos) is >8 and <=30)
                .OrderBy(u=>ThreatBook.For(u.State.Entry).Any(s=>s.Ranged))
                .ThenByDescending(u=>pos.Distance(u.State.Pos)).FirstOrDefault();
            if(bind && threats.Length>1 && isolate!=null && mana>=Cost(7)+Cost(35))
            {
                Begin(Rescue.Bind,1.5,isolate);
                return;
            }
        }
        if(leave || fallback && Losing()) retreated=true;
        if(retreated) {LeaveGroup(threats);return;}
        if(now<gcd || Treat(threats,threshold)) return;
        if(!bear && mana>=Cost(35)+Cost(29)) Shift();
        var free=threats.Where(u=>now>=u.RootUntil).ToArray();
        if(focus==null || !free.Contains(focus))
            focus=free.OrderBy(u=>pos.Distance(u.State.Pos)).FirstOrDefault()??threats[0];
        if(pos.Distance(focus.State.Pos)>4.5) {AdvanceTo(focus.State.Pos);return;}
        destination=null;
        if(now<nextSwing) return;
        if(now<focus.RootUntil && threats.Length>1) throw new InvalidDataException("Broke crowd control");
        Strike(focus,bear?Spec.Hit:Spec.Hit/2);
        nextSwing=now+2.5;
    }
}
