// Voluntary pairs are opt-in. Defense always runs, including without a plan.
internal sealed partial class Director
{
    internal bool EnablePairs {get;init;}
    private (int map,ulong focus,ulong other,double until)? patrolWindow;

    // Forecasting separation only buys a bounded wait. An isolated shot
    // still needs a fresh observation without the potential helper.
    private ActionPlan? PatrolGap(Snapshot s,Actor mob,Actor helper,int quest)
    {
        if(Assistance.Radius(mob,helper) is not (>0 and var radius) ||
            mob.Pos.Distance(helper.Pos)>radius+2 || s.Ahead(mob).Distance(s.Ahead(helper))<=radius+2 ||
            Passage.Unsafe(s,s.Pos)) return null;
        if(patrolWindow is not {} w || w.map!=s.Map || s.Time>w.until+8)
            patrolWindow=(s.Map,mob.Id,helper.Id,s.Time+PatrolModel.Horizon+.25);
        var next=patrolWindow.Value;
        if(next.focus!=mob.Id || next.other!=helper.Id || s.Time>=next.until) return null;
        return HaltOnce(s,"жду расхождения патруля · проверю состав через 1,6 с",quest,mob.Id);
    }

    private ActionPlan? PreparedPair(Snapshot s,int[] work,bool earn,Point? road=null,ulong loot=0)
    {
        if(!EnablePairs || !s.CarefulHunt || s.Slots<2 || s.Hp<90 || s.Mana<85 || s.Casting ||
            s.LinkRecovering || s.Combat || s.Parking || s.Guarding || s.Returning ||
            s.Vitals is not {Rooted:false,Gcd:false,MaxHealth:>0} v ||
            v.Skills.FirstOrDefault(k=>k.Base==5176) is not {} wrath ||
            v.Skills.All(k=>k.Base!=5185 || k.Cost<=0) || s.Units.Any(u=>u.Attacker && !u.Dead))
            return null;
        var still=s.Moving?s with {Moving=false}:s;
        if(DecisionV2.Unavailable(wrath,v,still)!=null) return null;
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
            if(!EncounterPlan.Candidate(s,others[0])) continue;
            var cost=PairRisk.Estimate(still,mob,others[0],wrath,Memory);
            if(cost?.Plan==null || BattleForecast.Refuse(still,mob,cost)!=null) continue;
            choices.Add((order with {Forecast=cost},mob));
        }
        foreach(var (cmd,focus) in choices.OrderBy(x=>x.order.Forecast!.DamagePct)
            .ThenBy(x=>x.order.Forecast!.Seconds).ThenBy(x=>x.focus.Id).Take(2))
        {
            if(druid.Prepare(still,focus,strategy,true) is not {Length:3} exit) continue;
            var f=cmd.Forecast!;
            var shot=cmd with {Forecast=f with {Exit=exit,Plan=f.Plan! with {Separation=exit[0]}}};
            if(!FieldSafety.Opening(still,shot)) continue;
            travel.Interrupt();
            if(loot!=0 || shot.Quest!=Agenda.Primary)
                episodes.Begin(s,Agenda.Primary,focus,shot.Quest,loot!=0?"clear":"pair");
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
    // Seconds until impact, HP percentage points, absolute spellbook mana.
    // One additional Wrath covers a miss. Never credit a heal or a stun
    // before it lands. Keep both emergency heals plus one HoT in reserve.
    internal static Forecast? Estimate(Snapshot s,Actor focus,Actor other,Ability wrath,CombatExperience memory)
    {
        var life=s.Vitals!;
        int hit=CampaignStats.MinimumHit(s.Level,wrath.Rank);
        if(hit<=0 || wrath.Cost<=0) return null;
        var baseline=BattleForecast.Estimate(s,focus,memory);
        int first=(int)Math.Ceiling((double)focus.Health/hit)+1;
        int total=first+(int)Math.Ceiling((double)other.Health/hit);
        double cadence=Math.Max(1.5,wrath.CastMs*.001)+.15;
        double Dps(Actor u)=>3.3+Math.Max(0,u.Level-s.Level)*.7;
        double Lead(Actor u)=>u.KnownMelee?Math.Max(0,EncounterPlan.Gap(s,u)-6)/8:0;
        double delay=life.Skills.Any(k=>k.Base==774 && k.Ready && !life.Hot)?1.5:0;
        double start=wrath.CastMs*.001;
        int reserve=Druid.GroupReserve(life);
        foreach(var control in new Ability?[]{null,life.Skills.FirstOrDefault(k=>k.Base==339)})
        {
            if(control!=null && (!EncounterPlan.Controllable(s,other,control) ||
                life.Thorns && Lead(other)<delay+control.CastMs*.001+.45)) continue;
            double root=control==null?0:Math.Max(1.5,control.CastMs*.001)+.15;
            double stride=control!=null && Lead(other)<delay+root+.5?1.5:0;
            double lost=delay+root+stride;
            double firstKill=first*cadence+lost;
            double seconds=total*cadence+lost;
            double exposure=Math.Max(0,firstKill-start-Lead(focus))*Dps(focus);
            double cover=control==null?0:Math.Max(0,7-Math.Max(0,Lead(other)-delay-root));
            exposure+=Math.Max(0,seconds-start-Lead(other)-cover)*Dps(other);
            int damage=Math.Max(baseline.DamagePct,(int)Math.Ceiling(exposure+8));
            int failure=s.Hp-(int)Math.Ceiling((Dps(focus)+Dps(other))*(lost+3.5)+8);
            if(damage>s.Hp-Forecast.SafetyReserve || failure<Forecast.SafetyReserve) continue;
            int mana=Math.Max(baseline.Mana,total*wrath.Cost)+(control?.Cost??0);
            if(life.Mana<mana+reserve) continue;
            var plan=new EncounterPlan(s.Map,s.Time,s.Pos,focus.Id,other.Id,focus.Entry,other.Entry,
                focus.Health,other.Health,focus.Level,other.Level,s.Hp,life.Mana,control?.Rank??0,
                firstKill,s.Hp-damage,life.Mana-mana,failure,wrath.Rank,reserve,default,
                PairBudget.Read(life,wrath,control),EncounterPlan.Gap(s,focus),EncounterPlan.Gap(s,other));
            return baseline with {Plan=plan,Seconds=Math.Max(baseline.Seconds,seconds),DamagePct=damage,
                Mana=mana,Reserve=reserve};
        }
        return null;
    }
}
