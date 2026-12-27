// Keep the director's route. Only the means of traversing it changes.
// Distance is remaining navmesh length, not the next short CTM step.
internal sealed partial class FieldTravelPlan
{
    private readonly bool expeditions;
    internal FieldTravelPlan(bool expeditions=false)=>this.expeditions=expeditions;

    private (Op action,long seq,double until,int spell)? pending;
    private double mountAfter,formAfter,dismountAfter;
    private int dismountFailures;

    internal void Discard(Snapshot s)
    {
        if(pending?.seq==s.Seq) pending=null;
        if(returning?.Before.Seq==s.Seq) returning=null;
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

    private static TripPath? Direct(Snapshot s,float? remaining)=>
        remaining is >0 and <float.PositiveInfinity
            ? new(remaining.Value,0,s.Travel?.Swimming==true?remaining.Value:0,0,true):null;

    internal ActionPlan Choose(Snapshot s,ActionPlan goal,float? remaining,Point? target=null,
        TripMetric? metric=null,HomeInn? inn=null,bool? localWork=null,int reserve=FlightView.ServiceFloor,bool manual=false)
    {
        if(goal.Op==Op.Stop)
        {
            pending=null;
            returning=null;
            ReleaseBoard(s);
            return goal;
        }
        if(s.Travel is not { } t) return goal;
        bool danger=TravelState.Danger(s);
        if(danger || !t.Active && !t.Summoning) {dismountAfter=0;dismountFailures=0;}
        if(danger && pending?.action is Op.Mount or Op.TravelForm) pending=null;
        if(Confirm(s,t) is { } check) return check;
        if(t.Taxi is {Flying:true}) return new(Op.Wait,"полёт");
        var path=Direct(s,remaining);
        if(!danger && !manual && goal.Op==Op.Walk && localWork!=true)
        {
            if(VisitMaster(s,remaining,target,metric,reserve,inn,localWork) is { } board) return board;
            if(expeditions && target is { } end)
            {
                if(metric!=null) path=metric(s.Pos,end);
                if(returning!=null && ObserveHearth(s) is { } wait) return wait;
                if(ticket==null && returning==null && flight==null && inn!=null && t.Taxi?.Open!=true &&
                    TripTransport.Best(s,end,path,metric,inn,localWork,reserve)?.Mode==TripMode.Hearth)
                {
                    returning=new(s,inn);
                    return new(Op.Hearth,"вернуться к месту привязки",Item:6948,Point:inn.Pos);
                }
            }
        }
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
        var mode=TripTransport.Ground(s,path,s.Time>=formAfter,s.Time>=mountAfter)?.Mode;
        if(mode is not (TripMode.Form or TripMode.Mount)) return goal;
        if(mode==TripMode.Form) return Request(s,Op.TravelForm,t.FormSpell,t.FormSpell switch
        {
            1066=>"водный облик",768=>"ускорение в облике кошки",_=>"походная форма"
        },1.5);
        if(s.Moving) return new(Op.Halt,"остановиться для посадки");
        return Request(s,Op.Mount,t.MountSpell,"наземный транспорт",t.CastMs/1000d+1.5);
    }
}
