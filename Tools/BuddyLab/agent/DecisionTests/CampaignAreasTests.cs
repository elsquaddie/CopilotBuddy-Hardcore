internal static class CampaignAreasTests
{
    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException("Campaign areas: "+message);
    }

    public static void Run()
    {
        var index=AreaIndex.Load(1);
        var areas=CampaignAreas.Load(1,index);
        Check(areas.Spawns.Length is >0 and <=500,"bounded population");
        Check(areas.Spawns.All(s=>index.Sources(s.Entry).Contains(s) && !s.Optional && !s.Elite && s.Respawn>0),
            "only regular respawning members of the installed index");
        var physics=new Pathfinder();
        var here=physics.Map(Pilot.Origin,Pilot.Origin).Ground(Pilot.Origin);
        Check(areas.Choose(here,1,physics,_=>false)==null,"all targets unavailable");
        Check(areas.Choose(World.Letter.Receiver.Pos,3,physics)!=null,"resume after delivery");
        var living=areas.Spawns.Select((s,i)=>new Actor((ulong)i+1,s.Entry,s.Pos,s.High,Hostile:s.Hostile(5))).ToArray();
        var bySpawn=areas.Spawns.Zip(living).ToDictionary(pair=>pair.First,pair=>pair.Second);
        var blocked=areas.Choose(here,1,physics,null,[living[0] with {Attacker=true}]);
        Check(blocked==null,"do not plan a voluntary pull under attack");
        var zones=new HashSet<int>();
        var exit=new EscapeRoute();
        var strategy=new IntentPlanner(false,false);
        foreach(int control in new[]{1,6,10,15,20,25,30})
            Check(Pilot.Inside(1,areas.Start(control)) && Pilot.Supported(1,areas.Zone(control)),"control area");
        // Block the last nine selections, including across a level boundary.
        // This tests population depth independently of TrialWorld's respawn clock.
        var recent=new Queue<Spawn>();
        for(int level=1;level<=30;level++)
        for(int choice=0;choice<10;choice++)
        {
            var consumed=recent.ToHashSet();
            var active=bySpawn.Where(x=>!consumed.Contains(x.Key)).Select(x=>x.Value).ToArray();
            var site=areas.Choose(here,level,physics,s=>!consumed.Contains(s),active,s=>bySpawn[s])
                ??throw new InvalidOperationException($"No safe route at level {level} from {here}");
            Check(!consumed.Contains(site.Target),"must rotate away from unavailable spawns");
            recent.Enqueue(site.Target);
            if(recent.Count>9) recent.Dequeue();
            zones.Add(site.Zone);
            var actor=bySpawn[site.Target];
            Check(actor.Id==site.Course.Goal.Id && actor.Level<=level+1 && CampaignExperience.KillXp(level,actor.Level)>0,"moderate live target");
            var frame=new Snapshot(1,1,site.Approach,Stage.Unknown,Stage.Unknown,active,new(),Level:level,Zone:site.Zone);
            Check(frame.ClearExit(actor,exit.Prepare(frame,actor,strategy)),"escape at approach");
            var surface=physics.Map(here,site.Approach);
            var corridor=new Corridor(site.Course,surface);
            for(int i=0;i<12000 && here.Distance(site.Approach)>.65f;i++)
            {
                var (step,issue)=corridor.Advance(frame with {Pos=here,Time=i*.1});
                Check(step!=null,$"blocked level {level} from {here}: {issue}");
                Check(Pilot.Inside(1,step!.Value),"route outside profile");
                here=surface.WalkSurface(here,here.Toward(step.Value,.7f));
            }
            Check(here.Distance(site.Approach)<1.3f,"approach not on path");
        }
        Check(zones.SetEquals([215,17]),"district transfer");
    }
}
