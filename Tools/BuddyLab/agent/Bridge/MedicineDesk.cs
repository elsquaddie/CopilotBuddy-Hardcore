using Styx.WoWInternals;

// Read stock on the existing full poll. Combat polls touch only the selected
// potion and its cooldown, without enumerating bags or profession windows.
internal sealed class MedicineDesk
{
    internal MedicalStock? Stock {get;private set;}
    private bool opened;
    private double next;
    private static string Ids(IEnumerable<int> ids)=>string.Join(",",ids);
    private static readonly string ClothList=Ids(MedicalStock.Grades.Select(t=>t.Cloth));
    private static readonly string Products=Ids(MedicalStock.Grades.SelectMany(t=>new[]{t.Heavy,t.Light}));
    private const string Helpers="""
        local function readyItem(id)
            local start,duration,enabled=GetItemCooldown(id)
            return enabled==1 and start and duration and (start==0 or start+duration<=GetTime())
        end
        local function treated()
            for i=1,40 do
                local name,_,_,_,_,_,_,_,_,_,id=UnitDebuff('player',i)
                if not name then break end
                if id==11196 or name==GetSpellInfo(11196) then return true end
            end
            return false
        end
        local function book()
            return TradeSkillFrame and TradeSkillFrame:IsVisible() and
                not (IsTradeSkillLinked and IsTradeSkillLinked()) and GetTradeSkillLine()==GetSpellInfo(3273)
        end
        local function item(link)
            return tonumber(string.match(link or '','item:(%d+)')) or 0
        end
        """;
    internal static readonly string Scan=Helpers+"\n"+$$"""
        local function first(ids,usable)
            for _,id in ipairs(ids) do
                local n=GetItemCount(id)
                if n>0 and (not usable or IsUsableItem(id) and readyItem(id)) then return id,n end
            end
            return 0,0
        end
        local p,pn=first({ {{Ids(MedicalStock.PotionsByGrade)}} },true)
        local b,bn=first({ {{Products}} },true)
        local c,cn=first({ {{ClothList}} },false)
        local product,owned,rank,row,required=0,0,0,0,0
        local open=book()
        if open then
            local _,skill=GetTradeSkillLine()
            rank=skill or 0
            for i=1,GetNumTradeSkills() do
                local _,kind,n=GetTradeSkillInfo(i)
                if kind~='header' and kind~='trivial' and n and n>0 and GetTradeSkillNumReagents(i)==1 then
                    local id=item(GetTradeSkillItemLink(i))
                    local mat=item(GetTradeSkillReagentItemLink(i,1))
                    local _,_,qty=GetTradeSkillReagentInfo(i,1)
                    if id>0 and mat>0 and qty and GetItemCount(id)<20 then
                        product,owned,row,required,c,cn=id,GetItemCount(id),i,qty,mat,GetItemCount(mat)
                        break
                    end
                end
            end
        end
        return table.concat({p,pn,b,bn,c,cn,product,owned,rank,row,required,open and 1 or 0,
            treated() and 1 or 0,UnitChannelInfo('player') and 1 or 0},',')
        """;
    internal void Read(string? payload)
    {
        var data=payload?.Split(',');
        if(data is not {Length:14}) {Stock=null;return;}
        int[] n=new int[data.Length];
        for(int i=0;i<n.Length;i++)
            if(!int.TryParse(data[i],out n[i]) || n[i]<0) {Stock=null;return;}
        opened&=n[11]==1;
        Stock=new(n[0],n[1],n[2],n[3],n[4],n[5],n[6],n[9]>0,n[7],n[8],n[13]!=0,
            n[0]>0,n[12]!=0,opened,n[10],n[9]);
    }

    internal string CombatPoll(string query)=>Stock is {Potion:>0} m
        ?query.Replace("#potion#",m.Potion.ToString(System.Globalization.CultureInfo.InvariantCulture))
        :query.Replace("#potion#","0");
    internal void ReadPotion(string data)
    {
        if(Stock is not {Potion:>0} m) return;
        if(!int.TryParse(data,out var count) || count==int.MinValue) {Stock=m with {PotionReady=false};return;}
        Stock=m with {PotionReady=count>0,Potions=Math.Abs(count)};
    }

    internal string Execute(Snapshot s,ActionPlan a,System.Action authorize)
    {
        if(!FieldSafety.Allowed(s,a) || s.Medicine is not {} m || s.Time<next) return "held";
        int id=a.Item;
        string? body=a.Op switch
        {
            Op.OpenAid=>"""
                if TradeSkillFrame and TradeSkillFrame:IsVisible() then return 0 end
                local name=GetSpellInfo(3273)
                if not name then return 0 end
                CastSpellByName(name)
                return 1
                """,
            Op.CloseAid when opened=>"if not book() then return 0 end CloseTradeSkill() return 1",
            Op.MakeBandage when opened && m.Row>0=>$$"""
                if not book() then return 0 end
                local i={{m.Row}}
                local name,kind,count=GetTradeSkillInfo(i)
                if not name or kind=='trivial' or not count or count<1 or
                    item(GetTradeSkillItemLink(i))~={{id}} or GetItemCount({{id}})~={{m.Owned}} or
                    GetTradeSkillNumReagents(i)~=1 or item(GetTradeSkillReagentItemLink(i,1))~={{m.Cloth}} then return 0 end
                local _,_,qty=GetTradeSkillReagentInfo(i,1)
                if qty~={{m.Required}} or GetItemCount({{m.Cloth}})<qty then return 0 end
                DoTradeSkill(i,1)
                return 1
                """,
            Op.Potion or Op.Bandage=>$$"""
                if GetItemCount({{id}})<1 or not IsUsableItem({{id}}) or not readyItem({{id}}) or
                    SpellIsTargeting() or UnitChannelInfo('player') then return 0 end
                if {{(a.Op==Op.Bandage?"true":"false")}} and (treated() or UnitAffectingCombat('player')) then return 0 end
                UseItemByName({{id}},'player')
                return 1
                """,
            _=>null
        };
        if(body==null) return "held";
        authorize();
        next=s.Time+.45;
        if(Lua.GetReturnVal<int>(Helpers+"\n"+body,0)!=1) return "medicine-changed";
        if(a.Op==Op.OpenAid) opened=true;
        if(a.Op==Op.CloseAid) opened=false;
        return a.Op.ToString();
    }
}
