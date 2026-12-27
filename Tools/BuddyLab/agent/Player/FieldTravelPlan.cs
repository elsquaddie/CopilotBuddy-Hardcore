// Keep the director's route. Only the means of traversing it changes.
// Distance is remaining navmesh length, not the next short CTM step.
internal sealed partial class FieldTravelPlan
{
    private (Op action,long seq,double until,int spell)? pending;
    private double mountAfter,formAfter,dismountAfter;
    private int dismountFailures;

    internal void Discard(Snapshot s)
    {
        if(pending?.seq==s.Seq) pending=null;
        if(flight?.Seq==s.Seq) ReleaseBoard(s);
    }

    private ActionPlan Request(Snapshot s,Op op,int spell,string reason,double timeout)
    {
        pending=(op,s.Seq,s.Time+timeout,spell);
        return new(op,reason,Spell:spell);
    }

    private ActionPlan? Confirm(Snapshot s,TravelState t)
    {
        if(pending is not { } p) return null;
        bool changed=p.action switch
        {
            Op.Mount=>t.Mounted,
            Op.TravelForm=>t.Form && t.ActiveForm==p.spell,
            _=>!t.Active && !t.Summoning
        };
        if(changed)
        {
            pending=null;
            dismountFailures=0;
            return null;
        }
        if(s.Last is { } last && last.Seq==p.seq && last.Command.Op==p.action && !last.Issued)
        {
            pending=null;
            if(last.Effect is "stale" or "stopped" or "cooldown" or "held") return null;
        }
        else if(s.Time<p.until) return new(Op.Wait,"жду подтверждения способа передвижения");
        pending=null;
        if(p.action==Op.Mount) mountAfter=s.Time+30;
        else if(p.action==Op.TravelForm) formAfter=s.Time+15;
        // In combat the only legal step while still mounted or shifted is
        // another verified dismount. Never latch a terminal travel failure.
        else if(TravelState.Danger(s)) dismountFailures=0;
        else if(++dismountFailures>=2)
        {
            dismountFailures=0;
            dismountAfter=s.Time+5;
            return new(Op.Stop,"не подтверждено спешивание");
        }
        return null;
    }

    internal ActionPlan Choose(Snapshot s,ActionPlan goal,float? remaining,Point? target=null)
    {
        if(s.Travel is not { } t || goal.Op==Op.Stop) return goal;
        bool danger=TravelState.Danger(s);
        if(danger || !t.Active && !t.Summoning) {dismountAfter=0;dismountFailures=0;}
        if(danger && pending?.action is Op.Mount or Op.TravelForm) pending=null;
        if(Confirm(s,t) is { } check) return check;
        if(t.Taxi is {Flying:true}) return new(Op.Wait,"полёт");
        if(!danger && goal.Op==Op.Walk && VisitMaster(s,remaining,target) is { } flight) return flight;
        if(t.Summoning || t.Active)
        {
            if(!danger && t.Summoning) return new(Op.Wait,"призыв транспорта");
            bool terrainChanged=(t.Swimming || goal.WaterLevel!=null) && (t.Mounted || t.ActiveForm is 783 or 768) ||
                !t.Swimming && t.ActiveForm==1066;
            if(!danger && !terrainChanged && goal.Op is Op.Walk or Op.Wait or Op.Halt) return goal;
            if(!danger && s.Time<dismountAfter) return new(Op.Wait,"сверяю состояние транспорта");
            return Request(s,Op.Dismount,0,danger?"спешиться для защиты":"спешиться перед действием",.8);
        }
        if(goal.WaterLevel!=null && !t.Swimming) return goal;
        if(goal.Op!=Op.Walk || remaining is not >0 || !float.IsFinite(remaining.Value) ||
            !t.Safe(s) || goal.Point is not { } step || Passage.Unsafe(s,step)) return goal;
        double foot=remaining.Value/(t.Swimming?4.72:7);
        // Include the time spent mounting and a margin for changing form.
        double shift=s.Time>=formAfter && t.CanShift(s)?foot/(1+t.ShiftBonus/100d)+.5:double.PositiveInfinity;
        double ride=t.Outdoors && t.Grounded && !t.Swimming && s.Time>=mountAfter && t.MountSpell>0 && t.Bonus is >0 and <=100 && t.CastMs>0
            ? foot/(1+t.Bonus/100d)+t.CastMs/1000d+.65:double.PositiveInfinity;
        if(foot-Math.Min(ride,shift)<.75) return goal;
        if(shift<=ride) return Request(s,Op.TravelForm,t.FormSpell,t.FormSpell switch
        {
            1066=>"водный облик",768=>"ускорение в облике кошки",_=>"походная форма"
        },1.5);
        if(s.Moving) return new(Op.Halt,"остановиться для посадки");
        return Request(s,Op.Mount,t.MountSpell,"наземный транспорт",t.CastMs/1000d+1.5);
    }
}
