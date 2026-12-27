// Optional test physics. A patrol follows a measured straight lane on the mesh.
// Once attacked, its old schedule no longer moves the combatant.
internal sealed partial class TrialWorld
{
    internal int FailedPursuitSteps {get;private set;}
    internal int LostAggro=>Evaded;
    internal int ReturnedHome {get;private set;}
    internal int Reengaged {get;private set;}
    private double? lastReset,homeAt;
    private double lastCombat;
    internal bool StableExit(int expected,int priorContacts=0)=>Pursuit && expected>0 && !Dead && !Fighting &&
        LostAggro==expected && ReturnedHome==expected && Reengaged==priorContacts &&
        !enemies.Any(u=>u.Chase.Returning || ReentrySoon(u)) &&
        lastReset is double lost && now-Math.Max(lost,lastCombat)>=15-1e-6 && homeAt is double home && now-home>=5-1e-6;

    // Validation only. Do not finish the trial while a scheduled patrol
    // is already approaching along a lane that will intersect us in 5 s.
    private bool ReentrySoon(Unit u)
    {
        if(u.State is not {Hostile:true,Dead:false} mob || u.Patrol is not {} route) return false;
        var end=mob.Pos.Toward(route.end,Math.Min(mob.Pos.Distance(route.end),5*route.speed));
        return Passage.Clearance(pos,mob.Pos,end)<AggroRadius(mob);
    }

    private int AggroRadius(Actor mob)=>Math.Clamp(18+mob.Level-Spec.Level,9,24);
    internal double HealLag {get;set;}
    internal double? FirstHealSent {get;private set;}
    internal double? FirstHealReleased {get;private set;}
    internal int SpentMana {get;private set;}
    internal int BlockedSteps {get;private set;}
    private (Point center,float radius)? obstacle;
    internal void OpenLane()=>obstacle=null;
    internal void BlockLane(Point point,float radius)
    {
        if(!(radius>0 && radius<=4) || point.Flat(pos)<=radius)
            throw new InvalidDataException("Obstacle must not overlap the player");
        obstacle=(physics.Map(pos,point,Spec.Map).Ground(point),radius);
    }
    internal void ScheduleSpawn(Spawn spawn,double at)
    {
        bool known=spawn.Entry>0?data.Types.ContainsKey(spawn.Entry):
            spawn.Entry<0 && data.Goals.Any(g=>g.Objects.Contains(-spawn.Entry));
        if(!double.IsFinite(at) || at<=now || !known || spawn.Low>spawn.High)
            throw new InvalidDataException("Invalid scheduled spawn");
        var floor=physics.Map(pos,spawn.Pos,Spec.Map);
        due.Enqueue((0,spawn with {Pos=floor.Ground(spawn.Pos)}),at);
    }
    private uint earnedXp;
    // Approximation of the open-world leash. It is not a distance budget
    // for the player. Only a pursuer far from ITS origin may turn around.
    // Default stress profile exceeds the local core's 30 yd and 11 s.
    internal float ChaseRadius {get;set;}=60;
    internal double ChaseSeconds {get;set;}=16;
    private sealed class ChaseClock { internal double Last; }
    private sealed class Trail(Point spawn)
    {
        internal Point Origin=spawn;
        internal ChaseClock? Clock;
        internal readonly Stack<Point> Steps=[];
        internal bool Returning,Reset;
    }
    private void ExtendChase(Unit u,ChaseClock? group=null)
    {
        var trail=u.Chase;
        if(trail.Clock==null)
        {
            trail.Origin=u.State.Pos;
            if(trail.Reset) Reengaged++;
            trail.Clock=group??new ChaseClock();
        }
        trail.Clock.Last=now;
    }

    private bool FollowOrReset(Unit u,double dt)
    {
        var t=u.Chase;
        var mob=u.State;
        if(t.Returning)
        {
            // Retrace physical steps. During evade the unit is alive but
            // unavailable. On reaching home ordinary aggro is possible again.
            double distance=dt*u.Speed*1.5;
            var at=mob.Pos;
            while(distance>0 && t.Steps.TryPeek(out var point))
            {
                float yards=at.Distance(point);
                if(yards>distance){at=at.Toward(point,(float)distance);break;}
                at=t.Steps.Pop();
                distance-=yards;
            }
            if(t.Steps.Count==0){t.Returning=false;ReturnedHome++;homeAt=now;}
            u.State=mob with {Pos=at,Free=!t.Returning};
            return true;
        }
        if(!mob.Attacker) return false;
        if(t.Clock==null || now<Math.Max(u.StunnedUntil,u.RootUntil)) ExtendChase(u);
        if(ChaseRadius<=0 || mob.Pos.Flat(t.Origin)<=ChaseRadius || now-t.Clock!.Last<ChaseSeconds) return false;
        Evaded++;
        lastReset=now;
        t.Returning=true;
        t.Reset=true;
        t.Clock=null;
        u.RootUntil=u.StunnedUntil=0;
        u.State=mob with {Attacker=false,Free=false,OwnLoot=false,Dotted=false,Health=u.Full};
        return true;
    }

    private void Follow(Unit unit,double dt,float distance)
    {
        var mob=unit.State;
        var next=mob.Pos.Toward(pos,(float)Math.Min(unit.Speed*dt,distance-3));
        if((IndexedProfiles || Pursuit) && unit.Challenge==null)
        {
            try
            {
                var terrain=physics.Map(mob.Pos,pos,Spec.Map);
                next=terrain.WalkSurface(mob.Pos,next);
                if(next.Distance(mob.Pos)<.001f || !terrain.Straight(mob.Pos,next))
                {
                    FailedPursuitSteps++;
                    return;
                }
            }
            catch(InvalidDataException){FailedPursuitSteps++;return;}
            if(Pursuit) unit.Chase.Steps.Push(mob.Pos);
        }
        unit.State=mob with {Pos=next};
    }
    internal void Patrol(ulong id,Point goal,float speed=2.5f)
    {
        var unit=enemies.Single(u=>u.State.Id==id);
        var mob=unit.State;
        if(mob.Dead || mob.Attacker || unit.Chase.Returning || !(speed>0 && speed<=unit.Speed))
            throw new InvalidDataException("Invalid patrol state");
        var floor=physics.Map(mob.Pos,goal,Spec.Map);
        var end=floor.Ground(goal);
        if(!floor.Straight(mob.Pos,end) || Math.Abs(goal.Z-end.Z)>2)
            throw new InvalidDataException("Patrol route not verified");
        unit.Patrol=(end,speed);
    }

    private void AdvancePatrol(Unit unit,double dt)
    {
        if(unit.Patrol is not {} path) return;
        var u=unit.State;
        if(u.Attacker || u.Dead){unit.Patrol=null;return;}
        float step=(float)(dt*path.speed);
        if(u.Pos.Distance(path.end)<=step)
        {
            unit.Patrol=null;
            unit.State=u with {Pos=path.end};
        }
        else unit.State=u with {Pos=physics.Map(u.Pos,path.end,Spec.Map).Ground(u.Pos.Toward(path.end,step))};
    }
}
