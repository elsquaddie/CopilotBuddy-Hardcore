// A visit may start from the previous stop's confirmed character state.
internal sealed record ServiceProfile(int Coins,int Reserve,int[] Nodes,int[] Skills)
{
    internal bool Valid(TrialSpec spec)=>Coins>=0 && Reserve>=0 &&
        Nodes.All(x=>x>0) && Skills.All(x=>x>0) &&
        Nodes.Distinct().Count()==Nodes.Length && Skills.Distinct().Count()==Skills.Length &&
        spec is {Start:{ } point,Tour:null,Encounter:null,Quests.Length:0} &&
        LocalServiceCatalog.Sites.Any(p=>p.Near(spec.Map,spec.Zone,point,p.City));
}

internal sealed partial class TrialWorld
{
    private HashSet<int>? knownNodes,knownSkills;
    private ulong instructor;
    private long instructorVersion;
    private int ServiceZone=>Journey!=null?LocalServiceCatalog.CampaignZone(Spec.Map,pos):Spec.Zone;
    private bool ServiceArea(Point point)
    {
        if(Spec.Services==null && Journey==null) return false;
        int zone=Journey!=null?LocalServiceCatalog.CampaignZone(Spec.Map,point):Spec.Zone;
        return zone>0 && LocalServiceCatalog.At(Spec.Map,zone).Any(p=>p.Near(Spec.Map,zone,point,p.City));
    }

    private LocalFrame? ObserveServices()
    {
        if(!ServiceArea(pos)) {instructor=0;return null;}
        var nearby=LocalServiceCatalog.At(Spec.Map,ServiceZone).Where(p=>p.Near(Spec.Map,ServiceZone,pos,p.City)).ToArray();
        var city=nearby[0].City;
        knownNodes??=new(Spec.Services?.Nodes??[22,99]);
        knownSkills??=new(Spec.Services?.Skills??[54,136]);
        if(Fighting || Dead || ui.Pane!=Pane.None) instructor=0;
        var npcs=new List<LocalNpc>();
        foreach(var p in nearby)
        {
            var distance=p.Pos.Distance(pos);
            if(p.City!=city || distance>60) continue;
            ulong id=0x100000000UL+(uint)p.Entry;
            bool reach=Near(p.Pos) && physics.Map(pos,p.Pos,Spec.Map).Straight(pos,p.Pos);
            LocalCourse[] lessons=id==instructor && reach?
                p.Lessons.Where(c=>Spec.Level>=c.Level && !knownSkills.Contains(c.Skill)).ToArray():[];
            npcs.Add(new(id,p.Entry,p.Pos,reach,p.Node,lessons));
        }
        if(instructor!=0 && !npcs.Any(n=>n.Id==instructor && n.Reach)) instructor=0;
        var observed=new LocalFrame(city,coins,Journey?.ServiceReserve(water)??Spec.Services!.Reserve,
            knownNodes.Order().ToArray(),knownSkills.Order().ToArray(),[..npcs],instructor);
        return instructor==0?observed:SimulatedTrainer.Menu(observed,instructorVersion);
    }

    private string UseService(Snapshot s,ActionPlan a)
    {
        if(s.Time!=now || s.Pos!=pos || s.Map!=Spec.Map || s.Zone!=ServiceZone || !s.Calm ||
           s.Blocked || s.Guarding || s.Returning || Dead || destination!=null || casting!=null ||
           ui.Pane!=Pane.None || s.Local is not { } previous || ObserveServices() is not { } frame ||
           previous.Menu!=frame.Menu || previous.Trainer!=frame.Trainer || previous.Coins!=frame.Coins ||
           frame.Npcs.SingleOrDefault(n=>n.Id==a.Id) is not {Reach:true} npc) return "stale";
        switch(a.Op)
        {
            case Op.DiscoverFlight when instructor==0 && npc.Node>0 && a.Node==npc.Node && knownNodes!.Add(a.Node):
                break;
            case Op.VisitMaster when instructor==0 && npc.Node==0 && frame.City>0:
                instructor=npc.Id;
                instructorVersion++;
                break;
            case Op.StudySkill when instructor==npc.Id && a.Course is { } lesson &&
                TrainerMenu.Weapon(frame,npc,lesson) && (long)lesson.Cost+frame.Reserve<=coins && knownSkills!.Add(lesson.Skill):
                coins-=lesson.Cost;
                instructorVersion++;
                break;
            case Op.LeaveMaster when instructor==npc.Id:
                instructor=0;
                break;
            default:return "stale";
        }
        return a.Op.ToString();
    }
}
