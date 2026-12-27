internal sealed record ServiceSignal(string Reason,double Until,float Walked,int Attempts);

// One water need per Camp (one character). Replanning an approach or losing
// sight of the provider never starts a new trip budget.
internal sealed class ServiceProgress
{
    private sealed class Mark(Point position,float walked,int strides)
    {
        public readonly Point Position=position;
        public readonly float Walked=walked;
        public readonly int Strides=strides;
        public bool Away;
    }

    private readonly Queue<Mark> checkpoints=[];
    private long sequence,lastStride,lastBegin;
    private double time,nextMark;
    private int map=-1,stock=-1,attempts,strides,entry;
    private bool active,continuous,paused;
    private Point last,origin;
    private float walked;
    private float? nearest,remaining;
    internal ServiceSignal? Deferred {get;private set;}
    internal double PausedFor {get;private set;}

    private void Restart(Point position)
    {
        walked=0;
        origin=position;
        strides=0;
        checkpoints.Clear();
        nextMark=0;
    }

    internal bool Cooling(Snapshot s)=>Deferred!=null && s.Time<Deferred.Until && s.Map==map &&
        (s.Bag is not {Water:>=0} || (s.Bag.Water==0)==(stock==0));

    private void Clear(Snapshot s)
    {
        Deferred=null;
        map=s.Map;
        stock=-1;
        lastStride=lastBegin=0;
        attempts=entry=0;
        nearest=remaining=null;
        active=continuous=false;
        Restart(s.Pos);
    }

    // A reservation can precede Travel.Focus while the pathfinder is working.
    internal void Begin(Snapshot s,Goal goal)
    {
        if(map==s.Map && lastBegin>=s.Seq) return;
        if(map!=s.Map || Deferred!=null) Clear(s);
        if(!active) Restart(s.Pos);
        attempts++;
        active=true;
        lastBegin=sequence=s.Seq;
        time=s.Time;
        last=s.Pos;
        stock=s.Bag?.Water??-1;
        PausedFor=0;
        paused=Paused(s);
        continuous=!paused;
        Approach(s,goal,null);
    }

    internal static bool Paused(Snapshot s)=>FieldProgress.Paused(s) || s.Dead || s.Combat || s.Casting ||
        s.Blocked || s.Ui.Pane!=Pane.None || s.Camp==null || s.Bag is not {Water:>=0,Eating:false,Drinking:false} ||
        s.Units.Any(u=>u.Attacker && !u.Dead) || s.View!=null && !FieldSafety.Fresh(s.View);

    private bool Approach(Snapshot s,Goal goal,float? left)
    {
        if(goal.ServiceEntry==0) return false;
        float distance=s.Pos.Flat(goal.Target);
        if(entry!=goal.ServiceEntry)
        {
            entry=goal.ServiceEntry;
            nearest=distance;
            remaining=left;
            return false;
        }
        remaining??=left;
        if(!(distance<nearest-12 || left<remaining-12)) return false;
        nearest=Math.Min(nearest??distance,distance);
        if(left!=null) remaining=Math.Min(remaining??left.Value,left.Value);
        Restart(s.Pos);
        return true;
    }

    // A recording can lack both the service destination and the remaining
    // corridor. In that case require an observed excursion and return.
    private bool Returned(Snapshot s)
    {
        if(s.Time>=nextMark)
        {
            if(checkpoints.Count==64) checkpoints.Dequeue();
            checkpoints.Enqueue(new(s.Pos,walked,strides));
            nextMark=s.Time+1;
        }
        foreach(var mark in checkpoints)
        {
            float d=mark.Position.Flat(s.Pos);
            if(d>=30) mark.Away=true;
            if(mark.Away && d<=12 && walked-mark.Walked>=70 && strides-mark.Strides>=3) return true;
        }
        return false;
    }

    private bool Backtrack(Snapshot s,Goal goal)
    {
        if(s.Camp!.Shops.Any(x=>x.Vendor && s.Pos.Flat(x.Pos)<100)) return false;
        if(goal.ServiceEntry==0) return Returned(s);
        return goal.Target.Flat(s.Pos)>110 && walked>70 && origin.Flat(s.Pos)<walked*.5f;
    }

    private bool Step(Snapshot s,Goal? goal,bool reserved)
    {
        bool pause=goal is not {Job:Job.Water,Quest:0} || Paused(s);
        bool gap=FieldProgress.DisconnectedLeg(time,last,s);
        if(reserved && (paused || pause || gap)) PausedFor+=Math.Max(0,s.Time-time);
        paused=pause;
        bool walking=!pause &&
            (s.Last is {Command:{Op:Op.Walk,Quest:0},Effect:"walk" or "following"} || s.Last==null && reserved);
        bool connected=continuous && walking && s.Time>time && !gap;
        if(connected && !reserved && goal?.ServiceEntry==0) connected=s.Seq==sequence+1 && s.Time-time<=.25;
        if(connected)
        {
            // Small consecutive strides matter even at high frame rates.
            float delta=s.Pos.Flat(last);
            walked+=delta;
            if(delta>0 && s.Last is {Effect:"walk"} r && r.Seq>lastStride)
            {
                lastStride=r.Seq;
                strides++;
            }
        }
        last=s.Pos;
        time=s.Time;
        sequence=s.Seq;
        continuous=walking;
        return connected;
    }

    internal ServiceSignal? Observe(Snapshot s,Goal? goal,float? left,bool reserved,bool paying,bool paid)
    {
        if(s.Seq<=sequence) return null;
        if(s.Map!=map || Deferred!=null && s.Time>=Deferred.Until) Clear(s);
        ServiceSignal? result=null;
        if(!s.LinkRecovering && !FieldProgress.Dropped(s) && s.Bag is {Water:>=0} bag && (!paying || paid))
        {
            if(stock>=0 && bag.Water>stock)
            {
                if(active || paid) result=new(paid?"покупка воды подтверждена":"запас воды пополнен",0,walked,attempts);
                Clear(s);
            }
            else if(stock>0 && bag.Water==0) Clear(s);
            stock=bag.Water;
        }
        if(!Step(s,goal,reserved) || Deferred!=null || goal==null) return result;
        if(!active)
        {
            active=true;
            attempts=1;
            origin=s.Pos;
        }
        if(Approach(s,goal,left) || !Backtrack(s,goal)) return result;
        bool empty=stock==0;
        string why=empty?"нет пути за водой · восстанавливаюсь на месте, сменю подход":
            "петля на пути за водой · пока есть запас, продолжаю задание";
        return Deferred=new(why,s.Time+(empty?60:180),walked,attempts);
    }
}

internal sealed partial class Camp
{
    private readonly ServiceProgress waterRoute=new();
    internal ServiceSignal? ObserveService(Snapshot s,Goal? goal,float? remaining)
    {
        bool reserved=visit?.Goal.Job==Job.Water;
        bool paying=pending?.Op==Op.StockWater;
        bool paid=paying && quote!=null && pending!.Id==owner && ServiceEvidence.Confirmed(quote,s,pending);
        return waterRoute.Observe(s,goal??(reserved?visit!.Goal:null),remaining,reserved,paying,paid);
    }
}
