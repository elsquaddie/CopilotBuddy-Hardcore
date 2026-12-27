using System.Text.Json;

// An indexed position is a place to look from. Only a subsequent observation
// and the ordinary engagement checks can produce an attack.
internal sealed class ExperienceGrounds(bool offline=false)
{
    internal FieldAtlas? Atlas {get;set;}
    internal bool Background {get;set;}
    internal Task? Ranking=>pending;
    private sealed record Site(Spawn Mob,Goal View,double Cost);
    private sealed record Omission(Point Center,float Radius,double Until,string? Key=null,bool Danger=false)
    {
        internal bool Covers(Point from,Site item)
        {
            if(Key==item.View.Key || Center.Distance(item.Mob.Pos)<Radius) return true;
            if(!Danger) return false;
            float start=Center.Flat(from);
            return Passage.Clearance(Center,from,item.View.Target)<Math.Min(38,start-.5f);
        }
    }
    private static readonly Lazy<Task<Dictionary<int,(bool Xp,bool Neutral)>>> types=
        new(()=>Task.Run(WorldCompiler.ExperienceTypes));

    internal static bool? GrantsXp(int entry)
    {
        var task=types.Value;
        return task.IsCompletedSuccessfully && task.Result.TryGetValue(entry,out var type)?type.Xp:null;
    }

    private sealed class Index(Spawn[] spawns)
    {
        private static (int,int) Cell(Point p)=>((int)MathF.Floor(p.X/60),(int)MathF.Floor(p.Y/60));
        private readonly ILookup<(int,int),Spawn> cells=spawns.Where(p=>p.Entry>0).ToLookup(p=>Cell(p.Pos));

        internal static async Task<Index> Load(int map)
        {
            await types.Value.ConfigureAwait(false);
            using var file=File.OpenRead(AreaIndex.PathFor(map));
            return new(JsonSerializer.Deserialize<Spawn[]>(file)??[]);
        }

        private IEnumerable<Spawn> Near(Point center,int radius)
        {
            var (x,y)=Cell(center);
            int n=(radius+59)/60;
            for(int i=x-n;i<=x+n;i++)
                for(int j=y-n;j<=y+n;j++)
                    foreach(var p in cells[(i,j)])
                        if(p.Pos.Distance(center)<radius) yield return p;
        }

        private static bool Eligible(Snapshot s,Spawn p)=>
            !p.Elite && !p.Optional && p.Respawn>0 && p.Low>Snapshot.GrayLevel(s.Level) &&
            p.High>=p.Low && p.High<=Snapshot.ExperienceCeiling(s.Level) && types.Value.Result.TryGetValue(p.Entry,out var type) &&
            type.Xp && (type.Neutral || p.Hostile(s.GroupMask));

        private double Exposure(Snapshot s,Point view)
        {
            double risk=0;
            for(float d=25;d<s.Pos.Distance(view);d+=42)
                foreach(var p in Near(s.Pos.Toward(view,d),32))
                    if(p.Hostile(s.GroupMask)) risk+=p.Elite || p.High>s.Level?45:8;
            return risk;
        }

        private Site? Inspect(Snapshot s,Spawn p)
        {
            float distance=p.Pos.Distance(s.Pos);
            if(distance<55 || !Pilot.Inside(s.Map,p.Pos)) return null;
            var view=p.Pos.Toward(s.Pos,31);
            if(!Pilot.Inside(s.Map,view)) return null;
            int neighbors=0;
            foreach(var other in Near(p.Pos,68))
            {
                if(other==p) continue;
                if(Eligible(s,other)) neighbors++;
                if(!other.Hostile(s.GroupMask)) continue;
                if(other.Pos.Distance(view)<32 || other.Pos.Distance(p.Pos)<25 ||
                    other.Elite || other.High>s.Level) return null;
            }
            var (x,y)=Cell(p.Pos);
            string key=$"xp-area/{s.Map}/{x}/{y}/{(int)MathF.Floor(p.Pos.Z/25)}";
            var goal=new Goal(Job.Recovery,0,view,0,key,5){High=p.High};
            int xp=CampaignExperience.KillXp(s.Level,p.Low);
            // Compare a short hunting cycle. Favour a nearby cluster, but don't
            // assume every catalog spawn is alive or available.
            double share=1+.3*Math.Min(4,neighbors);
            double cost=(distance/share+95+Exposure(s,view))*CampaignExperience.KillXp(s.Level,s.Level)/xp;
            cost+=p.High>=s.Level?65+30*(p.High-s.Level):Math.Max(0,s.Level-p.High-2)*12;
            if(p.Hostile(s.GroupMask)) cost+=30;
            // Use the same spawn and quest coordinates as the field planner.
            // This affects search order only. A live pull needs fresh checks.
            cost*=QuestWeight(s,p.Entry,p.Pos);
            return new(p,goal,cost);
        }

        internal Site[] Rank(Snapshot s,Omission[] avoid)=>
            Near(s.Pos,1250).Where(p=>Eligible(s,p) && !avoid.Any(x=>x.Center.Distance(p.Pos)<x.Radius))
                .Select(p=>Inspect(s,p)).OfType<Site>().Where(p=>!avoid.Any(x=>x.Covers(s.Pos,p))).OrderBy(p=>p.Cost)
                .DistinctBy(p=>p.View.Key).Take(32).ToArray();
    }

    internal static double QuestWeight(Snapshot s,int entry,Point pos)
    {
        double factor=1;
        foreach(var w in s.Work??[])
        {
            if(w.Current>=w.Need || w.Creatures.Length==0 || s.Status(w.Quest)!=Stage.Active ||
                s.CanTurnIn(w.Quest)) continue;
            if(w.Creatures.Contains(entry)) return .36;
            if(w.Sites.Any(point=>point.Distance(pos)<=100)) factor=.6;
        }
        return factor;
    }

    private readonly List<Omission> avoid=[];
    private Task<Index>? index;
    private Task<Site[]>? pending;
    private Site[] choices=[];
    private Site? active;
    private Travel? owner;
    private int map=-1,level,groups;
    private Point origin;
    private double last=-1,refresh,started,progress,arrival=-1;
    private float remaining;
    private uint? xp;
    private bool credited;
    private int empty;

    internal void Release()
    {
        if(active!=null && owner?.ActiveKey==active.View.Key) owner.Complete();
        active=null;
        arrival=-1;
        credited=false;
    }

    internal void Reset()
    {
        Release();
        pending=null;
        choices=[];
        refresh=0;
        owner=null;
        xp=null;
    }

    private void Enter(Snapshot s)
    {
        if(map!=s.Map || s.Time<last)
        {
            Reset();
            index=null;
            avoid.Clear();
            map=s.Map;
            empty=0;
        }
        last=s.Time;
    }

    // A defensive retreat also rules out the observed contact point. A normal
    // priority change releases only this planner's own route.
    internal void Interrupt(Snapshot s)
    {
        Enter(s);
        avoid.Add(new(s.Pos,80,s.Time+180,Danger:true));
        foreach(var u in s.Units.Where(u=>u.Attacker && !u.Dead))
            avoid.Add(new(u.Pos,80,s.Time+180,Danger:true));
        if(active!=null) avoid.Add(new(active.Mob.Pos,85,s.Time+180,active.View.Key,true));
        Reset();
    }

    private void Skip(Snapshot s,bool danger)
    {
        if(active==null) return;
        if(Atlas?.Tasks.Selected?.Kind=="Experience")
            Atlas.Tasks.Finish(danger?"Район недоступен · Auto":"Район осмотрен · Auto");
        if(!credited) empty=Math.Min(5,empty+1);
        avoid.Add(new(active.Mob.Pos,danger?85:credited?48:72,s.Time+(danger?180:credited?65:120+30*empty),
            active.View.Key,danger));
        Release();
    }

    internal void AvoidGuards(Snapshot s,int quest)
    {
        Enter(s);
        Reset();
        avoid.RemoveAll(a=>a.Until<=s.Time);
        foreach(var node in s.Resources??[])
            if(!node.Cache && s.Wants(quest,node.Entry,true) && s.Units.Any(u=>Passage.GuardsPath(s,u,node.Pos)))
                avoid.Add(new(node.Pos,65,s.Time+QuestAgenda.GuardRetry,Danger:true));
    }

    private static bool Ready(Snapshot s)=>s.Level>=Snapshot.SoloHuntStart && s.GroupMask>0 && s.Work!=null && s.Vitals!=null &&
        !s.Dead && !s.Blocked && !s.Combat && !s.Casting && !s.Guarding && !s.Returning && !s.Parking &&
        s.Ui.Pane==Pane.None && s.Slots>=2 && s.Hp>=85 && s.Mana>=65 && s.Travel is not {Swimming:true} &&
        !s.Units.Any(u=>u.Attacker && !u.Dead) && Pilot.Inside(s.Map,s.Pos);

    private static bool Clear(Snapshot s,Site site)
    {
        var p=site.Mob;
        bool seen=false,available=false;
        foreach(var u in s.Units)
        {
            if(Math.Min(u.Pos.Distance(p.Pos),s.Ahead(u).Distance(p.Pos))>=30) continue;
            // Hostiles enter observations before the short-range ownership
            // check. An unknown tag at 60 yd is not an occupied target.
            if(u.Entry==p.Entry && !u.Experience && !u.Free && !u.Dead && !u.Elite &&
                u.Level<=Snapshot.ExperienceCeiling(s.Level) && u.Pos.Distance(s.Pos)>=40) continue;
            if(u.Entry==p.Entry)
            {
                seen=true;
                available|=!u.Dead && u.Free && !u.Elite && (u.Experience || s.Objective(u)) &&
                    u.Level>Snapshot.GrayLevel(s.Level) && u.Level<=Snapshot.ExperienceCeiling(s.Level);
            }
            if(!u.Dead && u.Hostile && (u.Entry!=p.Entry || u.Elite || u.Level>Snapshot.ExperienceCeiling(s.Level) || !u.Free)) return false;
        }
        if(seen && !available) return false;
        return QuestApproach.Assess(s,site.View.Target).Reason==null;
    }

    private static ActionPlan Hold(Snapshot s,string reason)=>new(s.Moving?Op.Halt:Op.Wait,reason);

    private bool Refresh(Snapshot s)
    {
        if(pending==null && s.Time>=refresh)
        {
            var data=index??=Task.Run(()=>Index.Load(s.Map));
            var skipped=avoid.ToArray();
            pending=Task.Run(async ()=>(await data.ConfigureAwait(false)).Rank(s,skipped));
            started=s.Time;
            origin=s.Pos;
        }
        if(pending==null) return true;
        if((!offline || Background) && !pending.IsCompleted) return false;
        try { choices=pending.GetAwaiter().GetResult(); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or
            JsonException or FormatException or OverflowException or KeyNotFoundException)
        {
            Console.Error.WriteLine("Experience index unavailable: "+e.Message);
            choices=[];
        }
        pending=null;
        refresh=s.Time+(choices.Length==0?8:3);
        if(s.Pos.Distance(origin)>55) {choices=[];refresh=0;}
        return true;
    }

    private List<(Site site,double cost)> Valid(Snapshot s,Travel travel,CombatExperience memory)
    {
        var valid=new List<(Site site,double cost)>();
        foreach(var item in choices)
        {
            if(!travel.Allowed(item.View.Key,s.Time) || s.Pos.Distance(item.Mob.Pos)<52 ||
                avoid.Any(a=>a.Covers(s.Pos,item)) || !Clear(s,item)) continue;
            double caution=memory.Caution(s,item.Mob.Pos,item.Mob.Entry);
            if(caution<40) valid.Add((item,item.Cost+caution));
        }
        return valid;
    }
    private static AtlasStop Option(Snapshot s,Site item,double cost)=>
        new("Experience",0,item.View.Target,0,cost-s.Pos.Distance(item.View.Target));

    private double nextPreview;
    internal void Preview(Snapshot s,Travel travel,CombatExperience memory)
    {
        if(Atlas==null || !s.CarefulHunt || !Ready(s) || s.Time<nextPreview) return;
        Enter(s);
        if(level!=s.Level || groups!=s.GroupMask || owner!=travel) Reset();
        owner=travel;level=s.Level;groups=s.GroupMask;
        if(!Refresh(s)){nextPreview=s.Time+.3;return;}
        nextPreview=s.Time+3;
        var candidates=Valid(s,travel,memory).Select(v=>(Option(s,v.site,v.cost),v.cost+Atlas.Cost(v.site.View.Target)));
        Atlas.Tasks.Offer(s,candidates,true);
    }
    internal bool Select(Snapshot s,AtlasStop task,Travel travel,CombatExperience memory)
    {
        if(!Ready(s) || !s.CarefulHunt || owner!=travel || s.Level!=level || groups!=s.GroupMask || s.Map!=map) return false;
        var valid=Valid(s,travel,memory);
        var item=valid.FirstOrDefault(v=>Option(s,v.site,v.cost).Key==task.Key).site;
        if(item==null) return false;
        Release();
        active=item;progress=s.Time;xp=s.Xp;remaining=s.Pos.Distance(active.View.Target);
        return true;
    }
    internal bool HasSite=>active!=null;
    private Site? Pick(Snapshot s,Travel travel,CombatExperience memory)
    {
        var valid=Valid(s,travel,memory);
        if(valid.Count==0) return null;
        if(Atlas==null) return valid.MinBy(x=>x.cost).site;
        var sites=valid.OrderBy(x=>x.cost).Take(12).Select(x=>Option(s,x.site,x.cost)).ToArray();
        Atlas.PlanHunt(s,sites);
        return valid.First(x=>x.site.View.Target==Atlas.Route[0].At).site;
    }

    private ActionPlan? Inspect(Snapshot s,Travel travel)
    {
        if(active==null) return null;
        if(s.Xp>xp && s.Pos.Distance(active.Mob.Pos)<85)
        {
            credited=true;
            empty=0;
            progress=s.Time;
            arrival=-1;
        }
        if(!travel.Allowed(active.View.Key,s.Time) || !Clear(s,active))
        {
            Skip(s,true);
            return null;
        }
        float distance=s.Pos.Distance(active.View.Target);
        if(distance<=8 || s.Pos.Distance(active.Mob.Pos)<36)
        {
            if(arrival<0) arrival=s.Time;
            if(s.Time-arrival<1.5) return Hold(s,"осматриваю район охоты");
            Skip(s,false);
            return null;
        }
        float left=travel.ActiveKey==active.View.Key?travel.Remaining??distance:distance;
        if(left<remaining-3) {remaining=left;progress=s.Time;}
        if(s.Time-progress>35) Skip(s,false);
        return null;
    }

    internal ActionPlan? Seek(Snapshot s,Travel travel,CombatExperience memory)
    {
        Enter(s);
        if(level!=s.Level || groups!=s.GroupMask || owner!=travel) Reset();
        level=s.Level;
        groups=s.GroupMask;
        owner=travel;
        if(!Ready(s)) {Reset();return null;}
        avoid.RemoveAll(a=>a.Until<=s.Time);
        var observation=Inspect(s,travel);
        xp=s.Xp;
        if(observation!=null) return observation;
        if(active==null)
        {
            if(!Refresh(s)) return s.Time-started<2?Hold(s,"сверяю доступные районы охоты"):null;
            active=Pick(s,travel,memory);
            if(active==null) return null;
            progress=s.Time;
            remaining=s.Pos.Distance(active.View.Target);
        }
        var plan=travel.Go(s,[active.View]);
        if(!travel.Allowed(active.View.Key,s.Time) || plan.Op==Op.Stop)
        {
            Skip(s,true);
            return Hold(s,"проверяю другой район охоты");
        }
        return plan.Op==Op.Walk?plan with {Reason="к месту осмотра района охоты за опытом"}:plan;
    }
}

internal static partial class WorldCompiler
{
    internal static Dictionary<int,(bool Xp,bool Neutral)> ExperienceTypes()
    {
        var wildlife=Rows("factiontemplate_dbc").Where(r=>r.Int("Faction")==7).Select(r=>r.Int("ID")).ToHashSet();
        return Rows("creature_template").ToDictionary(r=>r.Int("entry"),r=>
        {
            int kind=r.Int("type");
            bool xp=r.Int("rank")==0 && r.Float("ExperienceModifier")>0 && kind is not (8 or 10 or 11 or 12 or 13)
                && r.Get("npcflag")=="0" && (uint.Parse(r.Get("flags_extra"))&0xc0)==0
                && (uint.Parse(r.Get("unit_flags"))&0x02000302)==0;
            return (xp,kind==1 && wildlife.Contains(r.Int("faction")));
        });
    }
}
