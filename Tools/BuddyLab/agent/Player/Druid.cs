internal sealed class Druid
{
    private double lastSample,loss,rootAt=-20,decline,moonAt=-20;
    private float sampledRange;
    private bool openingGap;
    private ulong moonTarget;
    private (ulong id,int rank,double at)? lastShot;
    private (ulong focus,ulong other)? controlled;
    private ulong watched;
    private (ulong id,Point end,double until)? closing;
    private bool exposed,escaping,cornered;
    private double kiteUntil,soloSince=-1;
    private ulong kiteEnemy;
    private Point stride;
    private double stompAt=-100,stompBlocked,hotSent=-10,hotRetry,retreatSince;
    private ulong coveredEnemy;
    private double coverUntil;
    private readonly EscapeRoute exit=new();
    internal CombatResponse Response { get; }=new();
    public void Warm(Snapshot s)=>exit.Warm(s);
    public bool Loading=>exit.Loading;
    internal Terrain? Ground(Snapshot s)=>exit.Current(s);
    public Point? OpeningStep(Snapshot s,Actor target,Point? road=null)=>exit.OpeningStep(s,target,road);
    public Point[]? Prepare(Snapshot s,Actor enemy,IntentPlanner strategy,bool resource=false)=>exit.Prepare(s,enemy,strategy,resource);
    internal bool HasExit(Snapshot s,Actor enemy,IntentPlanner strategy)=>exit.Prepare(s,enemy,strategy,true,preview:true) is {Length:3};
    private readonly Queue<(double time,int hp,int enemy)> samples=new();
    public void Sent(Snapshot s,Receipt receipt)
    {
        if(receipt.Effect is "busy" or "moving" or "form" or "stomp_conditions") return;
        if(receipt.Command.Op==Op.Cast)
        {
            int spell=receipt.Command.Spell;
            if(receipt.Issued)
            {
                lastShot=(receipt.Command.Id,spell,receipt.At);
                if(receipt.Command.Forecast is { } plan)
                {
                    forecast=plan;
                    forecastFor=receipt.Command.Id;
                    opened=receipt.At;
                    reservedHot=s.Vitals is {Hot:false} v?CombatBook.Learned(v,774)?.Cost??0:0;
                }
                denied=0;
            }
            else if(receipt.Effect is "cast-rejected")
            {
                denied=deniedSpell==spell?denied+1:1;
                deniedSpell=spell;
                if(denied>=3){blockedSpell=spell;blockedUntil=receipt.At+1.5;denied=0;}
            }
        }
        if(receipt.Command.Op==Op.Stomp)
        {
            if(receipt.Issued)
            {
                stompAt=receipt.At;
                coveredEnemy=watched;
                int castMs=s.Vitals?.Skills.FirstOrDefault(k=>k.Base==20549)?.CastMs??0;
                coverUntil=stompAt+Math.Clamp(castMs,0,500)/1000.0+.7;
            }
            if(receipt.Issued || receipt.Effect=="cast-rejected") stompBlocked=receipt.At+(receipt.Issued?4:1);
        }
        if(receipt.Command.Op==Op.Heal && s.Vitals?.Skills.Any(k=>k.Base==774 && k.Rank==receipt.Command.Spell)==true)
        {
            if(receipt.Issued) {hotSent=receipt.At;hotRetry=receipt.At+1.6;}
            else if(receipt.Effect=="cast-rejected") hotRetry=receipt.At+.35;
        }
        if(receipt.Effect=="cast" && s.Vitals?.Skills.Any(k=>k.Base==339 && k.Rank==receipt.Command.Spell)==true)
        {
            rootAt=receipt.At;
            if(watched!=0 && watched!=receipt.Command.Id) controlled=(watched,receipt.Command.Id);
        }
        if(receipt.Effect=="cast" && s.Vitals?.Skills.Any(k=>k.Base==8921 && k.Rank==receipt.Command.Spell)==true)
        {moonAt=receipt.At;moonTarget=receipt.Command.Id;}
    }
    private int oldHp=100;
    private Forecast? forecast;
    private ulong forecastFor;
    private double opened;
    private int reservedHot;
    private int denied;
    private int deniedSpell,blockedSpell;
    private double blockedUntil;
    private Ability? Ready(Snapshot s,int id,int reserve=0)=>
        new CombatBook(s).Prepare(id,reserve) is {} k && (s.Time>=blockedUntil || k.Rank!=blockedSpell)?k:null;

    private ulong Focus(Snapshot s)
    {
        // Controlling another attacker must not retarget the damage rotation,
        // even if the adapter observed a different current target or last hit.
        if(forecast?.Plan is {} plan) controlled=(plan.Focus,plan.Other);
        if(controlled is not {} pair) return 0;
        if(s.Units.Any(u=>u.Id==pair.focus && u.Attacker && !u.Dead) &&
            s.Units.Any(u=>u.Id==pair.other && u.Attacker && !u.Dead)) return pair.focus;
        controlled=null;
        return 0;
    }
    public Actor? Threat(Snapshot s)
    {
        exit.Observe(s);
        ulong focus=Focus(s);
        var target=s.Units.Where(a=>a.Attacker && !a.Dead).OrderByDescending(u=>u.Id==focus && !u.Rooted)
            .ThenBy(u=>u.Stunned)
            .ThenBy(u=>u.Rooted)
            .ThenByDescending(u=>u.Hp<=15 && (u.Melee || u.Sight))
            .ThenByDescending(u=>u.Melee || u.Sight && u.Pos.Distance(s.Pos)<=s.OpeningRange+.5f)
            .ThenByDescending(u=>s.RecentEnemyHit && s.HitBy==u.Id)
            .ThenByDescending(u=>u.Id==watched).ThenByDescending(u=>u.Id==s.Target)
            .ThenBy(u=>u.Hp*.25+u.Pos.Distance(s.Pos)).FirstOrDefault();
        if(target==null || target.Id!=watched || s.Time-lastSample>1.5)
        {
            if(target==null || target.Id!=watched) closing=null;
            samples.Clear();
            watched=target?.Id??0;
            lastSample=s.Time;
            oldHp=s.Hp;
            loss=decline=0;
            sampledRange=target?.Pos.Flat(s.Pos)??0;
            openingGap=false;
        }
        // A rooted attacker can still shoot or cast. Only a stun prevents both.
        exposed=s.Units.Count(ActiveThreat)>1;
        if(!exposed) separating=null;
        if(target!=null && s.Time-lastSample>=.18)
        {
            samples.Enqueue((s.Time,s.Hp,target.Hp));
            while(samples.Count>1 && s.Time-samples.Peek().time>5) samples.Dequeue();
            var first=samples.Peek();
            double span=s.Time-first.time;
            double spike=Math.Max(0,oldHp-s.Hp)/Math.Max(.9,s.Time-lastSample);
            loss=Math.Max(Math.Max(loss*.78,spike),Math.Max(0,first.hp-s.Hp)/Math.Max(1.5,span));
            decline=span<1.5?0:Math.Max(0,first.enemy-target.Hp)/span;
            float range=target.Pos.Flat(s.Pos);
            openingGap=range>sampledRange+.4f && s.Hp>=oldHp;
            sampledRange=range;
            lastSample=s.Time;
            oldHp=s.Hp;
        }
        if(!s.Combat && target==null)
        {
            escaping=cornered=false;
            coveredEnemy=0;
            soloSince=-1;
            kiteEnemy=0;
            if(s.Time-opened>6) forecast=null;
        }
        return target;
    }

    private static bool ActiveThreat(Actor u)=>u.Attacker && !u.Dead && !u.Stunned;

    // Use the learned costs even while a spell is temporarily unavailable.
    // Keep two direct heals and a mobile heal when several enemies can hit.
    internal static int GroupReserve(Vital life)=>CombatBook.Reserve(life,2,true);

    private int Budget(Snapshot s,Actor enemy)
    {
        var life=s.Vitals!;
        // A prepared HoT is included in the opening reserve. Once present,
        // its actual cost is already reflected in current mana.
        int need=CombatBook.Reserve(life,exposed || s.Hp<65?2:1,exposed);
        if(forecastFor==enemy.Id && forecast!=null && enemy.Hp>25)
            need=Math.Max(need,forecast.Reserve-(life.Hot?reservedHot:0));
        if(cornered && life.Mana<need)
            return CombatBook.HealCost(life)<=life.Mana?CombatBook.HealCost(life):0;
        return need;
    }

    // Compare two clocks over several hits. One crit or an almost finished
    // opponent is insufficient evidence to abandon an otherwise winnable fight.
    internal static bool Surrounded(Snapshot s)=>s.Work!=null && s.Units.Count(u=>u.Attacker && !u.Dead)>3;

    // A prepared exit is a prediction. If a patrol enters the corridor,
    // switch to Disengage, whose navigation tests alternative legs against
    // the latest attackers. After a kill use the normal single-enemy policy.
    internal bool BrokenPlan(Snapshot s)
    {
        if(forecast is not {Plan:{} p,Exit:{} path} || !exposed) return false;
        var focus=s.Units.FirstOrDefault(u=>u.Id==p.Focus && !u.Dead && u.Attacker);
        var other=s.Units.FirstOrDefault(u=>u.Id==p.Other && !u.Dead && u.Attacker);
        if(focus==null && other==null) return false;
        if(focus==null || other==null || s.LinkRecovering || s.Map!=p.Map ||
            s.Units.Any(u=>u.Attacker && !u.Dead && u.Id!=p.Other && u.Id!=p.Focus) ||
            !focus.KnownMelee || !other.KnownMelee || focus.Ranged || other.Ranged ||
            s.Vitals is not {} v || v.Mana<GroupReserve(v)) return true;
        if(p.RootRank!=0 && !other.Rooted)
        {
            var root=v.Skills.FirstOrDefault(k=>k.Rank==p.RootRank && k.Base==339);
            if(root==null || other.RootImmune || s.Travel?.Outdoors!=true) return true;
            if(rootAt>=opened && s.Time-rootAt>root.CastMs*.001+.35 &&
                (focus.Health>CampaignStats.MinimumHit(s.Level,p.WrathRank) || s.Hp<75 ||
                 Ready(s,5176,GroupReserve(v))==null)) return true;
            if(rootAt<opened && !v.Gcd && !s.Casting && !s.Moving &&
                (!EncounterPlan.Controllable(s,other,root) || root.Cost+GroupReserve(v)>v.Mana)) return true;
        }
        var frame=s;
        foreach(var step in path)
        {
            if(Passage.Unsafe(frame,step,escaping:true)) return true;
            frame=frame with {Pos=step};
        }
        return false;
    }

    // A late estimate is not itself an interruption. Keep only the single
    // observed cast that can end the overrun and leave a complete heal safe.
    private bool CompletingShot(Snapshot s,Actor enemy)
    {
        if(!s.Casting || enemy.Health<=0 || !enemy.Sight || s.Target!=enemy.Id ||
            lastShot is not {} shot || shot.id!=enemy.Id || s.Vitals is not {} v ||
            v.CastingId!=shot.rank || new CombatBook(s).Known(5176) is not {} spell ||
            spell.Rank!=shot.rank || (long)spell.Cost+Budget(s,enemy)>v.Mana ||
            s.Signals?.Any(e=>e.Kind=="interrupted" && e.Rank==shot.rank)==true) return false;
        double elapsed=s.Time-shot.at;
        if(elapsed<0 || elapsed>spell.CastMs*.001+HealStartup.StartWindow) return false;
        int hit=CampaignStats.MinimumHit(s.Level,spell.Rank);
        if(hit<=0 || (long)(enemy.Health-hit)*enemy.Hp>45L*enemy.Health) return false;
        // The first part of the cast has already elapsed. Charging for a
        // second, full cast here can falsely turn a winning race into a loss.
        double remaining=Math.Max(0,BattleForecast.CastTime(spell,CombatRotation.Delay(s))-elapsed);
        return PressAttack(s,enemy,remaining);
    }

    private bool Outmatched(Snapshot s,Actor enemy)
    {
        if(Surrounded(s) || BrokenPlan(s)) return true;
        if(s.Vitals==null || s.Journal==null || enemy.Stunned && !exposed) return false;
        if(exposed)
        {
            var attackers=s.Units.Where(ActiveThreat).ToArray();
            var life=s.Vitals;
            int attack=CombatBook.Learned(life,5176)?.Cost??0;
            bool pair=attackers.Length==2 && attackers.All(u=>!u.Elite && u.Level<=s.Level+1);
            bool overwhelmed=life.MaxHealth>0 && attackers.Sum(u=>u.Health)>life.MaxHealth*1.2 &&
                (s.Mana<(pair?55:85) || s.Hp<=(pair?65:80) || attackers.Any(u=>u.Elite));
            // Start looking for an exit before the next attack consumes the reserve.
            int budget=GroupReserve(life);
            bool noReserve=budget>0 && life.Mana<(long)budget+attack && attackers.Any(u=>u.Hp>=35);
            if(overwhelmed || noReserve || attackers.Length>=3 &&
                (s.Hp<=80 || s.Mana<75 || attackers.Any(u=>u.Elite || u.Level>s.Level))) return true;
        }
        if(!exposed && enemy.Hp<=12 && s.Hp>=35) return false;
        if(forecast is { } planned && forecastFor==enemy.Id && s.Time-opened>planned.Seconds+2 && enemy.Hp>45 &&
            (s.Hp<=70 || s.Vitals.Mana<planned.Reserve || exposed))
        {
            // The escape routine also waits for a direct heal. Do not latch a
            // retreat on the pre-heal HP when only the time estimate ran out.
            bool healing=s.Hp>40 && !enemy.Elite && s.Vitals.Mana>=planned.Reserve &&
                s.Units.Count(u=>u.Attacker && !u.Dead)==1 &&
                (s.Casting && s.Vitals.Skills.Any(k=>k.Base==5185 && k.Rank==s.Vitals.CastingId) ||
                 AwaitingCover(s,enemy));
            if(!healing && !CompletingShot(s,enemy)) return true;
        }
        // The first hit may be theirs. A single +2 does not become a losing
        // fight just because we have no record of casting the opener.
        if(enemy.Hp>30 && s.Hp<=80 && (enemy.Elite || enemy.Level>s.Level+1))
        {
            if(enemy.Elite || enemy.Level>s.Level+Snapshot.QuestLevelGap || exposed) return true;
            bool plannedSolo=forecastFor==enemy.Id && forecast!=null;
            // In an unplanned melee fight at the emergency-heal threshold,
            // reserve a way out while the heal is on cooldown or interrupted.
            if(!plannedSolo && (!s.CarefulHunt || s.Units.Count(u=>u.Attacker && !u.Dead)!=1 ||
                enemy.Melee && s.Hp<=44 && enemy.Hp>s.Hp ||
                s.Vitals.Skills.FirstOrDefault(k=>k.Base==5185) is not {Cost:>0} heal ||
                s.Vitals.Mana<heal.Cost || AfterHeal(s,heal)<Forecast.SafetyReserve)) return true;
        }
        if(s.Hp<=36 && (enemy.Hp>=34 || exposed) && Ready(s,5185)==null) return true;
        // An incoming stun temporarily suppresses Ready() for every spell. While no action is
        // possible, wait for the projectile and re-evaluate on the first controllable frame.
        if(s.Vitals.Stunned && !exposed && s.Hp>40) return false;
        if(samples.Count<3 || s.Time-samples.Peek().time<2.4 || s.Hp>68) return false;
        var first=samples.Peek();
        double incoming=(first.hp-s.Hp)/(s.Time-first.time);
        if(incoming<3.5 || first.hp-s.Hp<14) return false;
        double remaining=(s.Hp-22)/incoming;
        double finish=enemy.Hp/Math.Max(1,decline);
        return (exposed && s.Hp<=60 && enemy.Hp>25 || s.Hp<=52 && enemy.Hp>36 ||
            Ready(s,5185)==null && enemy.Hp>30) && remaining+2<finish;
    }
    public bool Retreating=>escaping;

    // One more attack is affordable only if we can still complete a heal
    // afterwards. Recheck on every hit, even between two weapon swings.
    private bool PressAttack(Snapshot s,Actor? enemy,double? remainingAttack=null)
    {
        if(enemy is not {Attacker:true,Dead:false,Elite:false} || escaping || !s.Combat ||
            enemy.Level>s.Level+Snapshot.QuestLevelGap || s.Hp<=52 || Response.Imminent || Response.Stalled ||
            s.Vitals is not {Stunned:false,Silenced:false} ||
            s.Units.Any(a=>a.Id!=enemy.Id && a.Attacker && !a.Dead)) return false;
        var heal=Ready(s,5185);
        bool lastSwing=enemy.Melee && enemy.Hp<=12 && s.Hp>=70;
        if(heal==null && !lastSwing) return false;
        var wrath=Ready(s,5176,heal?.Cost??0);
        if(!enemy.Melee && (!enemy.Sight || wrath==null || !wrath.InRange(s.Pos.Distance(enemy.Pos)))) return false;
        double pressure=Response.SoloRate(loss);
        var rotation=new CombatRotation(s,enemy,pressure,decline);
        double cost=pressure*((remainingAttack??rotation.UntilAttack(wrath))+CombatRotation.UntilHeal(s,heal));
        if(s.Hp-cost<=32 || AwaitingCover(s,enemy)) return false;
        // Do not spend a defensive stun on another attack in a close fight.
        // A stronger opponent can take away our lead during the next two casts.
        if((UnderPressure(s,enemy) || StompLanded(s,enemy)) &&
            (s.Hp<=68 || s.Hp-enemy.Hp<=Math.Max(SignificantLoss,cost))) return false;
        // Do not wait for a low threshold when the target is winning a
        // sustained damage race or the next hit could exhaust the reserve.
        if(s.Hp<=68 && pressure>=3.5 && decline>0 && (s.Hp-32)/pressure<enemy.Hp/decline) return false;
        return true;
    }

    private (ulong id,Point end,double until)? separating;
    private bool BankMobile(Snapshot s)=>forecast?.Plan is {BankMobile:true} p && exposed &&
        !s.LinkRecovering && !escaping && !Response.Imminent && s.Hp>=85 && s.Map==p.Map &&
        s.Time-opened<=p.FirstKill && s.Vitals is {} v && v.Mana>=GroupReserve(v) &&
        s.Units.Count(u=>u.Attacker && !u.Dead)==2 &&
        s.Units.Any(u=>u.Id==p.Focus && u.Attacker && !u.Dead) &&
        s.Units.Any(u=>u.Id==p.Other && u.Attacker && !u.Dead);

    internal ActionPlan? SplitPair(Snapshot s,Actor? focus)
    {
        if(focus==null || escaping || s.LinkRecovering || s.Casting || s.Hp<60 || s.Blocked ||
            s.Vitals is not {Stunned:false,Rooted:false} v || s.Ui.Pane!=Pane.None ||
            s.Units.Count(u=>u.Attacker && !u.Dead)!=2 || focus.Elite || focus.Level>s.Level+1 ||
            focus.Hp<=15 || focus.Rooted || Response.Imminent) return null;
        var other=s.Units.FirstOrDefault(u=>u.Id!=focus.Id && ActiveThreat(u));
        if(other==null || other.Elite || other.Level>s.Level+1 || other.Ranged || other.RootImmune) return null;
        if(forecast?.Plan is {} pair)
        {
            if(focus.Id!=pair.Focus || other.Id!=pair.Other || pair.RootRank==0) return null;
            if(!other.Rooted && rootAt>=opened)
            {
                if(s.Time-rootAt<1.85) return new(Op.Wait,"проверяю корни на втором противнике");
                return null;
            }
        }
        if(other.Rooted)
        {
            if(other.Pos.Flat(s.Pos)>=9)
            {
                if(s.Moving) return new(Op.Halt,"дистанция для боя с первым противником");
                if(!v.Gcd && (v.Hot || forecast?.Plan!=null) && s.Hp>=68 && !UnderPressure(s,focus) &&
                    AfterHeal(s,Ready(s,5185))>=52 && Ready(s,5176,GroupReserve(v))!=null)
                {
                    var strike=Fight(s,focus,true);
                    if(strike.Op==Op.Cast && !Response.Avoid(strike.Op,strike.Spell))
                        return strike with {Reason="второй в корнях · добиваю первого"};
                }
                return null;
            }
            if(separating is not { } leg || leg.id!=other.Id)
            {
                if(exit.Next(s) is not Point end || end.Flat(other.Pos)<9 ||
                    end.Flat(focus.Pos)>s.OpeningRange || !s.SafeEscape(end)) return null;
                separating=leg=(other.Id,end,s.Time+1.9);
            }
            if(s.Time<leg.until && s.Pos.Flat(leg.end)>1 &&
                s.Motion?.State is not ("blocked" or "stalled") && s.SafeEscape(leg.end))
                return new(Op.Kite,"корни подтверждены · отхожу от второго, сохраняю первую цель",Id:other.Id,Point:leg.end);
            return s.Moving?new(Op.Halt,"дистанция для боя с первым противником"):null;
        }
        separating=null;
        if(s.Moving || v.Gcd || s.Hp<68 || s.Time-rootAt<5 || !v.Hot && Ready(s,774)!=null && !BankMobile(s) ||
            !new CombatBook(s).RootTarget(other) ||
            Ready(s,339,GroupReserve(v)) is not { } root || Response.Avoid(Op.Cast,root.Rank) ||
            AfterHeal(s,root)<48 || DecisionV2.Unavailable(root,v,s)!=null) return null;
        var order=new ActionPlan(Op.Cast,"сдержать второго противника",IntentPlanner.For(other,s),other.Id,Spell:root.Rank);
        return FieldSafety.Allowed(s,order)?order:null;
    }

    internal ActionPlan? FirstResponse(Snapshot s,Actor? threat)
    {
        if(s.Casting || s.Vitals is not {Gcd:false} v || s.Ui.Pane==Pane.Other ||
            s.Bag?.BindPrompt==true || s.Blocked || s.Dead) return null;
        if(threat!=null && s.Units.Count(u=>u.Attacker && !u.Dead)>=3 && Outmatched(s,threat)) return null;
        if(!v.Hot && s.Time>=hotRetry && FieldSafety.InGroupCombat(s) && !BankMobile(s) &&
            Ready(s,774) is { } hot && DecisionV2.Unavailable(hot,v,s)==null &&
            !Response.Avoid(Op.Heal,hot.Rank))
            return new(Op.Heal,"омоложение при нескольких нападающих",Spell:hot.Rank);
        // With unstable reads the follow-up to a stun can arrive too late.
        if(!escaping && s.LinkRecovering && s.Hp<=60 && !s.Moving && Ready(s,5185) is { } heal &&
            DecisionV2.Unavailable(heal,v,s)==null && !Response.Avoid(Op.Heal,heal.Rank))
            return new(Op.Heal,"связь нестабильна · лечусь без задержки на оглушение",Spell:heal.Rank);
        return null;
    }

    private ActionPlan? EmergencyHeal(Snapshot s)
    {
        if(s.Hp>=85 || s.Vitals is not {Gcd:false} v) return null;
        var direct=Ready(s,5185);
        var hot=!v.Hot && s.Time>=hotRetry?Ready(s,774):null;
        if(hot!=null && !Response.Avoid(Op.Heal,hot.Rank) &&
            (direct==null || s.Moving || Response.Imminent || Response.Avoid(Op.Heal,direct.Rank)))
            return new(Op.Heal,"срочная защита · омоложение",Spell:hot.Rank);
        if(direct==null || Response.Avoid(Op.Heal,direct.Rank)) return null;
        if(s.Moving) return new(Op.Halt,"остановка для срочного лечения");
        return new(Op.Heal,"входящий урон · лечусь до следующего попадания",Spell:direct.Rank);
    }

    // Preserve the endpoint while moving. Never extend the deadline just
    // because the client accepted another click-to-move request.
    internal ActionPlan? CloseRange(Snapshot s,Actor? enemy)
    {
        if(enemy is not {Attacker:true,Sight:true,Melee:false,Elite:false} || exposed || escaping ||
            s.Hp<70 || s.Casting || Response.Imminent || s.Vitals is not {Rooted:false} ||
            s.Ui.Pane!=Pane.None || Outmatched(s,enemy) || Ground(s) is not { } terrain) return null;
        int reserve=Budget(s,enemy);
        var spell=Ready(s,5176,reserve);
        if(spell==null || spell.Range<=0) return null;
        float gap=s.Pos.Distance(enemy.Pos)-spell.Range;
        if(gap<=0)
        {
            if(closing==null) return null;
            closing=null;
            return s.Moving?new(Op.Halt,"на дистанции заклинания · остановка для атаки"):null;
        }
        if(gap>8 || s.Hp-Response.SoloRate(loss)*(gap/7+.5+spell.CastMs/1000d)<50) return null;
        if(closing is not { } move || move.id!=enemy.Id)
        {
            var aim=s.Pos.Toward(enemy.Pos,gap+2);
            if(EscapeRoute.Walkable(terrain,s.Pos,aim) is not { } step) return null;
            move=(enemy.Id,step,s.Time+2.6);
            closing=move;
        }
        if(s.Time>=move.until) return null;
        var action=new ActionPlan(Op.CloseRange,"сближение до дальности заклинания",IntentPlanner.For(enemy,s),
            enemy.Id,move.end,Spell:spell.Rank);
        return FieldSafety.Allowed(s,action)?action:null;
    }

    // This is a fresh choice after a stall. A hidden shooter never licenses a
    // strike against another nearby hostile or an unverified movement order.
    internal ActionPlan? Alternative(Snapshot s,Actor? enemy,bool defenseOnly)
    {
        if(!Response.Due || s.Casting || s.Vitals is not {Stunned:false} v) return null;
        if(v.Gcd && !Response.Imminent) return null;
        if(PressAttack(s,enemy)) return null;
        if(enemy!=null && AwaitingCover(s,enemy) && !Response.Imminent) return null;
        // A recent spike can keep Imminent true even after the only attacker
        // is stunned. Leave the protected cast to Fight / Disengage. Avoiding
        // a duplicate Stomp must not suppress its short readback wait.
        if(enemy!=null && StompLanded(s,enemy) && !s.Moving && !exposed &&
            Ready(s,5185) is { } touch && !Response.Avoid(Op.Heal,touch.Rank)) return null;
        if(enemy!=null && CoverHeal(s,enemy) is { } cover && !Response.Avoid(cover.Op,cover.Spell)) return cover;
        // Below the cover-heal window, another unconfirmed stun can cost
        // the last usable heal. Keep control as a fallback if healing is blocked.
        if(s.Hp<43 && EmergencyHeal(s) is { } urgent) return urgent;
        if(s.CanStomp && !Response.Avoid(Op.Stomp,20549) && s.Time>=stompBlocked &&
            (Response.Imminent || s.Hp<65) && Ready(s,20549)!=null)
            return new(Op.Stomp,"входящий урон · выиграть время для защиты",Spell:20549);
        if(EmergencyHeal(s) is { } heal) return heal;
        if(enemy==null) return defenseOnly?null:StartWithdrawal(s,exit.ReturnToTrail(s));
        if(!s.Moving && !v.Gcd && !escaping)
        {
            var attack=Fight(s,enemy,true);
            if(attack.Op is Op.Cast or Op.Melee && !Response.Avoid(attack.Op,attack.Spell) &&
                FieldSafety.CombatPane(s,attack)) return attack;
            if(enemy.Melee && !Response.Avoid(Op.Melee) && !(s.AutoAttacking && s.Target==enemy.Id) &&
                !new CombatBook(s).Held(enemy.Id))
            {
                var melee=new ActionPlan(Op.Melee,"нет подтверждения заклинания · удар вблизи",Id:enemy.Id);
                if(FieldSafety.CombatPane(s,melee)) return melee;
            }
        }
        if(defenseOnly || Response.Avoid(Op.Escape)) return null;
        if(exit.Next(s) is not { } step) return null;
        return StartWithdrawal(s,new(Op.Escape,"нет полезного ответа · уйти из-под огня по проверенному пути",Point:step));
    }

    private ActionPlan? StartWithdrawal(Snapshot s,ActionPlan? action)
    {
        if(action!=null && !escaping) BeginRetreat(s);
        return action;
    }

    private void BeginRetreat(Snapshot s)
    {
        escaping=true;
        retreatSince=s.Time;
        soloSince=-1;
        kiteEnemy=0;
        cornered=false;
    }

    // Use the global cooldown after a successful instant attack. A short
    // reposition is not a retreat and must never defer the current objective.
    public ActionPlan? Kite(Snapshot s,Actor enemy)
    {
        if(kiteEnemy!=0 && (s.Time>=kiteUntil || enemy.Id!=kiteEnemy || exposed || s.Hp<70 ||
            !enemy.Sight || enemy.Pos.Distance(s.Pos)>15 || s.Vitals is not {Rooted:false,Gcd:true}))
        {
            kiteEnemy=0;
            if(s.Moving) return new(Op.Halt,"вернуться к атаке после разрыва дистанции");
            return null;
        }
        if(kiteEnemy==0)
        {
            if(escaping || exposed || enemy.Id!=moonTarget || s.Time-moonAt is <0 or >.3 ||
                s.Hp<70 || s.Mana<45 || enemy.Hp<40 || !enemy.Melee || !enemy.Sight ||
                s.Vitals is not {Rooted:false,Gcd:true} || s.Units.Count(u=>u.Attacker && !u.Dead)!=1) return null;
            if(exit.Next(s) is not { } gap) return null;
            // Click-to-move can finish its destination after releasing control.
            // Fix a single endpoint rather than extending the stride every frame.
            stride=s.Pos.Toward(gap,Math.Min(8,gap.Distance(s.Pos)));
            if(!s.SafeEscape(stride,false) || stride.Flat(enemy.Pos)<enemy.Pos.Flat(s.Pos)+3) return null;
            kiteEnemy=enemy.Id;
            kiteUntil=moonAt+1.24;
        }
        if(s.Pos.Flat(stride)>1 && s.Motion?.State is not ("blocked" or "stalled") && s.SafeEscape(stride,false))
            return new(Op.Kite,"отрыв на перезарядке",Id:enemy.Id,Point:stride);
        kiteEnemy=0;
        return s.Moving?new(Op.Halt,"путь для отрыва закрылся"):null;
    }

    // A withdrawal remains armed until the hit is confirmed. Spending the GCD
    // on a last instant is safe only if a miss still leaves time and mana to heal.
    internal ActionPlan? LastImpact(Snapshot s,Actor? enemy)
    {
        if(!s.Combat || s.Dead || s.Blocked || s.LinkRecovering || s.Guarding || s.Parking ||
            s.Returning || s.Casting || s.Ui.Pane!=Pane.None || s.Hp<60 || Response.Imminent ||
            s.Vitals is not {Stunned:false,Silenced:false,Gcd:false,CastingId:0,MaxHealth:>0} v ||
            enemy is not {Id:>0,Attacker:true,Dead:false,Elite:false,Hostile:true,Sight:true,
                Dotted:false,Health:>0,Hp:>0 and <=7} || enemy.Id!=s.Target ||
            enemy.Level<=0 || enemy.Level>s.Level+Snapshot.QuestLevelGap ||
            s.Units.Any(u=>u.Id!=enemy.Id && !u.Dead && (u.Attacker ||
                u.Hostile && Math.Min(u.Pos.Flat(s.Pos),s.Ahead(u).Flat(s.Pos))<Passage.Buffer(u))) ||
            Ready(s,5185) is not {Cost:>0} heal ||
            Ready(s,8921,Math.Max(Budget(s,enemy),heal.Cost)) is not {CastMs:0,Cost:>0} moon ||
            !moon.InRange(s.Pos.Distance(enemy.Pos)) || DecisionV2.Unavailable(moon,v,s)!=null ||
            Response.Avoid(Op.Cast,moon.Rank) || lastShot is {} sent && sent.id==enemy.Id &&
                sent.rank==moon.Rank && s.Time-sent.at<1.6) return null;
        var rotation=new CombatRotation(s,enemy,Response.SoloRate(loss),decline);
        if(!rotation.InstantFinish(moon,new CombatBook(s).Known(5176)) ||
            rotation.After(1.5+CombatRotation.UntilHeal(s,heal))<=Forecast.SafetyReserve) return null;
        var action=new ActionPlan(Op.Cast,"добиваю преследователя мгновенным ударом",
            IntentPlanner.For(enemy,s),enemy.Id,Spell:moon.Rank);
        return FieldSafety.Allowed(s,action)?action:null;
    }

    private bool CanResume(Snapshot s,Actor enemy)
    {
        if(s.Vitals is not {MaxHealth:>0} life || life.Stunned || enemy.Elite || enemy.Level>Snapshot.ExperienceCeiling(s.Level) ||
            enemy.Health<=0 || enemy.Health>life.MaxHealth*.65 || s.Hp<72 || s.Mana<50 ||
            loss>5 || !enemy.Sight || enemy.Pos.Distance(s.Pos)>27 ||
            s.Units.Any(u=>u.Attacker && !u.Dead && u.Id!=enemy.Id) ||
            s.Units.Any(u=>!u.Attacker && u.Hostile && !u.Dead &&
                Math.Min(u.Pos.Flat(s.Pos),s.Ahead(u).Flat(s.Pos))<Passage.Buffer(u)) ||
            Ready(s,5185) is not { } heal || Ready(s,5176,heal.Cost) is not { } hit ||
            life.Mana<heal.Cost+hit.Cost*3)
        {soloSince=-1;return false;}
        if(soloSince<0) soloSince=s.Time;
        return s.Time-soloSince>=.65;
    }
    public ActionPlan? Disengage(Snapshot s,Actor? enemy,bool waiting)
    {
        if(!escaping)
        {
            if(enemy==null || !Outmatched(s,enemy)) return null;
            BeginRetreat(s);
        }
        else if(enemy!=null && CanResume(s,enemy))
        {
            escaping=cornered=false;
            return s.Moving?new(Op.Halt,"остался один посильный преследователь"):null;
        }
        if(s.Vitals is not { } v) return null;
        if(s.Casting)
        {
            if(cornered) return DuringCast(s);
            if(v.Skills.Any(k=>k.Base==5176 && k.Rank==v.CastingId) && (s.Hp<80 || exposed))
                return new(Op.CancelCast,"прервать атаку для отхода",Spell:v.CastingId);
            return new(Op.Wait,"заканчиваю защитное заклинание");
        }
        if(v.Stunned) return new(Op.Wait,"жду окончания оглушения при отходе");
        if(enemy==null) return Recover(s,true)??exit.ReturnToTrail(s)??
            new(s.Moving?Op.Halt:Op.Wait,"проверяю окончание погони и доступность безопасного следа");
        bool stunned=s.Units.Any(u=>u.Attacker && !u.Dead && u.Stunned);
        bool close=s.Units.Any(u=>u.Attacker && !u.Dead && !u.Stunned && u.Pos.Distance(s.Pos)<7);
        // A walkable escape route does not mean that the pursuer is falling
        // behind. Leave time to stop and finish a direct heal, even with a HoT.
        bool gaining=s.Moving && openingGap && enemy.Stunned && !exposed && v.Hot &&
            s.Hp>44 && enemy.Pos.Flat(s.Pos)>=9 && s.Units.Count(u=>u.Attacker && !u.Dead)==1;
        bool protectedCast=StompLanded(s,enemy) &&
            s.Hp<=60 && !s.Moving && !exposed && !v.Hot && enemy.Pos.Distance(s.Pos)<7;
        if(!gaining && Ready(s,5185) is { } rescue && (!v.Gcd || protectedCast) &&
            (protectedCast || s.Hp<=44 || UnderPressure(s,enemy) || s.Time-retreatSince>=2 && s.Hp<=60 &&
                (close || s.Hp-loss*(rescue.CastMs/1000.0+.5)<=50 || enemy.Pos.Distance(s.Pos)<12)))
        {
            if(v.Gcd) return new(Op.Wait,"жду готовности лечения под прикрытием");
            if(waiting) return new(Op.Wait,"проверяю применение лечения при отходе");
            if(s.Moving) return new(Op.Halt,"остановка для лечения при преследовании");
            if(s.Hp>41 && AwaitingCover(s,enemy)) return new(Op.Wait,"проверяю оглушение перед лечением");
            if(close && s.Time>=stompBlocked && s.CanStomp && Ready(s,20549)!=null && s.Hp-loss*1.2>=32)
                return new(Op.Stomp,"прикрываю лечение при преследовании",Spell:20549);
            return new(Op.Heal,"целительное прикосновение при преследовании",Spell:rescue.Rank);
        }
        // The enemy may have stunned us first. Measure the combo from our own heal,
        // not the start of the stun that prevented us from acting.
        bool fresh=s.Time-retreatSince<2.4 || s.Time-hotSent<1.6 && s.Hp>=55;
        if(!stunned && !v.Hot && s.Hp<85 && !v.Gcd && s.Time>=hotRetry && !waiting &&
            (s.Hp>35 || !s.CanStomp) && Ready(s,774) is { } hot)
            return new(Op.Heal,"омоложение перед отходом",Spell:hot.Rank);
        if(close && !s.Moving && s.Time>=stompBlocked && s.CanStomp && Ready(s,20549)!=null)
            return new(Op.Stomp,"оглушить преследователя для отрыва",Spell:20549);
        if(!stunned && s.Time-stompAt<.7) return new(Op.Wait,"проверяю оглушение преследователя");
        if(close && fresh && !s.Moving && s.Hp>=45 && s.Time-hotSent<1.55 && v.StompReady && v.Gcd)
            return new(Op.Wait,"готовлю оглушение после омоложения");
        if(exit.Next(s) is { } step)
        {
            cornered=false;
            return new(Op.Escape,stunned?"использую оглушение для отрыва":"разрываю дистанцию по свободному пути",Point:step);
        }
        // A new attacker may close every exit. Continue the full defensive
        // rotation while searching again, without starting another pull.
        cornered=true;
        if(s.Moving) return new(Op.Halt,"проход закрылся, защищаюсь на месте");
        if(waiting) return new(Op.Wait,"жду подтверждения защиты");
        if(Recover(s,true) is { } heal) return heal;
        var foe=s.Units.Where(u=>!u.Dead && u.Attacker && (u.Melee || u.Sight))
            .OrderBy(u=>u.Rooted && !u.Melee).ThenBy(u=>u.Health>0?u.Health:u.Hp).FirstOrDefault()??enemy;
        return Fight(s,foe,true);
    }
    private bool StompLanded(Snapshot s,Actor enemy)=>enemy.Stunned && enemy.Id==coveredEnemy &&
        coveredEnemy!=0 && s.Time-stompAt is >=0 and <=2.5;

    // Acknowledged War Stomp can still be winding up when the estimated
    // fight duration expires. Allow its cast and one short aura readback.
    private bool AwaitingCover(Snapshot s,Actor enemy)=>
        coveredEnemy==enemy.Id && coveredEnemy!=0 && s.Time>=stompAt && s.Time<coverUntil &&
        !s.Moving && !enemy.Stunned && enemy.Pos.Distance(s.Pos)<7 && Ready(s,5185)!=null;

    // Preserve a full cast window against a stronger melee opponent before
    // committing to another offensive cast. Require actual damage, not level alone.
    private const int SignificantLoss=12;
    private bool UnderPressure(Snapshot s,Actor? enemy)=>enemy is {Melee:true,Stunned:false,Hp:>35} &&
        enemy.Level>s.Level+1 && samples.Count>=3 && samples.Peek().hp-s.Hp>=SignificantLoss &&
        s.Vitals is {Hot:false,Stunned:false,Silenced:false} && !exposed &&
        AfterHeal(s,Ready(s,5185))<=80;

    public ActionPlan? CoverHeal(Snapshot s,Actor enemy)
    {
        if(PressAttack(s,enemy)) return null;
        if(AwaitingCover(s,enemy) && s.Hp>41 && !exposed && s.Hp-loss*1.2>=32)
            return new(Op.Wait,"проверяю оглушение перед лечением");
        if(s.Time<stompBlocked || !s.CanStomp || Ready(s,20549)==null || Ready(s,5185)==null || s.Hp<43 ||
            s.Hp>=(exposed?76:66) && !UnderPressure(s,enemy) ||
            s.Hp-loss*1.2<32 || enemy.Hp<18 && !exposed) return null;
        return new(Op.Stomp,"оглушение перед длительным лечением",Spell:20549);
    }

    // Finish only with a real reserve for the next heal. A nearly dead enemy may
    // still land several hits while a low-level staff misses or swings slowly.
    public ActionPlan? Finish(Snapshot s,Actor unit)
    {
        if(exposed || s.Moving || s.Casting || !unit.Sight || unit.Hp>12 || s.Vitals?.Gcd!=false ||
           s.Units.Any(a=>a.Id!=unit.Id && a.Attacker && !a.Dead)) return null;
        int reserve=Budget(s,unit);
        int quest=IntentPlanner.For(unit,s);
        var rotation=new CombatRotation(s,unit,Response.SoloRate(loss),decline);
        var instant=unit.Hp<=7 && !unit.Dotted?Ready(s,8921,reserve):null;
        if(s.Hp<53 || rotation.After(2)<43)
        {
            if(instant==null || !instant.InRange(s.Pos.Distance(unit.Pos)) || escaping ||
                Response.Imminent || Response.Avoid(Op.Cast,instant.Rank) ||
                !rotation.InstantFinish(instant,new CombatBook(s).Known(5176))) return null;
            return new(Op.Cast,"мгновенный удар до следующего попадания",quest,unit.Id,Spell:instant.Rank);
        }
        if(unit.Melee && unit.Hp<=7 && PressAttack(s,unit))
            return s.AutoAttacking && s.Target==unit.Id?new(Op.Wait,"добивание · автоатака уже идёт"):
                new(Op.Melee,"добить в ближнем бою без расхода маны",Id:unit.Id);
        if(instant!=null && instant.InRange(s.Pos.Distance(unit.Pos)))
            return new(Op.Cast,"добить мгновенным заклинанием",quest,unit.Id,Spell:instant.Rank);
        if(Ready(s,5176,reserve) is { } wrath && rotation.After(rotation.UntilAttack(wrath)+.35)>50 &&
            wrath.InRange(s.Pos.Distance(unit.Pos)))
            return new(Op.Cast,"завершить бой гневом",quest,unit.Id,Spell:wrath.Rank);
        return null;
    }
    public ActionPlan DuringCast(Snapshot s)
    {
        if(s.Vitals is { } life && (s.Hp<43 || s.Hp<65 && s.Hp-loss*2.2<36) && s.Combat && Ready(s,5185)!=null &&
            life.Skills.Any(k=>k.Rank==life.CastingId && k.Base==5176))
            return new(Op.CancelCast,"прервать атаку ради лечения",Spell:life.CastingId);
        return new(Op.Wait,"идёт применение способности · повторная оценка при завершении");
    }
    private double AfterHeal(Snapshot s,Ability? heal)=>s.Hp-loss*CombatRotation.UntilHeal(s,heal);

    // Only use a learned direct fallback when there is room for a full cast.
    // A retreat or a second threat keeps the mobile defensive options first.
    private Ability? Regrowth(Snapshot s,bool fighting)
    {
        if(escaping || s.Dead || s.Blocked || s.Travel is {Active:true} or {Summoning:true} ||
            Ready(s,8936) is not {Rank:>0,Cost:>0,CastMs:>0 and <=2000,RequiredForm:0,
                CooldownMs:>=0,CooldownAt:double at} heal || !(at>=0 && at<=s.Time) ||
            DecisionV2.Unavailable(heal,s.Vitals!,s)!=null) return null;
        if(!fighting) return s.Calm?heal:null;
        if(!s.Combat || watched==0 || AfterHeal(s,heal)<32 ||
            !s.Units.Any(u=>u.Id==watched && u.Attacker && !u.Dead && !u.Elite && u.Level<=s.Level+1) ||
            s.Units.Any(u=>u.Id!=watched && !u.Dead && (u.Attacker ||
                u.Hostile && Math.Min(u.Pos.Flat(s.Pos),s.Ahead(u).Flat(s.Pos))<Passage.Buffer(u)+5))) return null;
        return heal;
    }

    public ActionPlan? Recover(Snapshot s,bool fighting)
    {
        var direct=Ready(s,5185);
        if(direct!=null && s.Vitals?.Gcd==false && DecisionV2.Cooling(direct,s.Time)) direct=null;
        direct??=Regrowth(s,fighting);
        var hot=s.Time>=hotRetry?Ready(s,774):null;
        double predicted=AfterHeal(s,direct);
        var foe=s.Units.FirstOrDefault(a=>a.Id==watched && a.Attacker);
        if(fighting && PressAttack(s,foe)) return null;
        if(fighting && direct!=null && s.Vitals is {Gcd:false} &&
            (UnderPressure(s,foe) || foe!=null && StompLanded(s,foe) && s.Hp<=100-SignificantLoss))
            return s.Moving?new(Op.Halt,"остановка для лечения под давлением"):
                new(Op.Heal,"прямое лечение до следующего удара",Spell:direct.Rank);
        bool losing=fighting && loss>0 && decline>.5 && foe!=null && (s.Hp-38)/loss<foe.Hp/decline;
        if(s.Hp<(fighting?(exposed || losing?78:68):76) || fighting && predicted<50 && s.Hp<85)
        {
            if(s.Vitals==null && s.Work==null && s.Journal==null && s.CanHeal && s.Mana>24)
                return new(s.Moving?Op.Halt:Op.Heal,"лечение",Spell:5185);
            if(direct==null && hot==null) return null;
            if(fighting && s.Moving && s.Vitals is {Hot:false,Gcd:false} && hot!=null &&
                !Response.Avoid(Op.Heal,hot.Rank) && FieldSafety.SelfHeal(s,774))
                return new(Op.Heal,"омоложение на ходу",Spell:hot.Rank);
            if(s.Moving) return new(Op.Halt,"остановка для лечения");
            if(s.Vitals?.Gcd==true) return new(Op.Wait,"восстановление перед лечением");
            bool controlled=foe?.Stunned==true;
            if(hot!=null && s.Vitals?.Hot==false && (direct==null || !controlled && !exposed &&
                predicted>=55 && s.Hp>=62 && s.Vitals.Mana>=hot.Cost+direct.Cost))
                return new(Op.Heal,"омоложение",Spell:hot.Rank);
            if(direct!=null && (predicted<56 || !fighting || s.Vitals?.Hot!=true || controlled || exposed))
                return new(Op.Heal,direct.Base==8936?"восстановление":"целительное прикосновение",Spell:direct.Rank);
        }
        if(!fighting && s.Mana>=60 && s.Vitals is {Mark:false,Gcd:false} && !s.Moving && s.Ui.Pane==Pane.None &&
            Ready(s,1126,direct?.Cost??0) is { } mark)
            return new(Op.Heal,"знак дикой природы",Spell:mark.Rank);
        if(!fighting && s.Mana>=60 && s.Vitals is {Thorns:false,Gcd:false} && !s.Moving && s.Ui.Pane==Pane.None &&
            Ready(s,467,direct?.Cost??0) is { } thorns)
            return new(Op.Heal,"шипы",Spell:thorns.Rank);
        return null;
    }
    public ActionPlan Fight(Snapshot s,Actor unit,bool defend,bool guard=false)
    {
        if(s.Moving) return new(Op.Halt,"остановка перед применением");
        if(defend && unit.Rooted && new CombatBook(s).Held(unit.Id))
            return new(Op.Wait,"сохраняю корни на втором противнике");
        int quest=IntentPlanner.For(unit,s);
        if(s.Vitals==null && (s.Work!=null || s.Journal!=null))
            return defend && unit.Melee && unit.Attacker && !unit.Dead && !(s.AutoAttacking && s.Target==unit.Id)
                ?new(Op.Melee,"защита без подтверждённой книги",quest,unit.Id)
                :new(Op.Wait,"проверяю доступность способностей");
        if(s.Vitals==null)
            return new(s.Mana>=10 && unit.Sight?Op.Cast:Op.Melee,defend?"ответ на угрозу":"открытие боя",quest,unit.Id,Spell:5176);
        if(s.Casting) return DuringCast(s);
        if(s.Vitals.Gcd) return new(Op.Wait,"общая перезарядка · проверяю готовность на следующем снимке");
        int reserve=Budget(s,unit);
        // A third attacker may still be at range after the defensive checks.
        if(defend && s.Time-rootAt>5 && s.Units.Count(ActiveThreat)==3 && Ready(s,339,reserve) is { } roots)
        {
            foreach(var add in s.Units.Where(u=>u.Id!=unit.Id && !u.Melee && new CombatBook(s).RootTarget(u)))
            {
                var control=new ActionPlan(Op.Cast,"сдержать дальнего противника",IntentPlanner.For(add,s),add.Id,Spell:roots.Rank);
                if(FieldSafety.Allowed(s,control)) return control;
            }
        }
        var distance=unit.Pos.Distance(s.Pos);
        var wrath=unit.Sight?Ready(s,5176,reserve):null;
        if(wrath!=null && !wrath.InRange(distance,!defend && !guard)) wrath=null;
        if(unit.Sight && defend && forecast?.Plan==null && (moonTarget!=unit.Id || s.Time-moonAt>=9) &&
            Ready(s,8921,reserve) is { } moon && moon.InRange(distance) &&
            new CombatRotation(s,unit,loss,decline).PreferMoon(moon,wrath,reserve))
            return new(Op.Cast,"лунный огонь",quest,unit.Id,Spell:moon.Rank);
        if(wrath!=null)
            return new(Op.Cast,defend?"гнев":"гнев с дистанции",quest,unit.Id,Spell:wrath.Rank);
        if(!defend) return new(Op.Wait,"нет доступного выстрела для открытия боя");
        if(unit.Melee && s.AutoAttacking && s.Target==unit.Id) return new(Op.Wait,"автоатака активна · проверяю попадание");
        if(unit.Melee) return new(Op.Melee,!unit.Sight?"нет видимости для заклинания":
            s.Vitals.Mana<reserve+(s.Vitals.Skills.FirstOrDefault(k=>k.Base==5176)?.Cost??0)?
                "берегу ману на лечение":"ближний бой до готовности заклинания",quest,unit.Id);
        return new(Op.Wait,defend?"удар недоступен · проверяю дальность и безопасный отход":"восстановление маны перед боем");
    }
}
