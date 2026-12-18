internal sealed class Druid
{
    private double lastSample,loss,rootAt=-20,decline,moonAt=-20;
    private ulong moonTarget;
    private ulong watched;
    private bool exposed,escaping,cornered;
    private double kiteUntil,soloSince=-1;
    private ulong kiteEnemy;
    private Point stride;
    private double stompAt=-100,stompBlocked,hotSent=-10,hotRetry,retreatSince;
    private readonly EscapeRoute exit=new();
    public void Warm(Snapshot s)=>exit.Warm(s);
    public bool Loading=>exit.Loading;
    public Point[]? Prepare(Snapshot s,Actor enemy,IntentPlanner strategy)=>exit.Prepare(s,enemy,strategy);
    private readonly Queue<(double time,int hp,int enemy)> samples=new();
    public void Sent(Snapshot s,Receipt receipt)
    {
        if(receipt.Effect is "busy" or "moving" or "form" or "stomp_conditions") return;
        if(receipt.Command.Op==Op.Cast)
        {
            int spell=receipt.Command.Spell;
            if(receipt.Issued)
            {
                if(receipt.Command.Forecast is { } plan){forecast=plan;forecastFor=receipt.Command.Id;opened=receipt.At;}
                denied=0;
            }
            else if(receipt.Effect is "held" or "out-of-range" or "range" or "cooldown" or "cast-rejected" or "no_los")
            {
                denied=deniedSpell==spell?denied+1:1;
                deniedSpell=spell;
                if(denied>=3){blockedSpell=spell;blockedUntil=receipt.At+1.5;denied=0;}
            }
        }
        if(receipt.Command.Op==Op.Stomp)
        {
            if(receipt.Issued) stompAt=receipt.At;
            if(receipt.Effect!="stale") stompBlocked=receipt.At+(receipt.Issued?4:1);
        }
        if(receipt.Command.Op==Op.Heal && s.Vitals?.Skills.Any(k=>k.Base==774 && k.Rank==receipt.Command.Spell)==true)
        {
            if(receipt.Issued) hotSent=receipt.At;
            if(receipt.Effect!="stale") hotRetry=receipt.At+1.6;
        }
        if(receipt.Effect=="cast" && s.Vitals?.Skills.Any(k=>k.Base==339 && k.Rank==receipt.Command.Spell)==true)
            rootAt=receipt.At;
        if(receipt.Effect=="cast" && s.Vitals?.Skills.Any(k=>k.Base==8921 && k.Rank==receipt.Command.Spell)==true)
        {moonAt=receipt.At;moonTarget=receipt.Command.Id;}
    }
    private int oldHp=100;
    private Forecast? forecast;
    private ulong forecastFor;
    private double opened;
    private int denied;
    private int deniedSpell,blockedSpell;
    private double blockedUntil;
    private Ability? Ready(Snapshot s,int id,int reserve=0)=>s.Vitals is not {Silenced:false,Stunned:false}?null:s.Vitals.Skills
        .FirstOrDefault(k=>k.Base==id && k.Ready && k.Cost+reserve<=s.Vitals.Mana &&
            (s.Time>=blockedUntil || k.Rank!=blockedSpell));
    public Actor? Threat(Snapshot s)
    {
        exit.Observe(s);
        var target=s.Units.Where(a=>a.Attacker && !a.Dead).OrderBy(u=>u.Stunned)
            .ThenBy(u=>u.Rooted && !u.Melee)
            .ThenByDescending(u=>u.Hp<=15 && (u.Melee || u.Sight))
            .ThenByDescending(u=>u.Id==watched).ThenByDescending(u=>u.Id==s.Target)
            .ThenBy(u=>u.Hp*.25+u.Pos.Distance(s.Pos)).FirstOrDefault();
        if(target==null || target.Id!=watched || s.Time-lastSample>1.5)
        {
            samples.Clear();
            watched=target?.Id??0;
            lastSample=s.Time;
            oldHp=s.Hp;
            loss=decline=0;
        }
        // A rooted attacker can still shoot or cast. Only a stun prevents both.
        exposed=s.Units.Count(ActiveThreat)>1;
        if(target!=null && s.Time-lastSample>=.18)
        {
            samples.Enqueue((s.Time,s.Hp,target.Hp));
            while(samples.Count>1 && s.Time-samples.Peek().time>5) samples.Dequeue();
            var first=samples.Peek();
            double span=s.Time-first.time;
            double spike=Math.Max(0,oldHp-s.Hp)/Math.Max(.9,s.Time-lastSample);
            loss=Math.Max(Math.Max(loss*.78,spike),Math.Max(0,first.hp-s.Hp)/Math.Max(1.5,span));
            decline=span<1.5?0:Math.Max(0,first.enemy-target.Hp)/span;
            lastSample=s.Time;
            oldHp=s.Hp;
        }
        if(!s.Combat && target==null)
        {
            escaping=cornered=false;
            soloSince=-1;
            kiteEnemy=0;
            if(s.Time-opened>6) forecast=null;
        }
        return target;
    }

    private static bool ActiveThreat(Actor u)=>u.Attacker && !u.Dead && !u.Stunned;

    // Use the learned costs even while a spell is temporarily unavailable.
    // Keep two direct heals and a mobile heal when several enemies can hit.
    private static int GroupReserve(Vital life)
    {
        int Cost(int family)=>life.Skills.FirstOrDefault(k=>k.Base==family)?.Cost??0;
        return 2*Cost(5185)+Cost(774);
    }

    // Compare two clocks over several hits. One crit or an almost finished
    // opponent is insufficient evidence to abandon an otherwise winnable fight.
    private bool Outmatched(Snapshot s,Actor enemy)
    {
        if(s.Vitals==null || s.Journal==null || enemy.Stunned && !exposed) return false;
        if(exposed)
        {
            var attackers=s.Units.Where(ActiveThreat).ToArray();
            var life=s.Vitals;
            int attack=life.Skills.FirstOrDefault(k=>k.Base==5176)?.Cost??0;
            bool overwhelmed=life.MaxHealth>0 && attackers.Sum(u=>u.Health)>life.MaxHealth*1.2 &&
                (s.Mana<85 || s.Hp<=80 || attackers.Any(u=>u.Elite));
            // Start looking for an exit before the next attack consumes the reserve.
            int budget=GroupReserve(life);
            bool noReserve=budget>0 && life.Mana<budget+attack && attackers.Any(u=>u.Hp>=35);
            if(attackers.Count(u=>u.Hp>20)>=3 || overwhelmed || noReserve) return true;
        }
        if(!exposed && enemy.Hp<=12 && s.Hp>=35) return false;
        if(forecast is { } planned && forecastFor==enemy.Id && s.Time-opened>planned.Seconds+2 && enemy.Hp>45 &&
            (s.Hp<=70 || s.Vitals.Mana<planned.Reserve || exposed)) return true;
        if((enemy.Elite || enemy.Level>s.Level+1) && enemy.Hp>30 && s.Hp<=80) return true;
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

    private bool CanResume(Snapshot s,Actor enemy)
    {
        if(s.Vitals is not {MaxHealth:>0} life || life.Stunned || enemy.Elite || enemy.Level>s.Level ||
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
            escaping=true;
            retreatSince=s.Time;
            soloSince=-1;
            kiteEnemy=0;
            cornered=false;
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
        if(enemy==null) return Recover(s,true)??new(Op.Wait,"проверяю окончание погони");
        bool stunned=s.Units.Any(u=>u.Attacker && !u.Dead && u.Stunned);
        bool close=s.Units.Any(u=>u.Attacker && !u.Dead && !u.Stunned && u.Pos.Distance(s.Pos)<7);
        // The enemy may have stunned us first. Measure the combo from our own heal,
        // not the start of the stun that prevented us from acting.
        bool fresh=s.Time-retreatSince<2.4 || s.Time-hotSent<1.6 && s.Hp>=55;
        if(!stunned && !v.Hot && s.Hp<85 && !v.Gcd && s.Time>=hotRetry && !waiting &&
            (s.Hp>35 || !s.CanStomp) && Ready(s,774) is { } hot)
            return new(Op.Heal,"омоложение перед отходом",Spell:hot.Rank);
        if(close && !s.Moving && s.Time>=stompBlocked && s.CanStomp)
            return new(Op.Stomp,"оглушить преследователя для отрыва",Spell:20549);
        if(!stunned && s.Time-stompAt<.7) return new(Op.Wait,"проверяю оглушение преследователя");
        if(close && fresh && !s.Moving && s.Hp>=45 && s.Time-hotSent<1.55 && v.StompReady && v.Gcd)
            return new(Op.Wait,"готовлю оглушение после омоложения");
        if(!waiting && !v.Gcd && !s.Moving && s.Hp<44 &&
           s.Units.Where(u=>u.Attacker && !u.Dead).All(u=>u.Stunned || u.Pos.Distance(s.Pos)>17) &&
           Ready(s,5185) is { } direct)
            return new(Op.Heal,"лечение под прикрытием на отходе",Spell:direct.Rank);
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
    public ActionPlan? CoverHeal(Snapshot s,Actor enemy)
    {
        if(s.Time-stompAt<.7 && !enemy.Stunned && s.Hp>41)
            return new(Op.Wait,"проверяю оглушение перед лечением");
        if(s.Time<stompBlocked || !s.CanStomp || Ready(s,5185)==null || s.Hp<43 || s.Hp>=(exposed?76:66) ||
            s.Hp-loss*1.2<32 || enemy.Hp<18 && !exposed) return null;
        return new(Op.Stomp,"оглушение перед длительным лечением",Spell:20549);
    }

    // Finish only with a real reserve for the next heal. A nearly dead enemy may
    // still land several hits while a low-level staff misses or swings slowly.
    public ActionPlan? Finish(Snapshot s,Actor unit)
    {
        if(exposed || s.Moving || !unit.Sight || unit.Hp>12 || s.Vitals?.Gcd!=false ||
           s.Hp<53 || s.Hp-loss*2<43 || s.Units.Any(a=>a.Id!=unit.Id && a.Attacker && !a.Dead)) return null;
        int reserve=Ready(s,5185)?.Cost??0;
        int quest=IntentPlanner.For(unit,s);
        if(unit.Hp<=7 && Ready(s,8921,reserve) is { } instant && instant.InRange(s.Pos.Distance(unit.Pos)))
            return new(Op.Cast,"добить мгновенным заклинанием",quest,unit.Id,Spell:instant.Rank);
        if(s.Hp-loss*2.3>50 && Ready(s,5176,reserve) is { } wrath && wrath.InRange(s.Pos.Distance(unit.Pos)))
            return new(Op.Cast,"завершить бой гневом",quest,unit.Id,Spell:wrath.Rank);
        return null;
    }
    public ActionPlan DuringCast(Snapshot s)
    {
        if(s.Vitals is { } life && (s.Hp<43 || s.Hp<65 && s.Hp-loss*2.2<36) && s.Combat && Ready(s,5185)!=null &&
            life.Skills.Any(k=>k.Rank==life.CastingId && k.Base==5176))
            return new(Op.CancelCast,"прервать атаку ради лечения",Spell:life.CastingId);
        return new(Op.Wait,"закончить применение способности");
    }
    public ActionPlan? Recover(Snapshot s,bool fighting)
    {
        var direct=Ready(s,5185);
        var hot=Ready(s,774);
        double predicted=s.Hp-loss*((direct?.CastMs??1500)/1000.0+.35);
        var foe=s.Units.FirstOrDefault(a=>a.Id==watched && a.Attacker);
        bool losing=fighting && loss>0 && decline>.5 && foe!=null && (s.Hp-38)/loss<foe.Hp/decline;
        if(s.Hp<(fighting?(exposed || losing?78:68):76) || fighting && predicted<50 && s.Hp<85)
        {
            if(s.Vitals==null && s.CanHeal && s.Mana>24)
                return new(s.Moving?Op.Halt:Op.Heal,"лечение",Spell:5185);
            if(direct==null && hot==null) return null;
            if(s.Moving) return new(Op.Halt,"остановка для лечения");
            if(s.Vitals?.Gcd==true) return new(Op.Wait,"восстановление перед лечением");
            bool controlled=foe?.Stunned==true;
            if(hot!=null && s.Vitals?.Hot==false && (direct==null || !controlled && !exposed &&
                predicted>=55 && s.Hp>=62 && s.Vitals.Mana>=hot.Cost+direct.Cost))
                return new(Op.Heal,"омоложение",Spell:hot.Rank);
            if(direct!=null && (predicted<56 || !fighting || s.Vitals?.Hot!=true || controlled || exposed))
                return new(Op.Heal,"целительное прикосновение",Spell:direct.Rank);
        }
        if(!fighting && s.Mana>=60 && s.Vitals is {Mark:false,Gcd:false} && !s.Moving && s.Ui.Pane==Pane.None &&
            Ready(s,1126,direct?.Cost??0) is { } mark)
            return new(Op.Heal,"знак дикой природы",Spell:mark.Rank);
        if(!fighting && s.Mana>=60 && s.Vitals is {Thorns:false,Gcd:false} && !s.Moving && s.Ui.Pane==Pane.None &&
            Ready(s,467,direct?.Cost??0) is { } thorns)
            return new(Op.Heal,"шипы",Spell:thorns.Rank);
        return null;
    }
    public ActionPlan Fight(Snapshot s,Actor unit,bool defend)
    {
        if(s.Moving) return new(Op.Halt,"остановка перед применением");
        int quest=IntentPlanner.For(unit,s);
        if(s.Vitals==null)
            return new(s.Mana>=10 && unit.Sight?Op.Cast:Op.Melee,defend?"ответ на угрозу":"открытие боя",quest,unit.Id,Spell:5176);
        if(s.Vitals.Gcd) return new(Op.Wait,"общая перезарядка");
        // When every exit has failed, Recover already had priority. Do not
        // reserve an unaffordable heal at the cost of the only available hit.
        int reserve=exposed && !cornered?GroupReserve(s.Vitals):
            (Ready(s,5185)?.Cost??0)*(exposed || s.Hp<65?2:1);
        if(defend && forecastFor==unit.Id && forecast!=null && unit.Hp>25)
            reserve=Math.Max(reserve,forecast.Reserve);
        if(defend && s.Time-rootAt>5 && Ready(s,339,reserve) is { } root)
        {
            var add=s.Units.FirstOrDefault(x=>x.Attacker && !x.Rooted && !x.Stunned && !x.Dead && x.Sight &&
                x.Id!=unit.Id && !x.Melee && root.InRange(x.Pos.Distance(s.Pos)));
            if(add!=null)
            {
                return new(Op.Cast,"сдержать второго противника",IntentPlanner.For(add,s),add.Id,Spell:root.Rank);
            }
        }
        var distance=unit.Pos.Distance(s.Pos);
        if(unit.Sight && defend && (moonTarget!=unit.Id || s.Time-moonAt>=9) && !unit.Dotted && unit.Hp>=65 && s.Mana>45 && (decline<.5 || unit.Hp/decline>6) &&
            Ready(s,8921,reserve) is { } moon && moon.InRange(distance,!defend))
            return new(Op.Cast,"лунный огонь",quest,unit.Id,Spell:moon.Rank);
        if(unit.Sight && Ready(s,5176,reserve) is { } wrath && wrath.InRange(distance,!defend))
            return new(Op.Cast,defend?"гнев":"гнев с дистанции",quest,unit.Id,Spell:wrath.Rank);
        if(unit.Melee) return new(Op.Melee,"берегу ману на лечение",quest,unit.Id);
        return new(Op.Wait,defend?"жду сближения":"восстановление маны перед боем");
    }
}
