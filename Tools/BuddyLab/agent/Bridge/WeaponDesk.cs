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
    public void Begin()=>trainers.Clear();
    public void See(WoWUnit u)
    {
        if(sites.Any(x=>x.Entry==u.Entry)) trainers.Add(u);
    }

    private const string Offers="""
        if not ClassTrainerFrame or not ClassTrainerFrame:IsVisible() or UnitAffectingCombat('player') then return '' end
        local function offer(spell)
            local expected=GetSpellInfo(spell)
            local slot,price
            if not expected then return end
            for i=1,GetNumTrainerServices() do
                local name,rank,status=GetTrainerServiceInfo(i)
                if status=='available' and name==expected then
                    if slot then return end
                    slot,price=i,GetTrainerServiceCost(i)
                end
            end
            return slot,price
        end

        """;

    public LocalFrame? Observe(LocalPlayer me,Pane pane,int coins)
    {
        var available=sites.Where(x=>x.Map==(int)me.MapId &&
            (x.Zone==(int)me.ZoneId || x.Area==(int)me.ZoneId || x.City==(int)me.ZoneId)).ToArray();
        if(available.Length==0) {owner=0;return null;}
        var skills=me.GetAllSkills().Select(k=>k.SkillLineId).ToArray();
        List<LocalNpc> seen=[];
        ulong menu=0;
        foreach(var u in trainers)
        {
            if(available.FirstOrDefault(x=>x.Entry==u.Entry) is not { } site) continue;
            List<LocalCourse> lessons=[];
            if(u.Guid==owner && u.WithinInteractRange && pane==Pane.Trainer && !me.Combat)
            {
                menu=owner;
                foreach(var course in site.Lessons)
                {
                    string query=Offers+$"local i,p=offer({course.Spell}) if i and p then return tostring(p) end return ''";
                    if(int.TryParse(Lua.GetReturnVal<string>(query,0),out int price) && price>=0 && price<=course.Cost)
                        lessons.Add(course with {Cost=price});
                }
            }
            seen.Add(new(u.Guid,site.Entry,Observation.At(u.Location),u.WithinInteractRange,0,lessons.ToArray()));
        }
        return new(available[0].City,coins,10000,[],skills,seen.ToArray(),menu);
    }

    public string Execute(ActionPlan a,Snapshot s,LocalPlayer me)
    {
        if(me.Combat || !FieldSafety.Allowed(s,a) || s.Local is not { } state ||
            ObjectManager.GetObjectByGuid<WoWUnit>(a.Id) is not {IsValid:true,Dead:false,IsFriendly:true,IsTrainer:true,
                WithinInteractRange:true} unit || !state.Npcs.Any(n=>n.Id==a.Id && n.Entry==unit.Entry))
            return "master-changed";
        if(a.Op==Op.VisitMaster && s.Ui.Pane==Pane.None)
        {
            owner=a.Id;
            selected=false;
            unit.Interact();
            return nameof(Op.VisitMaster);
        }
        if(owner!=a.Id) return "master-changed";
        if(a.Op==Op.VisitMaster && !selected && s.Ui.Pane==Pane.Gossip)
        {
            selected=true;
            const string choose="local t={GetGossipOptions()} for i=2,#t,2 do if t[i]=='trainer' then SelectGossipOption(i/2) return 1 end end return 0";
            return Lua.GetReturnVal<int>(choose,0)==1?nameof(Op.VisitMaster):"master-changed";
        }
        if(a.Op==Op.LeaveMaster)
        {
            Lua.DoString("CloseTrainer()");
            owner=0;
            return nameof(Op.LeaveMaster);
        }
        if(a.Op!=Op.StudySkill || a.Course is not { } c || me.GetAllSkills().Any(x=>x.SkillLineId==c.Skill) ||
            !sites.Any(t=>t.Entry==unit.Entry && t.Lessons.Any(l=>l.Spell==c.Spell && l.Skill==c.Skill && l.Cost>=c.Cost)))
            return "lesson-changed";
        string buy=Offers+$$"""
            local i,p=offer({{c.Spell}})
            if not i or p~={{c.Cost}} or GetMoney()<p+{{state.Reserve}} then return '' end
            BuyTrainerService(i)
            return 'sent'
            """;
        return Lua.GetReturnVal<string>(buy,0)=="sent"?nameof(Op.StudySkill):"lesson-changed";
    }
}
