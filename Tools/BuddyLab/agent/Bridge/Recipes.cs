using System.Globalization;
using System.IO;
using Styx;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

// Database rows are travel hints. The client is authoritative for the item,
// required profession, purchase conditions, learned spell, stock and actual price.
internal sealed class Recipes
{
    private sealed record Pattern(int Item,int Spell,int Skill,int Rank,int Level,int Price);
    private sealed record Listing(int Vendor,Point Position,Pattern Pattern);
    private static readonly Task<Listing[]> market=Task.Run(Load);
    private double next,openedAt;
    private int opened,closeSpell;
    internal bool CloseInspected(double time,System.Action authorize)
    {
        if(closeSpell==0) return false;
        if(time-openedAt is <0 or >=5){ closeSpell=0;return false; }
        authorize();
        Lua.DoString($"if TradeSkillFrame:IsVisible() and GetTradeSkillLine()==GetSpellInfo({closeSpell}) then CloseTradeSkill() end");
        closeSpell=0;
        return true;
    }
    private readonly HashSet<int> learned=[];
    private readonly HashSet<int> checkedSpells=[];
    public bool Inspect(Snapshot s,Recipe book,System.Action authorize)
    {
        if(s.Ui.Pane!=Pane.None || s.Camp?.Recipes?.Contains(book)!=true ||
            !Secondary.Trades.TryGetValue(book.Skill,out var profession)) return false;
        if(opened!=0 && s.Time-openedAt<2) return false;
        string code=$"""
            if UnitAffectingCombat('player') or CursorHasItem() then return 0 end
            if TradeSkillFrame and TradeSkillFrame:IsVisible() then return 2 end
            local name=GetSpellInfo({profession.spell})
            if not name then return 0 end
            CastSpellByName(name)
            return 1
            """;
        authorize();
        int mode=Lua.GetReturnVal<int>(code,0);
        if(mode==0) return false;
        opened=mode==1?book.Skill:0;
        closeSpell=0;
        openedAt=s.Time;
        Refresh();
        return true;
    }

    private void ReadBook(int skill,int[] spells,double time)
    {
        if(!Secondary.Trades.TryGetValue(skill,out var profession)) return;
        // Profession recipes are not necessarily in LocalPlayer.KnownSpells.
        string code=$$"""
            if not TradeSkillFrame or not TradeSkillFrame:IsVisible() or (IsTradeSkillLinked and IsTradeSkillLinked())
                or GetTradeSkillLine()~=GetSpellInfo({{profession.spell}}) or GetNumTradeSkills()<1 then return '' end
            local targets={ {{string.Join(",",spells)}} }
            local result={}
            for i=1,GetNumTradeSkills() do
                local name,kind=GetTradeSkillInfo(i)
                if name and kind~='header' then
                    local link=GetTradeSkillRecipeLink and GetTradeSkillRecipeLink(i) or ''
                    local id=tonumber(string.match(link or '','enchant:(%d+)'))
                    for _,target in ipairs(targets) do
                        if id==target or name==GetSpellInfo(target) then table.insert(result,target) end
                    end
                end
            end
            return 'ok,'..table.concat(result,',')
            """;
        var value=Lua.GetReturnVal<string>(code,0)??"";
        if(!value.StartsWith("ok,")) return;
        foreach(string part in value.Split(',').Skip(1)) if(int.TryParse(part,out var spell)) learned.Add(spell);
        if(opened==skill && time-openedAt<5 && time-openedAt>=.4)
        {
            // Observation cannot issue UI commands. Wait for an eligible idle dispatch.
            closeSpell=profession.spell;
            opened=0;
        }
        if(opened!=skill) checkedSpells.UnionWith(spells);
    }
    private Recipe[]? current;
    public int[] Ingredients {get;private set;}=[];
    public Dictionary<int,int> Stock {get;private set;}=[];
    public void Refresh()=>next=0;

    private static Listing[] Load()
    {
        string db=Path.GetFullPath("../../repositories/game-cores/azerothcore--azerothcore-wotlk/data/sql/base/db_world",
            AppContext.BaseDirectory);
        IEnumerable<string> Rows(string table)
        {
            var file=Path.Combine(db,table+".sql");
            if(!File.Exists(file)) yield break;
            foreach(string line in File.ReadLines(file)) if(line.StartsWith('(')) yield return line[1..];
        }
        static int Int(string s)=>int.TryParse(s,out var n)?n:-1;
        Dictionary<int,Pattern> rules=[];
        foreach(string line in Rows("item_template"))
        {
            int comma=line.IndexOf(',');
            if(comma<0 || !line.AsSpan(comma+1).StartsWith("9,")) continue;
            // The sole text column before the spell array is the localized item name.
            // Skip it as a quoted SQL field, including escaped apostrophes and commas.
            int i=line.IndexOf('\'');
            if(i<0) continue;
            for(i++;i<line.Length;i++)
            {
                if(line[i]=='\\') i++;
                else if(line[i]=='\'') break;
            }
            if(i+2>=line.Length) continue;
            var v=line[(i+2)..].Split(',',71);
            int item=Int(line[..comma]);
            if(v.Length<69 || item<=0 || Int(v[4])!=1 || Int(v[5])<=0 || Int(v[12])<=0 ||
                Int(v[13])<0 || Int(v[11])<0 || Int(v[60])!=483 || Int(v[67])<=0 || Int(v[68])!=6) continue;
            rules[item]=new(item,Int(v[67]),Int(v[12]),Int(v[13]),Int(v[11]),Int(v[5]));
        }
        var sellers=Rows("npc_vendor").Select(l=>l.Split(',',7)).Where(r=>r.Length==7 && r[5]=="0" &&
            rules.ContainsKey(Int(r[2]))).ToLookup(r=>Int(r[0]),r=>rules[Int(r[2])]);
        List<Listing> entries=[];
        foreach(var line in Rows("creature"))
        {
            var r=line.Split(',',14);
            if(r.Length<14 || r[4]!="1" || !sellers.Contains(Int(r[1]))) continue;
            Point pos=new(float.Parse(r[10],CultureInfo.InvariantCulture),float.Parse(r[11],CultureInfo.InvariantCulture),
                float.Parse(r[12],CultureInfo.InvariantCulture));
            foreach(var rule in sellers[Int(r[1])]) entries.Add(new(Int(r[1]),pos,rule));
        }
        return entries.Distinct().ToArray();
    }

    // IsSpellKnown is rechecked inside the same transaction as BuyMerchantItem.
    // Do not buy limited-currency or multi-item bundles, or duplicate a book.
    private const string Check="""
        local function offer(i,id,spell)
            local link=GetMerchantItemLink(i)
            if not link or tonumber(link:match('item:(%d+)'))~=id or GetItemCount(id,true)>0 or
               not IsSpellKnown or IsSpellKnown(spell) then return end
            local name,_,cost,qty,left,usable,extended=GetMerchantItemInfo(i)
            if name and cost and cost>0 and qty==1 and usable and not extended and left and left~=0 then return cost end
        end

        """;

    public Recipe[]? Observe(LocalPlayer me,Shop[] shops,Pane pane,ulong owner,double time)
    {
        if(me.Combat) return current;
        if(time<next && pane!=Pane.Merchant) return current;
        next=time+(opened==0?1.25:.2);
        var items=me.BagItems.Where(x=>x.IsValid).ToArray();
        Stock=items.Where(i=>i.ItemInfo is {BeginQuestId:0} info && info.Bond!=WoWItemBondType.Quest &&
            (info.ItemClass==WoWItemClass.TradeGoods || FieldKitchenSafety.Staple((int)i.Entry)))
            .GroupBy(i=>(int)i.Entry).ToDictionary(g=>g.Key,g=>g.Sum(i=>(int)i.StackCount));
        Ingredients=Stock.Keys.ToArray();
        if(!market.IsCompletedSuccessfully) return current;
        var pos=Observation.At(me.Location);
        var available=market.Result.Where(l=>l.Position.Flat(pos)<245 && l.Pattern.Level<=me.Level).ToArray();
        if(available.Length==0) return current=[];
        var skills=me.GetAllSkills().Where(k=>k.IsValid).ToLookup(k=>k.SkillLineId,k=>k.CurrentValue);
        var known=me.KnownSpells.Select(k=>k.Id).ToHashSet();
        if(pane==Pane.None && (!me.IsMoving || opened!=0) && !me.IsCasting)
        {
            foreach(var group in available.GroupBy(e=>e.Pattern.Skill))
            {
                var spells=group.Select(e=>e.Pattern.Spell).Distinct().ToArray();
                if(opened==group.Key || spells.Any(id=>!checkedSpells.Contains(id))) ReadBook(group.Key,spells,time);
            }
        }
        var live=shops.FirstOrDefault(x=>x.Vendor && x.Id==owner && x.Reach);
        List<Recipe> rows=[];
        foreach(var entry in available)
        {
            var p=entry.Pattern;
            int rank=skills[p.Skill].DefaultIfEmpty().Max();
            if(rank<Math.Max(1,p.Rank)) continue;
            bool owns=items.Any(i=>i.Entry==p.Item);
            bool learned=this.learned.Contains(p.Spell) || known.Contains(p.Spell);
            int slot=0,price=p.Price;
            if(!owns && !learned && pane==Pane.Merchant && live?.Entry==entry.Vendor)
            {
                var code=Check+$"""
                    for i=1,GetMerchantNumItems() do
                        local cost=offer(i,{p.Item},{p.Spell})
                        if cost then return i..','..cost end
                    end
                    return ''
                    """;
                var parts=(Lua.GetReturnVal<string>(code,0)??"").Split(',');
                if(parts.Length==2 && int.TryParse(parts[1],out var cost) && cost>0 && cost<=p.Price &&
                    int.TryParse(parts[0],out int index)){slot=index;price=cost;}
            }
            rows.Add(new(entry.Vendor,entry.Position,p.Item,p.Spell,p.Skill,p.Rank,rank,price,slot,owns,learned,checkedSpells.Contains(p.Spell) || !Secondary.Trades.ContainsKey(p.Skill)));
        }
        return current=rows.ToArray();
    }

    public bool Buy(LocalPlayer me,Snapshot s,Shop vendor,Recipe book,System.Action authorize)
    {
        if(!vendor.Vendor || vendor.Entry!=book.Vendor || book.Slot<1 || !book.Checked || book.Owned || book.Known ||
            s.Camp?.Recipes?.Contains(book)!=true || book.Price>s.Camp.Coins || s.Slots<1 ||
            !(me.GetSkill(book.Skill)?.CurrentValue>=Math.Max(1,book.Required))) return false;
        var code=Check+$"""
            if not MerchantFrame or not MerchantFrame:IsVisible() or UnitAffectingCombat('player')
               or CursorHasItem() then return 0 end
            local price=offer({book.Slot},{book.Item},{book.Spell})
            if price~={book.Price} or GetMoney()<price then return 0 end
            BuyMerchantItem({book.Slot},1)
            return 1
            """;
        authorize();
        if(Lua.GetReturnVal<int>(code,0)!=1) return false;
        Refresh();
        return true;
    }

    public bool Learn(LocalPlayer me,Snapshot s,Recipe book,System.Action authorize)
    {
        if(s.Ui.Pane!=Pane.None || !book.Owned || book.Known || s.Camp?.Recipes?.Contains(book)!=true ||
            me.KnownSpells.Any(k=>k.Id==book.Spell) || !(me.GetSkill(book.Skill)?.CurrentValue>=Math.Max(1,book.Required)))
            return false;
        var item=me.BagItems.FirstOrDefault(i=>i.IsValid && i.Entry==book.Item);
        if(item?.ItemInfo is not {ItemClass:WoWItemClass.Recipe} info || info.RequiredSkillId!=book.Skill ||
           info.RequiredSkillLevel!=book.Required || !info.SpellId.Contains(book.Spell) ||
           !Equipment.Locate(me,item.Guid,out int bag,out int slot)) return false;
        var code=$"""
            if CursorHasItem() or UnitAffectingCombat('player') or not IsSpellKnown or IsSpellKnown({book.Spell})
               or tonumber((GetContainerItemLink({bag},{slot}) or ''):match('item:(%d+)'))~={book.Item} then return 0 end
            UseContainerItem({bag},{slot})
            return 1
            """;
        authorize();
        if(Lua.GetReturnVal<int>(code,0)!=1) return false;
        checkedSpells.Remove(book.Spell);
        Refresh();
        return true;
    }
}
