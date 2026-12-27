using System.IO;
using System.Text.Json;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

// Only weapon lessons in the service catalogue, with one matching live offer.
internal sealed class WeaponDesk
{
    private sealed record Site(int Entry,int Map,int Zone,int Area,int City,LocalCourse[] Lessons);
    private sealed record Catalog(Site[] Services);
    private static readonly Site[] sites=JsonSerializer.Deserialize<Catalog>(File.ReadAllBytes(
        Path.GetFullPath("../../datasets/world-index/local-services.json",AppContext.BaseDirectory)))!
        .Services.Where(s=>s.Lessons.Length>0).ToArray();
    private readonly List<WoWUnit> trainers=[];
    private ulong owner;
    private bool selected;
    private readonly TrainerDesk desk=new();
    internal void MenuChanged()=>desk.MenuChanged();
    public void Begin()=>trainers.Clear();
    public void See(WoWUnit u)
    {
        if(sites.Any(x=>x.Entry==u.Entry)) trainers.Add(u);
    }

    public LocalFrame? Observe(LocalPlayer me,Pane pane,int coins)
    {
        var available=sites.Where(x=>x.Map==(int)me.MapId &&
            (x.Zone==(int)me.ZoneId || x.Area==(int)me.ZoneId || x.City==(int)me.ZoneId)).ToArray();
        if(available.Length==0) {desk.Clear();owner=0;return null;}
        var skills=me.GetAllSkills().Where(k=>k.IsValid).Select(k=>k.SkillLineId).ToArray();
        List<LocalNpc> seen=[];
        ulong menu=0;
        foreach(var u in trainers)
        {
            if(available.FirstOrDefault(x=>x.Entry==u.Entry) is not { } site) continue;
            LocalCourse[] lessons=[];
            if(u.Guid==owner && u.WithinInteractRange && pane==Pane.Trainer && !me.Combat &&
                !me.IsActuallyInCombat && skills.Length>0)
            {
                lessons=desk.Courses(owner,site.Entry,site.Lessons);
                if(desk.Menu!=null) menu=owner;
            }
            seen.Add(new(u.Guid,site.Entry,Observation.At(u.Location),u.WithinInteractRange,0,lessons));
        }
        if(menu==0) desk.Clear();
        return new(available[0].City,coins,10000,[],skills,seen.ToArray(),menu){Trainer=desk.Menu};
    }

    public string Execute(ActionPlan a,Snapshot s,LocalPlayer me,System.Action authorize)
    {
        if(me.Combat || !FieldSafety.Allowed(s,a) || s.Local is not { } state ||
            ObjectManager.GetObjectByGuid<WoWUnit>(a.Id) is not {IsValid:true,Dead:false,IsFriendly:true,IsTrainer:true,
                WithinInteractRange:true} unit || !state.Npcs.Any(n=>n.Id==a.Id && n.Entry==unit.Entry))
            return "master-changed";
        if(a.Op==Op.VisitMaster && s.Ui.Pane==Pane.None)
        {
            authorize();
            desk.Clear();
            owner=a.Id;
            selected=false;
            unit.Interact();
            return nameof(Op.VisitMaster);
        }
        if(owner!=a.Id) return "master-changed";
        if(a.Op==Op.VisitMaster && !selected && s.Ui.Pane==Pane.Gossip)
        {
            authorize();
            selected=true;
            const string choose="local t={GetGossipOptions()} for i=2,#t,2 do if t[i]=='trainer' then SelectGossipOption(i/2) return 1 end end return 0";
            return Lua.GetReturnVal<int>(choose,0)==1?nameof(Op.VisitMaster):"master-changed";
        }
        if(a.Op==Op.LeaveMaster)
        {
            authorize();
            Lua.DoString("CloseTrainer()");
            desk.Clear();
            owner=0;
            return nameof(Op.LeaveMaster);
        }
        var current=me.GetAllSkills().Where(k=>k.IsValid).ToArray();
        if(a.Op!=Op.StudySkill || a.Course is not { } c || current.Length==0 || me.IsActuallyInCombat ||
            me.Level<c.Level || current.Any(x=>x.SkillLineId==c.Skill) ||
            !sites.Any(t=>t.Entry==unit.Entry && t.Lessons.Any(l=>l.Spell==c.Spell && l.Skill==c.Skill &&
                l.Level==c.Level && l.Cost>=c.Cost)))
            return "lesson-changed";
        return desk.Buy(c.Menu,c.Index,c.Cost,state.Coins,state.Reserve,authorize)?nameof(Op.StudySkill):"lesson-changed";
    }
}
