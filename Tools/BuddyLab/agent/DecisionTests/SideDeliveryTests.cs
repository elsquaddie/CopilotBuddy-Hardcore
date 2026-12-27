internal static class SideDeliveryTests
{
    private static void Check(bool value,string why)
    {
        if(!value) throw new InvalidDataException("Side delivery: "+why);
    }

    // Rounded positions from field-20261226-231848, Seq 14719–16263.
    // Interpolate motion only. These are not a replay of combat or the game clock.
    private static readonly Point[] Turns=[
        new(-2144,-879,-6),new(-2175,-885,-5),new(-2210,-885,-8),new(-2245,-887,-8),
        new(-2213,-886,-8),new(-2180,-885,-6),new(-2153,-869,-8),new(-2144,-834,-7),
        new(-2153,-856,-8),new(-2167,-881,-6),new(-2194,-885,-7),new(-2230,-885,-9),new(-2252,-887,-7)];

    private static void Exercise(int main,int side,Point[] points,bool loop,bool combat=false)
    {
        var tracker=new FieldProgress {RequireObjective=true,Primary=main};
        var planner=new IntentPlanner(false,false);
        var travel=new Travel(true);
        var agenda=new QuestAgenda();
        var goal=new Goal(Job.HandIn,side,new(-2550,-400,0),0,"hand/"+side,3);
        int tick=0;
        int alarms=0;
        Snapshot Frame(Point pos)=>new(tick+1,tick*.2,pos,Stage.Absent,Stage.Absent,[],new(),
            Moving:true,Combat:combat,Level:10,Journal:[new(main,Stage.Active),new(side,Stage.Ready)],
            Work:[new(main,501,2,6,[101],[],[])],Sources:[],Completed:[],
            View:new(tick+2,20,15,0,0,0,0,0,0,false));
        agenda.Commit(Frame(points[0]),main,"primary");
        Check(agenda.Primary==main,"primary not admitted");
        for(int lap=0;lap<(loop?2:1);lap++)
        {
            for(int i=1;i<points.Length;i++)
            {
                travel.Arrive(goal); // New corridor, same receiver.
                Point a=points[i-1],b=points[i];
                int count=Math.Max(1,(int)Math.Ceiling(a.Distance(b)/1.3));
                for(int j=0;j<count;j++,tick++)
                {
                    float u=(float)j/count;
                    var s=Frame(new(a.X+(b.X-a.X)*u,a.Y+(b.Y-a.Y)*u,a.Z+(b.Z-a.Z)*u));
                    if(tracker.Watch(s,travel,planner,agenda) is not {} action) continue;
                    Check(loop && action.Op==Op.Halt && agenda.Primary==main && !tracker.SeekReward &&
                        !agenda.Cooling(main,s.Time),"unexpected interruption or primary lost");
                    if(++alarms==1)
                    {
                        Check(action.Quest==0 && travel.Allowed(goal.Key,s.Time),"no alternative approach");
                        continue;
                    }
                    Check(action.Quest==side && !travel.Allowed(goal.Key,s.Time) &&
                        travel.Allowed(goal.Key,s.Time+FieldProgress.DeliveryRetry) &&
                        agenda.Primary==main,"repeated failure must defer only the receiver");
                    return;
                }
            }
            if(loop) Array.Reverse(points);
        }
        Check(!loop,"undetected repeated hand-in path");
    }

    public static void Run()
    {
        Exercise(756,751,[..Turns],true);
        Exercise(100,101,[new(0,0,0),new(90,0,0),new(0,0,0),new(90,0,0)],true);
        Exercise(100,101,[new(0,0,0),new(145,0,0),new(0,0,0),new(0,160,0)],false);
        Exercise(756,751,Turns,false,true);
    }
}
