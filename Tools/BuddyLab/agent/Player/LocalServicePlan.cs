// Optional local-world services. The interaction receipt is distinct from the
// subsequent world observation. An ambiguous purchase is never retried.
internal sealed class LocalServicePlan
{
    internal const string RoutePrefix="local-service/";
    private sealed record Request(LocalSite Site,ActionPlan Action,long Seq,double Sent,int Coins);
    private readonly LocalSite[] sites;
    private Request? unresolved;
    private Request? pending;
    private Request? dropped;
    private LocalSite? opened;
    private LocalSite? destination;
    private double? missingSince;
    private ulong owner;
    private double retryClose;
    internal int ConfirmedFlights {get;private set;}
    internal int ConfirmedSkills {get;private set;}
    internal int Rejected {get;private set;}
    internal int Dropped {get;private set;}
    internal int Unconfirmed {get;private set;}
    internal bool Pending=>pending!=null || opened!=null || destination!=null;
    internal void Replaced(long seq)
    {
        if(pending?.Seq!=seq) return;
        if(pending.Action.Op is Op.DiscoverFlight or Op.VisitMaster) destination=pending.Site;
        pending=null;
    }

    internal LocalServicePlan():this(LocalServiceCatalog.Sites) {}
    internal LocalServicePlan(LocalSite[] sites)=>this.sites=sites;

    private static ActionPlan Wait(Snapshot s,string why)=>new(s.Moving?Op.Halt:Op.Wait,why);

    private ActionPlan Send(Snapshot s,LocalSite site,ActionPlan action)
    {
        destination=null;
        missingSince=null;
        pending=new(site,action,s.Seq,s.Time,s.Local!.Coins);
        return action;
    }

    private static void ReleaseRoute(Travel travel)
    {
        if(travel.ActiveKey?.StartsWith(RoutePrefix,StringComparison.Ordinal)==true) travel.Complete();
    }

    // Observe even if a defensive action will take precedence this frame.
    // A receipt cannot substitute for a missing observation at the service.
    internal void Observe(Snapshot s,Travel travel)
    {
        if(!double.IsFinite(s.Time)) return;
        var frame=s.Local is {Nodes:not null,Skills:not null,Npcs:not null} state?state:null;
        if(unresolved is {} prior && frame!=null && s.Seq>prior.Seq && s.Time>=prior.Sent &&
            prior.Site.Map==s.Map && prior.Site.City==frame.City && !s.Dead && !s.LinkRecovering && Paid(prior,frame))
        {
            unresolved=null;
            ConfirmedSkills++;
        }
        if(frame==null || destination is {} towards && !towards.Near(s.Map,s.Zone,s.Pos,frame.City))
        {
            destination=null;
            missingSince=null;
            ReleaseRoute(travel);
        }
        if(opened is { } site && (frame==null || frame.Menu!=owner || !site.Near(s.Map,s.Zone,s.Pos,frame.City)))
            opened=null;
        Resolve(s,travel,frame);
    }

    private void Resolve(Snapshot s,Travel travel,LocalFrame? frame)
    {
        if(pending is not { } request || s.Seq<=request.Seq || s.Time<request.Sent) return;
        var act=request.Action;
        if(s.Last is {Issued:false} r && r.Seq==request.Seq && r.Command==act)
        {
            pending=null;
            if(r.Effect=="stale")
            {
                // No interaction took place. Re-select from the fresh frame once,
                // then back off if dispatch keeps missing its execution deadline.
                Dropped++;
                var previous=dropped;
                dropped=request;
                if(previous?.Site!=request.Site || previous.Action.Op!=act.Op ||
                    s.Time-previous.Sent>=3)
                {
                    if(act.Op is Op.DiscoverFlight or Op.VisitMaster && frame!=null &&
                        request.Site.Near(s.Map,s.Zone,s.Pos,frame.City)) destination=request.Site;
                    return;
                }
            }
            else Rejected++;
        }
        else if(frame!=null && request.Site.Near(s.Map,s.Zone,s.Pos,frame.City))
        {
            switch(act.Op)
            {
                case Op.DiscoverFlight when frame.Nodes.Contains(act.Node):
                    ConfirmedFlights++;
                    pending=null;
                    return;
                case Op.VisitMaster when frame.Menu==act.Id:
                    opened=request.Site;
                    owner=act.Id;
                    pending=null;
                    return;
                case Op.StudySkill when Paid(request,frame):
                    ConfirmedSkills++;
                    pending=null;
                    return;
                case Op.LeaveMaster when frame.Menu==0:
                    opened=null;
                    pending=null;
                    return;
            }
            if(s.Time-request.Sent<3) return;
        }
        if(pending!=null)
        {
            Unconfirmed++;
            if(act.Course!=null) unresolved=request;
        }
        travel.Defer(request.Site.Key,s.Time+30);
        if(act.Op==Op.LeaveMaster) retryClose=s.Time+3;
        pending=null;
    }

    private static bool Paid(Request request,LocalFrame frame)=>request.Action.Course is {} course &&
        frame.Skills.Contains(course.Skill) && frame.Coins==request.Coins-course.Cost;

    private bool Missing(Snapshot s,LocalFrame state,LocalCourse c)=>
        unresolved==null && s.Level>=c.Level && !state.Skills.Contains(c.Skill) &&
        !ProfessionFrame.IsPrimary(c.Skill) && !Secondary.Trades.ContainsKey(c.Skill);

    private static bool Affordable(LocalFrame state,LocalCourse offer)=>
        offer.Cost>=0 && state.Reserve>=0 && (long)offer.Cost+state.Reserve<=state.Coins;

    private LocalCourse? Lesson(Snapshot s,LocalFrame state,LocalSite provider,LocalNpc npc)
    {
        // A discount is safe, while a changed type, raised price or duplicate
        // listing calls for a fresh review. Never trust an old menu index.
        return npc.Lessons.Where(offer=>Affordable(state,offer) && Missing(s,state,offer) &&
                TrainerMenu.Weapon(state,npc,offer) &&
                provider.Lessons.Any(c=>c.Spell==offer.Spell && c.Skill==offer.Skill &&
                    c.Level==offer.Level && c.Cost>=offer.Cost))
            .OrderBy(c=>c.Cost).ThenBy(c=>c.Skill).FirstOrDefault();
    }

    private ActionPlan? Menu(Snapshot s,Travel travel,LocalFrame state,LocalSite site)
    {
        if(state.Menu!=owner)
        {
            opened=null;
            return null;
        }
        if(s.Moving || s.Time<retryClose) return Wait(s,"жду закрытия окна наставника");
        if(travel.Allowed(site.Key,s.Time) && site.Near(s.Map,s.Zone,s.Pos,state.City) &&
            site.Visible(state) is {Reach:true,Lessons:not null} npc && npc.Id==owner &&
            npc.Pos.Distance(s.Pos)<=5 && Lesson(s,state,site,npc) is { } next)
            return Send(s,site,new(Op.StudySkill,"изучить доступный навык",Id:owner,Course:next));
        travel.Defer(site.Key,s.Time+30);
        return Send(s,site,new(Op.LeaveMaster,"закончить обучение",Id:owner));
    }

    private bool Needed(Snapshot s,LocalFrame frame,LocalSite site)=>
        site.Near(s.Map,s.Zone,s.Pos,frame.City) && (site.Node>0 ? !frame.Nodes.Contains(site.Node) :
            site.Lessons.Any(c=>Missing(s,frame,c) && Affordable(frame,c)));

    private ActionPlan Approach(Snapshot s,Travel travel,LocalSite site,LocalNpc? npc)
    {
        var target=npc?.Pos??site.Pos;
        // The catalog does not prove a currently present or reachable actor.
        if(s.Pos.Distance(target)<(npc==null?10:3))
        {
            missingSince??=s.Time;
            if(s.Time-missingSince<2) return Wait(s,"уточняю доступ к выбранной услуге");
            destination=null;
            missingSince=null;
            travel.Defer(site.Key,s.Time+30);
            return Wait(s,"нет подтверждённого доступа к услуге");
        }
        missingSince=null;
        var plan=travel.Go(s,[new(Job.Trainer,0,target,npc?.Id??0,site.Key,3)],rehearse:true);
        return plan.Op==Op.Walk ? plan with {Reason=site.Node>0?"к распорядителю полётов":"к наставнику в столице"} : plan;
    }

    internal ActionPlan? Step(Snapshot s,Travel travel)
    {
        Observe(s,travel);
        if(s.Local is not {Nodes:not null,Skills:not null,Npcs:not null} frame ||
            s.Dead || s.Hp<=0 || s.Blocked || s.Guarding || s.Returning || !s.Calm ||
            s.Casting || !double.IsFinite(s.Time)) return null;
        if(s.Ui.Pane==Pane.Gossip && pending is {Action.Op:Op.VisitMaster} request &&
           s.Time-request.Sent<2 && s.Last is {Issued:true} last && last.Seq==request.Seq)
            return new(Op.VisitMaster,"выбрать обучение оружию",Id:request.Action.Id);
        if(s.Ui.Pane!=Pane.None && !(s.Ui.Pane==Pane.Trainer && frame.Menu!=0 && (Pending || owner==frame.Menu))) return null;
        if(pending!=null) return Wait(s,"жду подтверждения услуги");
        if(opened is { } provider && Menu(s,travel,frame,provider) is { } study) return study;
        if(frame.Menu!=0) return null;
        bool Available(LocalSite p)=>Needed(s,frame,p) && travel.Allowed(p.Key,s.Time);
        if(destination is {} selected && !Available(selected))
        {
            destination=null;
            missingSince=null;
            ReleaseRoute(travel);
        }
        // The travel corridor can be consumed by arrival or a dismount before
        // an interaction was issued. Keep the service itself until hand-off.
        var site=destination??=travel.Prefer(sites.Where(Available),p=>p.Key,p=>p.Pos.Distance(s.Pos));
        if(site==null)
        {
            ReleaseRoute(travel);
            return null;
        }
        var npc=site.Visible(frame);
        if(npc is not {Reach:true} || npc.Pos.Distance(s.Pos)>5) return Approach(s,travel,site,npc);
        missingSince=null;
        travel.Complete();
        if(s.Moving) return Wait(s,"остановка у наставника или распорядителя");
        return Send(s,site,site.Node>0?
            new(Op.DiscoverFlight,"открыть местную точку полёта",Id:npc.Id,Node:site.Node):
            new(Op.VisitMaster,"проверить обучение в столице",Id:npc.Id));
    }
}
