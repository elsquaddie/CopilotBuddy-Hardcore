// The index can suggest a remote habitat. Only a matching observed actor
// may be selected for combat, with Director's normal risk and retreat checks.
internal sealed class CampaignPlan(CampaignAreas areas,Shop[] shops,int zone,int waterPrice)
{
    private readonly Pathfinder paths=new();
    private readonly CampaignVeto veto=new();
    private readonly Dictionary<Spawn,double> deferred=[];
    private readonly Dictionary<Spawn,int> tooStrong=[];
    private readonly Dictionary<Spawn,double> returns=[];
    public int UnsafeReturns {get;private set;}
    internal static bool Threatens(Spawn spawn,double due,Point pos,double time)=>
        spawn.Hostile(5) && due>=time && due<=time+60 && spawn.Pos.Flat(pos)<30;

    private bool Exposed(Snapshot s)
    {
        foreach(var pair in returns)
            if(Threatens(pair.Key,pair.Value,s.Pos,s.Time)) return true;
        return false;
    }
    private CampaignSite? site;
    private Corridor? corridor;
    private double retry,started;
    private ulong target;
    private Shop? stop;
    public CampaignStrategy? Strategy {get;init;}
    public int Budget=>Strategy?.Reserve??Needed?.Price??0;
    public bool Active {get;set;}
    public int Zone {get;private set;}=zone;
    public string Area {get;private set;}="start";
    public Lesson? Needed {get;private set;}
    public void ReviewTraining(Lesson? lesson)
    {
        Needed=lesson;
        veto.Progress();
    }
    public bool Authorized(ulong id)=>Active && id!=0 && target==id;
    public void Killed(Actor mob,double now)
    {
        veto.Progress();
        if(mob.Id!=target || site==null) return;
        deferred[site.Target]=now+site.Target.Respawn;
        if(site.Target.Hostile(5)) returns[site.Target]=deferred[site.Target];
        target=0;
        site=null;
    }

    private ActionPlan? Service(Snapshot s,Travel travel)
    {
        var town=s.Camp!;
        bool train=Needed!=null && town.Coins>=Needed.Price;
        bool topUp=Strategy!=null && s.Bag is {Water:>0 and <=4} &&
            shops.Any(x=>x.Vendor && x.Pos.Distance(s.Pos)<=35);
        bool water=(s.Bag is {Water:0} || topUp) && town.Coins>=Budget+waterPrice;
        bool sell=town.Junk.Length>0 && (s.Slots<=4 || !train && Needed!=null &&
            town.Coins+town.Junk.Sum(j=>j.Count*j.Price)>=Needed.Price);
        if(!train && !sell && !water) {stop=null;return null;}
        if(stop==null || stop.Trainer!=train)
        {
            Strategy?.Depart();
            stop=shops.Where(x=>x.Trainer==train).MinBy(x=>x.Pos.Distance(s.Pos))
                ??throw new InvalidDataException("No service");
            site=null;
            target=0;
            travel.Complete();
        }
        if(town.Shops.Any(p=>p.Id==stop.Id && p.Reach))
        {
            travel.Complete();
            if(s.Moving) return new(Op.Halt,"остановка у прилавка");
            return new(train?Op.VisitTrainer:Op.VisitVendor,train?"обновить боевые навыки":"продать добычу",Id:stop.Id);
        }
        return travel.Go(s,[new(train?Job.Trainer:Job.Vendor,0,stop.Pos,stop.Id,"service/"+stop.Entry,3)],rehearse:true);
    }

    private ActionPlan Defer(Snapshot s,Travel travel,string reason)
    {
        if(site!=null) deferred[site.Target]=s.Time+50;
        site=null;
        target=0;
        travel.Complete();
        return new(s.Moving?Op.Halt:Op.Wait,reason);
    }

    public ActionPlan Next(Snapshot s,Travel travel,Func<Actor,ActionPlan> engage)
    {
        if(Service(s,travel) is { } service) return service;
        if(site==null)
        {
            if(s.Time>=retry)
            {
                site=areas.Choose(s.Pos,s.Level,paths,p=>deferred.GetValueOrDefault(p)<=s.Time &&
                    p.Low<=s.Level && tooStrong.GetValueOrDefault(p)<=s.Level && !veto.Blocked(p,s.Units) &&
                    (p.Pos.Distance(s.Pos)>80 ||
                    s.Units.Any(a=>!a.Dead && a.Entry==p.Entry && a.Pos==p.Pos && a.Level<=s.Level && CampaignExperience.KillXp(s.Level,a.Level)>0)),s.Units,strategy:Strategy);
                corridor=site==null?null:new Corridor(site.Course,paths.Map(s.Pos,site.Course.Goal.Target,s.Map));
                started=s.Time;
                // Repeating a full map query on the same snapshot cannot open
                // a blocked route. Wake on the next respawn or cooldown.
                retry=site==null?deferred.Values.Where(t=>t>s.Time)
                    .DefaultIfEmpty(s.Time+60).Min():0;
            }
            if(site==null) return new(Op.Wait,"ожидаю доступный участок");
        }
        var spawn=site.Target;
        var goal=site.Course.Goal;
        float distance=s.Pos.Distance(spawn.Pos);
        if(s.Time-started>120+site.Course.Route.Yards/4 || !travel.Allowed(goal.Key,s.Time))
            return Defer(s,travel,"не удаётся подойти");
        if(distance<65)
        {
            var mob=s.Units.FirstOrDefault(a=>a.Entry==spawn.Entry && a.Pos==spawn.Pos && !a.Dead);
            if(mob==null) return Defer(s,travel,"цель не обнаружена");
            Area=site.Area;
            Zone=site.Zone;
            if(veto.Unrewarding(spawn,mob,s.Level)) return Defer(s,travel,"цель больше не даёт опыта");
            if(mob.Level>s.Level)
            {
                tooStrong[spawn]=mob.Level;
                return Defer(s,travel,"отложено до повышения уровня");
            }
            if(distance<=s.OpeningRange && mob.Sight)
            {
                // A currently empty patch is not an escape route when another
                // hostile can reappear there during combat or recovery.
                if(Exposed(s))
                {
                    UnsafeReturns++;
                    return Defer(s,travel,"возвращение противника во время боя");
                }
                if(!s.CanEngage(mob)) return Defer(s,travel,"отказ от опасного боя");
                target=mob.Id;
                var cmd=engage(mob);
                if(cmd.Op==Op.Wait && (cmd.Forecast!=null || !travel.Allowed("hunt"+mob.Id,s.Time)))
                {
                    if(cmd.Forecast!=null && s.Vitals!=null) veto.Rejected(spawn,mob,cmd.Forecast,s.Vitals.Max);
                    return Defer(s,travel,cmd.Reason);
                }
                return cmd;
            }
        }
        var (step,issue)=corridor!.Advance(s);
        return step!=null && !Passage.Unsafe(s,step.Value)
            ?new(Op.Walk,"подход к выбранной группе",Point:step)
            :Defer(s,travel,issue??"нет безопасного шага");
    }
}
