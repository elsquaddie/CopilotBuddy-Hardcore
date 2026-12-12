using System.IO;
using System.Text.Json;
using Styx;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

// Read only the character's own cooking book. Keep ownership of the window
// separate from visibility, so a manually opened profession window is untouched.
internal sealed class Cooking
{
    internal static T Data<T>(string name) where T:new()
    {
        string path=Path.GetFullPath("../../datasets/world-index/"+name+".json",AppContext.BaseDirectory);
        return File.Exists(path)?JsonSerializer.Deserialize<T>(File.ReadAllBytes(path))??new():new();
    }
    private static readonly Lazy<HashSet<int>> fires=new(()=>Data<HashSet<int>>("fires"));
    private static readonly Lazy<Dictionary<int,int>> foods=new(()=>Data<Dictionary<int,int>>("food"));
    private readonly Dictionary<int,bool> bonus=[];
    private bool opened;
    private double next;
    private KitchenState? cached;
    private bool Bonus(int item)
    {
        if(!bonus.TryGetValue(item,out var value))
            bonus[item]=value=foods.Value.TryGetValue(item,out var spell) && Meals.Bonus(spell);
        return value;
    }
    private const string Functions="""
        local function fed()
            for i=1,40 do
                local n=UnitBuff('player',i)
                if not n then break end
                if n==GetSpellInfo(19705) or n==GetSpellInfo(19706) or n==GetSpellInfo(18191) then return true end
            end
            return false
        end
        local function cooking()
            return TradeSkillFrame and TradeSkillFrame:IsVisible() and
                not (IsTradeSkillLinked and IsTradeSkillLinked()) and GetTradeSkillLine()==GetSpellInfo(2550)
        end
        local function item(link)
            return tonumber(string.match(link or '','item:(%d+)')) or 0
        end

        """;
    private const string Query=Functions+"""
        local info={fed() and 1 or 0,cooking() and 1 or 0}
        if cooking() then
            local _,rank=GetTradeSkillLine()
            table.insert(info,rank or 0)
            for i=1,GetNumTradeSkills() do
                local name,kind,count=GetTradeSkillInfo(i)
                if name and kind~='header' and kind~='subheader' then
                    local id=item(GetTradeSkillItemLink(i))
                    local row={i,id,count or 0,GetItemCount(id),kind=='trivial' and 0 or 1}
                    for j=1,GetTradeSkillNumReagents(i) do
                        table.insert(row,item(GetTradeSkillReagentItemLink(i,j)))
                    end
                    table.insert(info,table.concat(row,','))
                end
            end
        end
        return table.concat(info,'|')
        """;

    public KitchenState? Read(LocalPlayer me,double now)
    {
        if(now<next) return cached;
        next=now+(opened?.32:1.2);
        var raw=Lua.GetReturnVal<string>(Query,0)?.Split('|');
        if(raw==null || raw.Length<2) return cached=null;
        var recipes=new List<Dish>();
        foreach(var row in raw.Skip(3))
        {
            int[] v=row.Split(',').Select(x=>int.TryParse(x,out int n)?n:0).ToArray();
            if(v.Length>=6 && foods.Value.ContainsKey(v[1])) recipes.Add(new(v[0],v[1],v[2],v[3],Bonus(v[1]),v[4]>0,v[5..]));
        }
        var food=me.BagItems.Where(i=>i.IsValid && i.ItemInfo.RequiredLevel<=me.Level &&
                i.ItemInfo.BeginQuestId==0 && i.ItemInfo.Bond!=WoWItemBondType.Quest && Bonus((int)i.Entry))
            .GroupBy(i=>(int)i.Entry).Select(g=>new {Item=g.Key,Count=g.Sum(i=>(int)i.StackCount),Level=g.First().ItemInfo.RequiredLevel})
            .OrderByDescending(i=>i.Count>1).ThenByDescending(i=>i.Level).ThenBy(i=>i.Item).FirstOrDefault();
        var heat=ObjectManager.GetObjectsOfType<WoWGameObject>(true,false)
            .Where(o=>o.IsValid && o.Distance<=70 && fires.Value.Contains((int)o.Entry))
            .Select(o=>Observation.At(o.Location)).OrderBy(p=>p.Distance(Observation.At(me.Location))).ToArray();
        return cached=new(raw[1]=="1",opened,raw[0]=="1",raw.Length>2 && int.TryParse(raw[2],out int skill)?skill:0,
            food?.Item??0,food?.Count??0,heat,recipes.ToArray());
    }

    private static bool SafeIngredient(LocalPlayer me,Snapshot s,int entry)=>entry>0 &&
        !s.Work!.Any(t=>t.Item==entry) && me.BagItems.Any(i=>i.IsValid && i.Entry==entry &&
            i.ItemInfo is {ItemClass:WoWItemClass.TradeGoods,BeginQuestId:0} item &&
            item.Bond!=WoWItemBondType.Quest && i.Quality<=WoWItemQuality.Common);

    public bool Execute(ActionPlan a,Snapshot s,LocalPlayer me)
    {
        if(s.Camp?.Kitchen is not { } k || s.Work==null || s.Returning || s.Guarding) return false;
        const string prelude=Functions+"""
            if UnitAffectingCombat('player') or CursorHasItem() or GetUnitSpeed('player')>0 then return 0 end

            """;
        string code;
        if(a.Op==Op.OpenKitchen && !k.Open && !opened)
            code=prelude+"""
                if TradeSkillFrame and TradeSkillFrame:IsVisible() then return 0 end
                local name=GetSpellInfo(2550)
                if not name then return 0 end
                CastSpellByName(name)
                return 1
                """;
        else if(a.Op==Op.CloseKitchen && opened && k.Open)
            code=prelude+"if not cooking() then return 0 end CloseTradeSkill() return 1";
        else if(a.Op==Op.Cook && opened && k.Open && k.Fires.Any(p=>p.Distance(s.Pos)<=8) &&
            k.Dishes.FirstOrDefault(d=>d.Item==a.Item && d.Available>0 && (d.Bonus || d.Trains)) is { } dish &&
            dish.Materials.Length>0 && dish.Materials.All(id=>SafeIngredient(me,s,id)) && (s.Slots>=1 || dish.Owned>0))
        {
            code=prelude+$$"""
                if not cooking() then return 0 end
                local i={{dish.Index}}
                local name,kind,count=GetTradeSkillInfo(i)
                if not name or not count or count<1 or item(GetTradeSkillItemLink(i))~={{a.Item}}
                    or GetItemCount({{a.Item}})~={{dish.Owned}} then return 0 end
                local ingredients={ {{string.Join(",",dish.Materials)}} }
                if GetTradeSkillNumReagents(i)~=#ingredients then return 0 end
                for j,id in ipairs(ingredients) do
                    if item(GetTradeSkillReagentItemLink(i,j))~=id then return 0 end
                end
                DoTradeSkill(i,1)
                return 1
                """;
        }
        else if(a.Op==Op.EatBuff && s.SpareMeal && k.Food==a.Item && a.Item>0 && Bonus(a.Item) &&
            s.Bag is {Eating:false,Drinking:false})
            code=prelude+$"if fed() or GetItemCount({a.Item})<2 then return 0 end UseItemByName({a.Item}) return 1";
        else return false;
        if(Lua.GetReturnVal<int>(code,0)!=1) return false;
        if(a.Op==Op.OpenKitchen) opened=true;
        if(a.Op==Op.CloseKitchen) opened=false;
        next=0;
        return true;
    }
}
