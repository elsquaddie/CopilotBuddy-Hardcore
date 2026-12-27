// Voluntary pairs are opt-in. Defense always runs, including without a plan.
internal sealed partial class Director
{
    private readonly bool simulatePairs;
    internal bool EnablePairs {get=>offline && simulatePairs;init=>simulatePairs=value;}
    private sealed record PatrolWindow(int Map,ulong Focus,ulong Other,float Gap,double Until,double Deadline);
    private PatrolWindow? patrolWindow;
    private (int map,int quest,Point pos,double start)? pairRecovery;

    // A forecast at full power can only buy a short standing recovery for the
    // primary quest. No pull, route, target, or projected command is retained.
    private ActionPlan? PairRecovery(Snapshot s,int quest)
    {
        if(quest<=0 || s.Status(quest)!=Stage.Active || s.CanTurnIn(quest) || !s.CarefulHunt ||
            s.Mana is <75 or >=100 || s.Hp<95 || s.Slots<2 || s.Casting || s.Moving ||
            s.Vitals is not {Rooted:false,Gcd:false,MaxHealth:>0,Max:>0} life || life.Mana>=life.Max ||
            s.Dead || s.Combat || s.Blocked || s.Guarding || s.Parking || s.Returning || s.LinkRecovering ||
            s.Ui.Pane!=Pane.None || s.MissingBuff || s.Bag is {Drinking:true} or {Eating:true} ||
            s.Units.Any(u=>!u.Dead && u.Attacker) || Passage.Unsafe(s,s.Pos,margin:1)) return null;
        if(pairRecovery is {} prior && prior.map==s.Map && prior.quest==quest &&
            prior.pos.Flat(s.Pos)<6 && s.Time>=prior.start && s.Time-prior.start>=20) return null;
        var full=s with {Mana=100,Vitals=life with {Mana=life.Max}};
        if(new CombatBook(full).Ready(5176) is not {} wrath) return null;
        foreach(var mob in s.Units.Where(u=>s.Wants(quest,u.Entry) && EncounterPlan.Candidate(s,u) &&
            travel.Allowed("hunt"+u.Id,s.Time)).OrderBy(u=>u.Id).Take(4))
        {
            var helpers=full.Helpers(mob).Take(2).ToArray();
            if(helpers.Length!=1 || !travel.Allowed("hunt"+helpers[0].Id,s.Time) ||
                full.Helpers(helpers[0]).Any(u=>u.Id!=mob.Id)) continue;
            var cost=PairRisk.Estimate(full,mob,helpers[0],wrath,Memory);
            if(cost?.Plan==null || BattleForecast.Refuse(full,mob,cost)!=null ||
                s.Mana>=85 && cost.Mana+cost.Reserve<=life.Mana ||
                !druid.HasExit(full,mob,strategy)) continue;
            if(pairRecovery is not {} r || r.map!=s.Map || r.quest!=quest || r.pos.Flat(s.Pos)>=6 || s.Time<r.start)
                pairRecovery=(s.Map,quest,s.Pos,s.Time);
            return Hold(s,"восстанавливаю ману стоя перед парой по заданию",quest);
        }
        return null;
    }

    // Forecasting separation only buys a bounded wait. An isolated shot
    // still needs a fresh observation without the potential helper.
    private ActionPlan? PatrolGap(Snapshot s,Actor mob,Actor helper,int quest)
    {
        if(Assistance.Radius(mob,helper) is not (>0 and var radius) || Passage.Unsafe(s,s.Pos)) return null;
        float gap=mob.Pos.Distance(helper.Pos);
        if(s.Ahead(mob).Distance(s.Ahead(helper))<=Math.Max(radius+2,gap+.25f)) return null;
        // The cast-time turn allowance can keep the patrol linked beyond
        // radius+2. Renew only on observed separation, never on prediction.
        const double window=PatrolModel.Horizon+.25;
        if(patrolWindow is not {} w || w.Map!=s.Map || s.Time>w.Until+8)
            w=patrolWindow=new(s.Map,mob.Id,helper.Id,gap,s.Time+window,s.Time+3*window);
        if(w.Focus!=mob.Id || w.Other!=helper.Id || s.Time>=w.Until) return null;
        if(gap>=w.Gap+.5f)
            patrolWindow=w with {Gap=gap,Until=Math.Min(w.Deadline,s.Time+window)};
        return HaltOnce(s,"жду расхождения патруля · перепроверяю состав",quest,mob.Id);
    }

    private ActionPlan? PreparedPair(Snapshot s,int[] work,bool earn,Point? road=null,ulong loot=0)
    {
        if(!EnablePairs || !s.CarefulHunt || s.Slots<2 || s.Hp<90 || s.Mana<85 || s.Casting ||
            s.LinkRecovering || s.Combat || s.Parking || s.Guarding || s.Returning ||
            s.Vitals is not {Rooted:false,Gcd:false,MaxHealth:>0,Max:>0} || s.Units.Any(u=>u.Attacker && !u.Dead))
            return null;
        var still=s.Moving?s with {Moving=false}:s;
        var book=new CombatBook(still);
        if(book.Ready(5176) is not {} wrath || book.Ready(5185) is not {Cost:>0}) return null;
        var choices=new List<(ActionPlan order,Actor focus)>();
        foreach(var mob in s.Units.Where(u=>EncounterPlan.Candidate(s,u) &&
            travel.Allowed("hunt"+u.Id,s.Time)).OrderBy(u=>u.Id).Take(12))
        {
            var others=s.Helpers(mob).Take(2).ToArray();
            if(others.Length!=1 || s.Helpers(others[0]).Any(u=>u.Id!=mob.Id)) continue;
            var order=road is {} end?Passage.RoadCandidate(still,mob,end)?
                new ActionPlan(Op.Cast,"проход",Id:mob.Id,Spell:wrath.Rank){RoadEnd=end,LootGuard=loot}:null:
                PairPurpose(still,mob,work,earn,wrath);
            if(order==null) continue;
            if(PatrolGap(s,mob,others[0],order.Quest) is {} gap) return gap;
            if(!EncounterPlan.Candidate(s,others[0]) || !travel.Allowed("hunt"+others[0].Id,s.Time)) continue;
            var cost=PairRisk.Estimate(still,mob,others[0],wrath,Memory);
            if(cost?.Plan==null || BattleForecast.Refuse(still,mob,cost)!=null) continue;
            choices.Add((order with {Forecast=cost},mob));
        }
        foreach(var (cmd,focus) in choices.OrderBy(x=>PairRisk.Cycle(still,x.order.Forecast!))
            .ThenBy(x=>x.order.Forecast!.DamagePct).ThenBy(x=>x.order.Forecast!.Plan!.FirstKill)
            .ThenBy(x=>x.focus.Id).Take(2))
        {
            if(druid.Prepare(still,focus,strategy,true) is not {Length:3} exit) continue;
            var f=cmd.Forecast!;
            var shot=cmd with {Forecast=f with {Exit=exit,Plan=f.Plan! with {Separation=exit[0]}}};
            if(!FieldSafety.Opening(still,shot)) continue;
            travel.Interrupt();
            if(PreparationLimit(s,focus) is {} limited) return limited;
            if(loot!=0 || shot.Quest!=Agenda.Primary)
                episodes.Begin(s,Agenda.Primary,focus,shot.Quest,loot!=0?"clear":"pair",episodes.Find(loot));
            if(s.Moving) return HaltOnce(s,"готовлю бой с двумя",shot.Quest,focus.Id);
            pull=focus.Id;
            pullQuest=shot.Quest;
            pullExpires=s.Time+6;
            openingWrath=null;
            sawWrath=false;
            nextContact=s.Time+.15;
            return shot with {Reason=f.Plan!.RootRank>0?"пара · сдержать второго после контакта":"пара · быстро снять первого"};
        }
        return null;
    }

    private static ActionPlan? PairPurpose(Snapshot s,Actor mob,int[] work,bool earn,Ability wrath)
    {
        var command=new ActionPlan(Op.Cast,"пара",Id:mob.Id,Spell:wrath.Rank);
        int q=IntentPlanner.For(mob,s,work);
        if(q>0 && work.Contains(q) && s.Wants(q,mob.Entry)) return command with {Quest=q};
        foreach(var node in s.Resources??[])
            foreach(int quest in work)
                if(FieldSafety.Guarded(s,quest,node.Id,mob))
                    return command with {Quest=quest,GuardedSource=node.Id};
        return earn && !s.Objective(mob) && s.ExperienceCandidate(mob)?command with {ExperiencePull=true}:null;
    }
}

internal static class PairRisk
{
    // Compare the same full cycle as a solo pull. Before contact the two
    // observed positions bound the pickup route. Charge each interaction once.
    internal static double Cycle(Snapshot s,Forecast f)
    {
        var p=f.Plan!;
        var first=s.Units.First(u=>u.Id==p.Focus).Pos;
        var other=s.Units.First(u=>u.Id==p.Other).Pos;
        return f.Seconds+EncounterCost.RecoverySeconds(s,f)+
            EncounterCost.LootSeconds(s.Pos.Distance(first))+EncounterCost.LootSeconds(first.Distance(other));
    }

    // Durations in seconds. Loss is expressed in percentage points of the
    // druid's health. Budget one missed Wrath. Never count an unobserved heal.
    internal static Forecast? Estimate(Snapshot s,Actor focus,Actor other,Ability wrath,CombatExperience memory)
    {
        var book=new CombatBook(s);
        int hit=CampaignStats.MinimumHit(s.Level,wrath.Rank);
        if(hit<=0 || wrath.Cost<=0 || book.Ready(5176)!=wrath || book.Ready(5185) is not {Cost:>0} ||
            s.Vitals is not {Max:>0} life || !EncounterPlan.Candidate(s,focus) || !EncounterPlan.Candidate(s,other))
            return null;
        int first=(int)Math.Ceiling((double)focus.Health/hit)+1;
        int total=first+(int)Math.Ceiling((double)other.Health/hit);
        var model=new Fight(s,focus,other,wrath,BattleForecast.Estimate(s,focus,memory),first,total,
            life.Hot?null:book.Ready(774));
        var control=book.Ready(339);
        Forecast? Best(Fight choice)
        {
            var fast=choice.Price(null);
            if(control is not {Cost:>0} || !EncounterPlan.Controllable(s,other,control) ||
                life.Thorns && Fight.Lead(s,other)<choice.Delay+control.CastMs*.001+.45) return fast;
            var held=choice.Price(control);
            return held!=null && (fast==null || Cycle(s,held)<Cycle(s,fast))?held:fast;
        }
        // Do not lose a sound plan merely by learning Rejuvenation. If using
        // it at full health would cost the control window, leave its whole
        // price in reserve and count zero healing in the fallback forecast.
        var planned=Best(model);
        if(planned!=null || model.Mobile is not {Cost:>0} || s.Hp<95) return planned;
        // Deferral buys time, never mana. Do not drop an affordable control
        // window from the budget to make up a shortfall in a stronger pull.
        long attacks=Math.Max(model.Baseline.Mana,(long)total*wrath.Cost);
        if(attacks+Druid.GroupReserve(life)+(control?.Cost??0)>life.Mana) return null;
        var saved=Best(model with {Mobile=null});
        return saved?.Plan is {} pair?saved with {Plan=pair with {BankMobile=true}}:null;
    }

    private sealed record Fight(Snapshot Frame,Actor Focus,Actor Other,Ability Wrath,Forecast Baseline,
        int First,int Total,Ability? Mobile)
    {
        internal double Delay=>Mobile==null?0:BattleForecast.CastTime(Mobile,0);
        internal static double Lead(Snapshot s,Actor u)=>Math.Max(0,EncounterPlan.Gap(s,u)-6)/8;
        private double Dps(Actor u)=>3.3+Math.Max(0,u.Level-Frame.Level)*.7;

        internal Forecast? Price(Ability? control)
        {
            var s=Frame;
            var life=s.Vitals!;
            // FirstResponse spends Rejuvenation on contact. Transfer its
            // price from reserve to expenditure once, including on failure.
            int reserve=Mobile==null?Druid.GroupReserve(life):CombatBook.Reserve(life,2,false);
            long support=(long)(control?.Cost??0)+(Mobile?.Cost??0);
            long power=Math.Max(Baseline.Mana,(long)Total*Wrath.Cost)+support;
            if(power+reserve>life.Mana) return null;
            double cadence=BattleForecast.CastTime(Wrath);
            double start=Wrath.CastMs*.001;
            double root=control==null?0:BattleForecast.CastTime(control);
            double lead=Lead(s,Other);
            double stride=control!=null && lead<Delay+root+.5?1.5:0;
            double lost=Delay+root+stride;
            double firstKill=First*cadence+lost;
            double seconds=Total*cadence+lost;
            double exposure=Math.Max(0,firstKill-start-Lead(s,Focus))*Dps(Focus);
            double cover=control==null?0:Math.Max(0,7-Math.Max(0,lead-Delay-root));
            exposure+=Math.Max(0,seconds-start-lead-cover)*Dps(Other);
            int damage=Math.Max(Baseline.DamagePct,(int)Math.Ceiling(exposure+8));
            // On resist or early break, budget the opener with one miss,
            // attempted control and support. Do not credit any healing.
            int failureHp=control==null?s.Hp-damage:
                s.Hp-(int)Math.Ceiling((Dps(Focus)+Dps(Other))*(lost+3.5)+8);
            int failureMana=life.Mana-(int)(control==null?power:2L*Wrath.Cost+support);
            if(damage>s.Hp-Forecast.SafetyReserve || failureHp<Forecast.SafetyReserve ||
                failureMana<reserve) return null;
            var plan=new EncounterPlan(s.Map,s.Time,s.Pos,Focus.Id,Other.Id,Focus.Entry,Other.Entry,
                Focus.Health,Other.Health,Focus.Level,Other.Level,s.Hp,life.Mana,control?.Rank??0,
                firstKill,s.Hp-damage,life.Mana-(int)power,failureHp,Wrath.Rank,reserve,default,
                PairBudget.Read(s,Wrath,control),EncounterPlan.Gap(s,Focus),EncounterPlan.Gap(s,Other))
                {FailureMana=failureMana};
            return Baseline with {Plan=plan,Seconds=Math.Max(Baseline.Seconds,seconds),DamagePct=damage,
                Mana=(int)power,Reserve=reserve};
        }
    }
}
