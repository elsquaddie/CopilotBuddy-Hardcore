// The planner is a reader of immutable, scoped inputs, never an owner of
// dialogs, inventory, a journal slot, a movement command or a payment.
internal sealed record TripService(int Key,TripKind Kind,TripSite Site,int Cost,double Seconds,
    double Benefit,int Slots,int Level,double ValidUntil,string Evidence)
{
    // An expiring, one-stop quote has no value after the journal or bags
    // would change. It can be issued again on new physical observations.
    internal bool NextStopOnly {get;init;}
}
internal sealed record TripInputs(Snapshot Frame,int[] Quests,int Primary,TripService[] Services,
    TripSite[] Closed,int Reserve,HomeInn? Inn,bool CanLeave,int LevelGoal);
internal sealed record TripDefinition(int Quest,Contact[] Starts,Contact[] Ends,QuestPart[] Work,
    int[] Next,int? Reward,bool Delivery=false,bool Indexed=false);

internal sealed class TripMethods
{
    private readonly AreaIndex area;
    private readonly int map;
    private readonly Dictionary<int,TripDefinition> quests;
    private readonly ILookup<(int,int),int> camp;
    private readonly ILookup<int,int> providers;
    private readonly Func<int,int,double?> rate;
    private static (int,int) Cell(Point p)=>((int)Math.Floor(p.X/180),(int)Math.Floor(p.Y/180));
    private TripMethods(int map,AreaIndex area,IEnumerable<TripDefinition> definitions,Func<int,int,double?> rate)
    {
        this.rate=rate;
        this.map=map;
        this.area=area;
        quests=definitions.ToDictionary(x=>x.Quest);
        var sources=quests.Values.SelectMany(t=>t.Starts.Select(c=>(t.Quest,c)));
        camp=sources.ToLookup(x=>Cell(x.c.Pos),x=>x.Quest);
        providers=sources.ToLookup(x=>x.c.Object?-x.c.Entry:x.c.Entry,x=>x.Quest);
    }

    // Construct outside the tick. SQL-backed knowledge never substitutes for
    // eligibility, a current offer, a credit in Work or a reward in Completed.
    internal static TripMethods Indexed(int map,int level,AreaIndex area,IEnumerable<int> ids)
    {
        TripCatalog.Warm(map,area);
        return new(map,area,ids.Distinct().Select(q=>TripCatalog.Find(map,q)).OfType<TripQuest>()
            .Select(q=>new TripDefinition(q.Rule.Id,q.Starts,q.Ends,q.Work,q.Next,q.Xp(level),q.Delivery,true)),
            TripCatalog.DropRate);
    }

    internal static TripMethods Trial(TrialData data)=>new(data.Spec.Map,data.Map,data.Contacts.Select(c=>
        new TripDefinition(c.Quest,[c.Start!],[c.End!],data.Goals.Where(g=>g.Quest==c.Quest).ToArray(),
            data.Contacts.Where(next=>next.Previous==c.Quest).Select(next=>next.Quest).ToArray(),
            data.RewardExperience.GetValueOrDefault(c.Quest),data.Spec.Delivery.Contains(c.Quest))),
            (entry,item)=>data.DropRate(entry,item));

    private IEnumerable<int> Nearby(Snapshot s)
    {
        foreach(var source in s.Sources??[])
            if(source.Available && source.Id!=0)
                foreach(int q in providers[source.Object?-source.Entry:source.Entry]) yield return q;
        var (x,y)=Cell(s.Pos);
        for(int radius=0;radius<=2;radius++)
            for(int i=-radius;i<=radius;i++) for(int j=-radius;j<=radius;j++)
                if(Math.Max(Math.Abs(i),Math.Abs(j))==radius)
                    foreach(int id in camp[(x+i,y+j)]) yield return id;
    }

    internal int[] Candidates(Snapshot s,int primary,Func<int,bool> consider)
    {
        if(s.Map!=map) return [];
        var journal=(s.Journal??[]).OrderByDescending(j=>j.Id==primary)
            .ThenByDescending(j=>s.CanTurnIn(j.Id)).Select(j=>j.Id);
        return journal.Concat(Nearby(s).Take(48)).Distinct().Where(quests.ContainsKey)
            .Where(consider).Take(4).ToArray();
    }

    private static bool Permitted(TripInputs input,TripSite site)=>!input.Closed.Any(site.Matches) &&
        !Passage.Unsafe(input.Frame,site.At) && Pilot.Inside(input.Frame.Map,site.At);

    private static TripSite[] Contacts(TripInputs input,Contact[] sources,bool returning,bool current)
    {
        var s=input.Frame;
        List<TripSite> sites=[];
        foreach(var contact in sources)
        {
            var candidates=(s.Sources??[]).Where(o=>o.Id!=0 && contact.Matches(o) &&
                o.Pos.Distance(contact.Pos)<=35).Take(2).ToArray();
            if(candidates.Length>1 || candidates is [var only] && s.Sources!.Count(c=>c.Id==only.Id)!=1) continue;
            var match=candidates.FirstOrDefault();
            if(current && match!=null && (returning?!match.TurnIn:!match.Available)) continue;
            var site=new TripSite(contact.Object?-contact.Entry:contact.Entry,match?.Pos??contact.Pos,
                match!=null,match==null?"catalog":"frame"){Actor=match?.Id??0};
            if(Permitted(input,site)) sites.Add(site);
        }
        return sites.Distinct().OrderByDescending(p=>p.Seen).ThenBy(p=>p.At.Flat(s.Pos)).Take(4).ToArray();
    }

    private TripSite[] WorkSites(TripInputs input,QuestPart part)
    {
        var s=input.Frame;
        List<TripSite> result=[];
        foreach(int entry in part.Objects.Select(e=>-e).Concat(part.Creatures).Distinct().Take(12))
        {
            IEnumerable<TripSite> now=entry<0?
                (s.Resources??[]).Where(r=>!r.Cache && r.Id!=0 && r.Entry==-entry)
                    .Select(r=>new TripSite(entry,r.Pos,true,"observed object"){Actor=r.Id}):
                s.Units.Where(u=>u.Entry==entry && u.Id!=0 && u.Free && !u.Dead && !u.Elite && u.Sight &&
                    u.Level<=s.Level+Snapshot.QuestLevelGap && s.Neighbors(u)==0 && s.CanEngage(u))
                    .Select(u=>EnemySite(s,u));
            foreach(var p in now) if(Permitted(input,p)) result.Add(p);
            var known=area.Sources(entry).Where(a=>!a.Optional && !a.Elite &&
                (entry<0 || a.High>0 && a.High<=s.Level+Snapshot.QuestLevelGap))
                .OrderBy(a=>a.Pos.Flat(s.Pos)).Take(10);
            foreach(var p in known)
            {
                if(entry>0 && s.Units.Any(u=>u.Entry==entry && u.Pos.Flat(p.Pos)<8)) continue;
                var site=new TripSite(entry,entry<0?p.Pos:Approach(s.Pos,p.Pos)){Source=p.Pos};
                if(!result.Any(site.Matches) && Permitted(input,site)) result.Add(site);
            }
        }
        return result.OrderByDescending(e=>e.Seen).ThenBy(e=>e.At.Flat(s.Pos)).Take(6)
            .Select(site=>site.Entry<=0 || part.Item==0?site:site with {Probability=rate(site.Entry,part.Item)}).ToArray();
    }

    private static Point Approach(Point from,Point target)=>target.Flat(from)<28?from:target.Toward(from,28);

    private static TripSite EnemySite(Snapshot s,Actor u)
    {
        var f=BattleForecast.Estimate(s,u,CombatExperience.Empty());
        var at=Approach(s.Pos,u.Pos);
        return new TripSite(u.Entry,at,true,"observed creature")
        {
            Actor=u.Id,Source=u.Pos,KillXp=CampaignExperience.KillXp(s.Level,u.Level),
            FightSeconds=f.Seconds+EncounterCost.LootSeconds(at.Distance(u.Pos)),
            RecoverSeconds=EncounterCost.RecoverySeconds(s,f)
        };
    }

    private void Quest(TripInputs input,TripDefinition q,List<TripLeaf> leaves)
    {
        var s=input.Frame;
        var phase=s.Status(q.Quest);
        bool ready=s.CanTurnIn(q.Quest);
        bool accepted=phase==Stage.Active || ready;
        int needs=0;
        if(!accepted)
        {
            var sources=Contacts(input,q.Starts,false,true);
            if(sources.Length==0) return;
            needs=1<<leaves.Count;
            leaves.Add(new(TripKind.Accept,q.Quest,0,sources,1.6,Method:"camp"));
        }
        int rewardNeeds=needs;
        if(!ready)
        {
            var parts=accepted?(s.Work??[]).Where(w=>w.Quest==q.Quest && w.Need>w.Current).ToArray():q.Work;
            if(parts.Length==0 && !q.Delivery) return;
            bool missing=false;
            foreach(var part in parts)
            {
                int count=Math.Max(1,part.Need-part.Current);
                if(leaves.Count>=22) return;
                var options=WorkSites(input,part);
                if(options.Length==0)
                {
                    if(!accepted) return;
                    missing=true;
                    continue;
                }
                rewardNeeds|=1<<leaves.Count;
                leaves.Add(new(TripKind.Gather,q.Quest,needs,options,
                    1.4,0,part.Item==0?0:1,Count:count,Method:"district"){Item=part.Item});
            }
            if(missing) return; // Keep reachable work; no projected reward until all parts have a method.
        }
        var ends=Contacts(input,q.Ends,true,ready);
        if(ends.Length==0) return;
        double credits=(q.Indexed?TripCatalog.Find(map,q.Quest)?.Xp(s.Level):q.Reward)??0;
        // Discovery value only. A planned successor cannot also earn this bonus.
        bool unlocked=q.Next.Any(next=>!input.Quests.Contains(next) && s.Status(next)==Stage.Absent);
        double bonus=unlocked?Math.Min(credits*.25,40)*.5:0;
        leaves.Add(new(TripKind.Reward,q.Quest,rewardNeeds,ends,2.0,Xp:credits,Unlock:bonus,Method:"turn-in"));
    }

    internal TripLeaf[] Decompose(TripInputs input)
    {
        var s=input.Frame;
        if(s.Map!=map || s.Combat || s.Dead || s.Blocked || s.LinkRecovering ||
            s.Units.Any(u=>u.Attacker && !u.Dead) || !QuestAgenda.FreshJournal(s)) return [];
        List<TripLeaf> leaves=[];
        foreach(int id in input.Quests.Distinct().Take(4))
        {
            if(!quests.TryGetValue(id,out var q) || s.Status(id) is not (Stage.Active or Stage.Ready or Stage.Absent)) continue;
            if(s.Status(id)==Stage.Absent && !s.CanAccept(id)) continue;
            int before=leaves.Count;
            Quest(input,q,leaves);
            // Project a pickup only with a usable method through to reward.
            // Already accepted work may still be worthwhile without an exit.
            if(s.Status(id)==Stage.Absent && leaves.Count>before)
            {
                if(leaves[^1].Kind!=TripKind.Reward) leaves.RemoveRange(before,leaves.Count-before);
                else for(int n=before;n<leaves.Count;n++) leaves[n]=leaves[n] with {Optional=true};
            }
            if(leaves.Count>=22) break;
        }
        if(input.LevelGoal>s.Level && leaves.Count==0 && s.Slots>=2 && s.Mana>=85 && s.Hp>=90)
        {
            foreach(var u in s.Units.Where(u=>s.ExperienceTarget(u) && s.CanEngage(u) && s.Neighbors(u)==0)
                .OrderBy(u=>u.Pos.Flat(s.Pos)).Take(3))
            {
                var site=EnemySite(s,u) with {Origin="level gate"};
                int xp=CampaignExperience.KillXp(s.Level,u.Level);
                if(xp<=0 || !Permitted(input,site)) continue;
                leaves.Add(new(TripKind.Level,0,0,[site],site.FightSeconds??9,
                    site.RecoverSeconds??3,Xp:xp,Method:"level"));
                break; // Re-evaluate XP, mana, level and aggro after one kill.
            }
        }
        foreach(var request in input.Services.DistinctBy(r=>r.Key).Take(4))
        {
            if(request.Kind is not (TripKind.Supply or TripKind.Profession) || request.Key<=0 ||
                request.ValidUntil<=s.Time || request.Level>s.Level || request.Cost<0 ||
                request.Slots<0 || request.Slots>=s.Slots || request.Seconds<=0 ||
                !double.IsFinite(request.Benefit+request.Seconds+request.ValidUntil) ||
                request.Benefit<=0 || string.IsNullOrWhiteSpace(request.Evidence) || !Permitted(input,request.Site)) continue;
            leaves.Add(new(request.Kind,request.Key,0,[request.Site],request.Seconds,
                BagCost:request.Slots,Copper:request.Cost,Benefit:request.Benefit,Method:"supply",Optional:true)
                    {NextStopOnly=request.NextStopOnly});
        }
        return [..leaves];
    }
}
