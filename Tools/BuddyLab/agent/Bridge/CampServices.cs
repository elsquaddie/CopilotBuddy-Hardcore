using System.IO;
using Styx;
using Styx.Database;
using Styx.Logic.Profiles;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

// The SDK's NPC database is optional. The local world tables also identify class
// trainers, including those with separate trainer menus at different levels.
internal sealed class CampServices
{
    private readonly Dictionary<uint,int> classes=[];
    private static readonly Lazy<Dictionary<int,int>> fallback=new(TrainerClasses);
    private static Dictionary<int,int> TrainerClasses()
    {
        var path=Path.GetFullPath("../../repositories/game-cores/azerothcore--azerothcore-wotlk/data/sql/base/db_world",
            AppContext.BaseDirectory);
        IEnumerable<string[]> Rows(string file)
        {
            string name=Path.Combine(path,file+".sql");
            if(!File.Exists(name)) yield break;
            foreach(var line in File.ReadLines(name))
                if(line.StartsWith('(')) yield return line.TrimEnd(';',',',')')[1..].Split(',');
        }
        var byType=new Dictionary<int,int>();
        var result=new Dictionary<int,int>();
        foreach(var row in Rows("trainer"))
            if(row.Length>=3 && row[1]=="0" && int.TryParse(row[2],out int id)) byType[int.Parse(row[0])]=id;
        foreach(var row in Rows("creature_default_trainer"))
            if(row.Length>=2 && int.TryParse(row[1],out int type) && byType.TryGetValue(type,out int id))
                result[int.Parse(row[0])]=id;
        foreach(var (entry,skill) in Secondary.Teachers(Rows)) result.TryAdd(entry,-skill);
        return result;
    }

    private bool Teacher(WoWUnit unit,LocalPlayer me)
    {
        if(!unit.IsClassTrainer && !unit.IsTrainer) return false;
        if(!classes.TryGetValue(unit.Entry,out int id))
        {
            id=fallback.Value.GetValueOrDefault((int)unit.Entry);
            if(id==0) id=(int)(NpcQueries.GetNpcById(unit.Entry)?.TrainerClass??0);
            classes[unit.Entry]=id;
        }
        return id==(int)me.Class;
    }

    public Shop? Describe(WoWUnit unit,LocalPlayer me)
    {
        bool vendor=unit.IsVendor, trainer=Teacher(unit,me);
        int trade=unit.IsTrainer?Math.Max(0,-fallback.Value.GetValueOrDefault((int)unit.Entry)):0;
        if(!vendor && !trainer && !unit.IsInnkeeper && trade==0) return null;
        return new(unit.Guid,(int)unit.Entry,Observation.At(unit.Location),unit.WithinInteractRange,vendor,trainer,unit.IsInnkeeper,trade);
    }

    private static IEnumerable<Junk> Merchandise(LocalPlayer me,Upgrade? upgrade)
    {
        var ids=ProtectedItemsManager.GetAllItemIds().ToHashSet();
        var names=ProtectedItemsManager.GetAllItemNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var best=Meals.Best(me.Level);
        var food=Styx.Logic.Inventory.Consumable.GetFood().Select(i=>i.Entry).ToHashSet();
        var water=Styx.Logic.Inventory.Consumable.GetDrinks().Select(i=>i.Entry).ToHashSet();
        bool? enchanting=null;
        foreach(var item in me.BagItems)
        {
            if(!item.IsValid || upgrade?.Item==item.Entry || ids.Contains(item.Entry) || names.Contains(item.Name) ||
                water.Contains(item.Entry) || MedicalStock.Keep((int)item.Entry) ||
                FieldKitchenSafety.Staple((int)item.Entry) || item.Entry==best?.Entry || item.Entry==6948) continue;
            if(item.ItemInfo is not {SellPrice:>0,BeginQuestId:0} info || info.Bond==WoWItemBondType.Quest ||
                info.ItemClass is WoWItemClass.Quest or WoWItemClass.Key or WoWItemClass.Container ||
                !Equipment.Locate(me,item.Guid,out int bag,out int slot) || item.StackCount<=0) continue;
            string kind;
            if(info.ItemClass is WoWItemClass.Armor or WoWItemClass.Weapon)
            {
                bool coloredArmor=info.ItemClass==WoWItemClass.Armor &&
                    item.Quality is WoWItemQuality.Uncommon or WoWItemQuality.Rare;
                if(me.Inventory?.Equipped==null || (!coloredArmor && item.Quality>WoWItemQuality.Uncommon) ||
                   info.ItemSetId!=0 || item.IsUniqueEquipped || item.ItemSpells.Count!=0 ||
                   item.GetEnchantment(0) is {Id:>0} || info.SocketColor?.Any(x=>(uint)x!=0)!=false ||
                   !coloredArmor && Equipment.WouldImprove(me,item)) continue;
                if(coloredArmor && (item.GetEnchantment(1) is {Id:>0} ||
                   !ArmorSale.Candidate(item.Entry,info.SubClassId,(int)item.Quality,(int)me.Class,(int)me.Race,
                       info.AllowedClasses,info.AllowedRaces,enchanting??=me.GetSkill(SkillLine.Enchanting)!=null,
                       ArmorIndex.Skill(info.SubClassId) is >0 and var skill && me.GetSkill(skill)!=null))) continue;
                kind=coloredArmor?"incompatible-armor":"spare";
            }
            else if(info.ItemClass==WoWItemClass.Consumable)
            {
                if(item.Quality>WoWItemQuality.Common || !Meals.Ordinary(item)) continue;
                // GetFood may omit stacks above the current level. Confirm the spell independently.
                bool later=info.RequiredLevel>me.Level;
                if(!later && (best==null || !food.Contains(item.Entry))) continue;
                kind=later?"future-food":"food";
            }
            else if(item.Quality==WoWItemQuality.Poor) kind="junk";
            else continue;
            yield return new(item.Guid,(int)item.Entry,bag,slot,(int)item.StackCount,(int)info.SellPrice,(int)item.Quality,kind);
        }
    }

    private readonly TrainerDesk desk=new();
    private int refreshBook=1;
    internal void MenuChanged()
    {
        desk.MenuChanged();
        // A trainer can close and reopen between observations.
        Volatile.Write(ref refreshBook,1);
    }
    // Quantities and discounted prices are those shown by this merchant.
    private static readonly string MerchantQuery="""
        if UnitAffectingCombat('player') or not MerchantFrame or not MerchantFrame:IsVisible() then return '' end
        local function offer(i)
            local id=tonumber(string.match(GetMerchantItemLink(i) or '','item:(%d+)'))
            if not (#isDrink#) then return end
            local name,_,price,quantity,left,usable,extended=GetMerchantItemInfo(i)
            if name and usable and not extended and price and quantity and left and left~=0 then
                return id,price,quantity
            end
        end

        """.Replace("#isDrink#",WaterPack.EligibleLua+" or "+FieldKitchenSafety.StapleLua);
    private static WaterPack[] ReadOffers()
    {
        string result=Lua.GetReturnVal<string>(MerchantQuery+"""
            local options={}
            for i=1,GetMerchantNumItems() do
                local id,price,qty=offer(i)
                if id then table.insert(options,table.concat({i,id,price,qty},',')) end
            end
            return table.concat(options,'|')
            """,0)??"";
        var packs=new List<WaterPack>();
        foreach(string row in result.Split('|'))
            if(row.Split(',') is [var i,var id,var cost,var qty] && int.TryParse(i,out var slot) &&
               int.TryParse(id,out var item) && int.TryParse(cost,out var price) && int.TryParse(qty,out var count))
                packs.Add(new(slot,item,price,count));
        return packs.ToArray();
    }
    private static bool BuyWater(Snapshot s,WaterPack pack,System.Action authorize)
    {
        if(!pack.Fits(s) || s.Camp?.Water?.Contains(pack)!=true) return false;
        string code=MerchantQuery+$"""
            local id,price,qty=offer({pack.Slot})
            local have={WaterPack.CountLua}
            if id~={pack.Item} or price~={pack.Price} or qty~={pack.Quantity} or have~={s.Bag!.Water} or
                have+qty>{WaterPack.Target} or GetMoney()~={s.Camp.Coins} or CursorHasItem() then return 0 end
            BuyMerchantItem({pack.Slot},1)
            return 1
            """;
        authorize();
        return Lua.GetReturnVal<int>(code,0)==1;
    }
    private static bool BuyIngredient(Snapshot s,ActionPlan action,WaterPack pack,System.Action authorize)
    {
        if(!FieldKitchenSafety.Allowed(s,action)) return false;
        var recipe=s.Camp!.Kitchen!.Dishes.First(d=>d.Item==action.Spell && FieldKitchenSafety.Offer(s,d,pack));
        var have=string.Join(" or ",recipe.Needs!.Select(n=>$"GetItemCount({n.Item})~={n.Owned}"));
        string code=MerchantQuery+$"""
            local id,price,qty=offer({pack.Slot})
            if id~={pack.Item} or price~={pack.Price} or qty~={pack.Quantity} or
                GetMoney()~={s.Camp.Coins} or CursorHasItem() or GetItemCount({recipe.Item})~={recipe.Owned} or
                {have} then return 0 end
            BuyMerchantItem({pack.Slot},1)
            return 1
            """;
        authorize();
        return Lua.GetReturnVal<int>(code,0)==1;
    }
    public readonly Recipes Recipes=new();
    public int ClassReviewed {get;private set;}
    private Junk[] junk=[];
    private WaterMove? merge;
    private static WaterMove? WaterStacks(LocalPlayer me)
    {
        var drinks=new List<DrinkStack>();
        foreach(var item in me.BagItems)
            if(item.IsValid && WaterPack.Standard((int)item.Entry) && item.StackCount is >0 and <20 &&
                Equipment.Locate(me,item.Guid,out int bag,out int slot))
                drinks.Add(new(item.Guid,(int)item.Entry,bag,slot,(int)item.StackCount));
        return WaterMove.Choose(drinks);
    }

    internal bool Pack(LocalPlayer me,Snapshot s,ActionPlan a,System.Action authorize)
    {
        if(me.Combat || me.IsActuallyInCombat || !FieldSafety.Allowed(s,a)) return false;
        nextBags=0;
        if(a.Op==Op.MergeWater && a.Merge is {Fits:true} pair && WaterStacks(me)==pair)
        {
            var from=pair.From;
            var to=pair.To;
            authorize();
            return Lua.GetReturnVal<int>($"""
                local b,i,t,j={from.Bag},{from.Slot},{to.Bag},{to.Slot}
                if UnitAffectingCombat('player') or GetCursorInfo() then return 0 end
                local link=GetContainerItemLink(b,i)
                if not link or tonumber(string.match(link,'item:(%d+)'))~={from.Item}
                    or link~=GetContainerItemLink(t,j) then return 0 end
                local _,n,locked=GetContainerItemInfo(b,i)
                local _,m,busy=GetContainerItemInfo(t,j)
                local limit=select(8,GetItemInfo(link))
                if locked or busy or n~={from.Count} or m~={to.Count} or not limit or m>=limit then return 0 end
                if n+m>limit then SplitContainerItem(b,i,limit-m) else PickupContainerItem(b,i) end
                local kind,id=GetCursorInfo()
                if kind~='item' or id~={from.Item} then ClearCursor() return 0 end
                PickupContainerItem(t,j)
                if CursorHasItem() then ClearCursor() return 0 end
                return 1
                """,0)==1;
        }
        if(a.Op!=Op.MakeRoom || a.Sale is not { } drop || me.FreeNormalBagSlots!=0 ||
            s.Camp==null || WaterStacks(me)!=null) return false;
        var fresh=s with {Camp=s.Camp with {Junk=Merchandise(me,s.Bag?.Wear).ToArray()}};
        if(FieldSafety.CheapestTrash(fresh)!=drop || !Equipment.Locate(me,drop.Guid,out int found,out int cell) ||
            found!=drop.Bag || cell!=drop.Slot) return false;
        authorize();
        return Lua.GetReturnVal<int>($"""
            if UnitAffectingCombat('player') or GetCursorInfo() or not GetContainerItemQuestInfo
                or not LootFrame:IsVisible() or not GetLootSlotLink or not DeleteCursorItem then return 0 end
            local wanted={a.Item}
            local needed=false
            for k=1,GetNumLootItems() do
                local link=GetLootSlotLink(k)
                if link and tonumber(string.match(link,'item:(%d+)'))==wanted then
                    local _,_,n,_,locked=GetLootSlotInfo(k)
                    local limit=select(8,GetItemInfo(link))
                    if locked or not n or n<=0 or not limit then return 0 end
                    needed=true
                    for bag=0,4 do
                        local free,family=GetContainerNumFreeSlots(bag)
                        if free and free>0 and (family or 0)==0 then return 0 end
                        for slot=1,GetContainerNumSlots(bag) do
                            local other=GetContainerItemLink(bag,slot)
                            if other and tonumber(string.match(other,'item:(%d+)'))==wanted then
                                local _,have=GetContainerItemInfo(bag,slot)
                                if not have or have<limit then return 0 end
                            end
                        end
                    end
                    break
                end
            end
            if not needed then return 0 end
            local b,i={drop.Bag},{drop.Slot}
            local link=GetContainerItemLink(b,i)
            if not link or tonumber(string.match(link,'item:(%d+)'))~={drop.Item} then return 0 end
            local _,count,locked=GetContainerItemInfo(b,i)
            local _,_,quality,_,_,_,_,_,_,_,price=GetItemInfo(link)
            local quest,questId=GetContainerItemQuestInfo(b,i)
            if locked or quest or questId or count~={drop.Count} or quality~=0 or price~={drop.Price}
                or GetCursorInfo() or UnitAffectingCombat('player') then return 0 end
            PickupContainerItem(b,i)
            local kind,id,held=GetCursorInfo()
            if kind~='item' or id~={drop.Item} or held~=link then ClearCursor() return 0 end
            DeleteCursorItem()
            if CursorHasItem() then ClearCursor() return 0 end
            return 1
            """,0)==1;
    }
    private BagState? pouch;
    private double nextBags,nextSkills;
    private int[]? knownRanks;
    private ulong bagMerchant;
    private int bagCoins,bagSlots;
    private int trade;
    private int[]? skills,spellbook,tools;
    private (int Skill,int? Value,int? Cap)[]? lines;

    private void ReadProfessions(LocalPlayer me,double now,bool trainer)
    {
        if(now<nextSkills || me.Combat || me.IsActuallyInCombat) return;
        var all=me.GetAllSkills().Where(k=>k.IsValid && k.SkillLineId>0).ToArray();
        // A new hero still has class and weapon skills. A completely blank
        // response cannot establish the absence of all professions.
        lines=all.Length==0?null:all.Where(k=>ProfessionFrame.IsPrimary(k.SkillLineId) ||
            Secondary.Trades.ContainsKey(k.SkillLineId))
            .Select(k=>(k.SkillLineId,(int?)k.CurrentValue,(int?)k.MaxValue)).ToArray();
        skills=lines?.Select(x=>x.Skill).Distinct().ToArray();
        var ids=me.KnownSpells.Select(x=>x.Id).Where(id=>id>0).Distinct().Order().ToArray();
        if(!trainer || trade!=0 || ids.Length==0 || spellbook==null || !ids.SequenceEqual(spellbook))
            knownRanks=null;
        spellbook=ids.Length==0?null:ids;
        if(trainer && trade==0 && spellbook!=null)
            knownRanks??=LocalizedBook.Read(spellbook);
        nextSkills=now+(trainer?.35:3);
    }

    private static int[]? Tools(LocalPlayer me)
    {
        HashSet<int> items=[];
        foreach(var item in me.BagItems)
        {
            if(!item.IsValid || item.ItemInfo is not {} info) return null;
            if((int)info.TotemCategory is >=6 and <=10 or 14 or 41 or 62 or 63 or 121 or >=161 and <=168 or 189 or 190 ||
                info is {ItemClass:WoWItemClass.Weapon,WeaponClass:WoWItemWeaponClass.FishingPole})
                items.Add((int)item.Entry);
        }
        if(me.Inventory?.Equipped?.MainHand is {IsValid:true} hand && Observation.Rod(me)) items.Add((int)hand.Entry);
        return items.ToArray();
    }
    public CampFrame Observe(LocalPlayer me,Shop[] shops,int coins,Pane pane,Upgrade? upgrade,double now)
    {
        // One inventory scan per change, with a periodic reconciliation for
        // external changes that leave free space and money unchanged.
        ulong merchant=pane==Pane.Merchant?owner:0;
        int slots=(int)me.FreeNormalBagSlots;
        if(!me.Combat && (now>=nextBags || bagMerchant!=merchant || bagCoins!=coins || bagSlots!=slots))
        {
            if(!StyxWoW.IsInWorld || !me.IsValid) throw new MissingHeartbeatException();
            var inventory=Merchandise(me,upgrade).ToArray();
            var bags=StarterBag.Read(me,pane==Pane.Merchant && owner!=0);
            bagMerchant=merchant;
            bagCoins=coins;
            bagSlots=slots;
            nextBags=now+(merchant!=0?1:4);
            junk=inventory;
            merge=WaterStacks(me);
            tools=Tools(me);
            pouch=bags;
        }
        if(pane!=Pane.Trainer) Volatile.Write(ref refreshBook,1);
        else if(Interlocked.Exchange(ref refreshBook,0)!=0)
        {
            knownRanks=null;
            nextSkills=0;
        }
        ReadProfessions(me,now,pane==Pane.Trainer);
        var recipes=Recipes.Observe(me,shops,pane,owner,now);
        var status=ProfessionFrame.Observe(lines,spellbook,recipes,tools);
        if(pane!=Pane.Trainer)
        {
            desk.Clear();
            var offers=pane==Pane.Merchant && owner!=0 && !me.Combat?ReadOffers():null;
            return new(shops,junk,coins,[],pane==Pane.Merchant,skills,recipes,Recipes.Ingredients,
                offers?.Where(p=>WaterPack.Standard(p.Item)).ToArray(),Pouch:pouch,
                Reagents:offers?.Where(p=>FieldKitchenSafety.Staple(p.Item)).ToArray())
                {Stock=Recipes.Stock,Merge=merge,Professions=status};
        }
        Lesson[] lessons=[];
        if(training && !me.Combat && !me.IsActuallyInCombat && owner!=0 &&
            shops.Where(n=>n.Id==owner).Take(2).ToArray() is [{Reach:true} teacher] && teacher.Trade==trade)
            lessons=desk.Lessons(owner,teacher.Entry,trade);
        else desk.Clear();
        return new(shops,junk,coins,lessons,desk.Menu!=null,skills,recipes,Recipes.Ingredients)
            {KnownLessonTokens=trade==0 && !me.Combat?knownRanks:null,Menu=desk.Menu,TrainerRead=desk.ReadState,Professions=status,Stock=Recipes.Stock};
    }

    private static bool Sell(LocalPlayer me,Snapshot s,Junk sale,System.Action authorize)
    {
        if(s.Camp?.Junk.Contains(sale)!=true || !Merchandise(me,s.Bag?.Wear).Contains(sale)) return false;
        string code=$"""
            local b,i={sale.Bag},{sale.Slot}
            if not MerchantFrame or not MerchantFrame:IsVisible() or UnitAffectingCombat('player')
                or CursorHasItem() or not GetContainerItemQuestInfo then return 0 end
            local link=GetContainerItemLink(b,i)
            if not link or tonumber(string.match(link,'item:(%d+)'))~={sale.Item} then return 0 end
            local _,count,locked=GetContainerItemInfo(b,i)
            local _,_,quality,_,_,_,_,_,_,_,price=GetItemInfo(link)
            local quest,questId=GetContainerItemQuestInfo(b,i)
            if locked or quest or questId or count~={sale.Count} or quality~={sale.Quality} or price~={sale.Price} then return 0 end
            if { (sale.Kind=="incompatible-armor"?"true":"false") } and (not IsSpellKnown or IsSpellKnown(13262)) then return 0 end
            UseContainerItem(b,i)
            return 1
            """;
        authorize();
        return Lua.GetReturnVal<int>(code,0)==1;
    }

    private bool Learn(LocalPlayer me,Snapshot s,Lesson lesson,System.Action authorize)
    {
        if(s.Camp is not {} town || lesson.Trade!=trade || me.IsActuallyInCombat ||
            !TrainerMenu.MayLearn(town,owner,lesson,me.Level,simulation:false)) return false;
        if(trade!=0)
        {
            var current=me.GetAllSkills().Where(k=>k.IsValid).ToArray();
            if(current.Length==0 || current.Any(k=>k.SkillLineId==trade)) return false;
        }
        return desk.Buy(lesson.Menu,lesson.Index,lesson.Price,town.Coins,0,authorize);
    }

    private ulong owner;
    private bool training,inn;
    private double bindUntil;
    public bool Binding(double now)=>inn && owner!=0 && bindUntil>now;
    private double next;
    public string Execute(ActionPlan a,Snapshot s,LocalPlayer me,Observation observation,System.Action authorize)
    {
        if(s.Time<next || a.Id==0 || s.Camp?.Shops.FirstOrDefault(x=>x.Id==a.Id && x.Reach) is not { } shop)
            return "service-held";
        var unit=ObjectManager.GetObjectByGuid<WoWUnit>(a.Id);
        if(unit==null || !Observation.Creature(unit) || unit.Dead || !unit.WithinInteractRange ||
            !unit.IsFriendly || unit.Entry!=shop.Entry) return "service-range";
        bool visit=a.Op is Op.VisitVendor or Op.VisitTrainer or Op.VisitInn;
        bool teacher=visit?a.Op==Op.VisitTrainer:training;
        bool lodging=visit?a.Op==Op.VisitInn:inn;
        int secondary=teacher?(visit?shop.Trade:trade):0;
        if(lodging ? !unit.IsInnkeeper : teacher ?
            secondary==0 ? !Teacher(unit,me) : !unit.IsTrainer || shop.Trade!=secondary ||
                fallback.Value.GetValueOrDefault((int)unit.Entry)!=-secondary : !unit.IsVendor)
            return "service-changed";
        if(visit && s.Ui.Pane==Pane.None)
        {
            authorize();
            desk.Clear();
            owner=unit.Guid;
            training=teacher;
            trade=secondary;
            inn=lodging;
            bindUntil=0;
            unit.Interact();
        }
        else if(visit || owner!=unit.Guid) return "service-owner";
        else if(a.Op==Op.ChooseService && s.Ui.Pane==Pane.Gossip && !s.Ui.Greeting)
        {
            var option=inn?"binder":training?"trainer":"vendor";
            string code="local opts={GetGossipOptions()} for i=2,#opts,2 do if opts[i]=='"+option+
                "' then SelectGossipOption(i/2) return 1 end end return 0";
            authorize();
            if(Lua.GetReturnVal<int>(code,0)!=1) return "no-service-option";
            if(inn) bindUntil=s.Time+5;
        }
        else if(a.Op==Op.ConfirmHome && Binding(s.Time) && s.Bag?.BindPrompt==true)
        {
            const string confirm="""
                if not StaticPopup1 or not StaticPopup1:IsVisible() or StaticPopup1.which~='CONFIRM_BINDER' or
                    UnitAffectingCombat('player') then return 0 end
                StaticPopup1Button1:Click()
                return 1
                """;
            authorize();
            if(Lua.GetReturnVal<int>(confirm,0)!=1) return "bind-changed";
            bindUntil=s.Time+1;
        }
        else if(a.Op==Op.LeaveService)
        {
            string? close=s.Ui.Pane switch
            {
                Pane.Merchant when !training=>"CloseMerchant()",
                Pane.Trainer when training=>"CloseTrainer()",
                Pane.Gossip when !s.Ui.Greeting=>"CloseGossip()",
                _=>null
            };
            if(close==null) return "service-changed";
            authorize();
            desk.Clear();
            Lua.DoString(close);
            if(training && trade==0 && s.Ui.Pane==Pane.Trainer && s.Camp is {Loaded:true,Lessons.Length:0})
                ClassReviewed=s.Level;
        }
        else if(a.Op==Op.BuyBag && s.Ui.Pane==Pane.Merchant && !training && !inn && a.Pouch!=null)
        {
            if(!StarterBag.Buy(s,a.Pouch,authorize)) return "bag-changed";
        }
        else if(a.Op==Op.StockReagent && s.Ui.Pane==Pane.Merchant && !training && !inn && a.Pack!=null)
        {
            if(!BuyIngredient(s,a,a.Pack,authorize)) return "ingredient-changed";
            observation.Kitchen.Refresh();
        }
        else if(a.Op==Op.StockWater && s.Ui.Pane==Pane.Merchant && !training && !inn && a.Pack!=null)
        {
            if(!BuyWater(s,a.Pack,authorize)) return "water-changed";
        }
        else if(a.Op==Op.BuyRecipe && s.Ui.Pane==Pane.Merchant && !training && !inn && a.Book!=null)
        {
            if(!Recipes.Buy(me,s,shop,a.Book,authorize)) return "recipe-changed";
        }
        else if(a.Op==Op.Sell && s.Ui.Pane==Pane.Merchant && !training && !inn && a.Sale!=null)
        {
            if(!Sell(me,s,a.Sale,authorize)) return "sale-changed";
        }
        else if(a.Op==Op.Learn && s.Ui.Pane==Pane.Trainer && training && a.Training!=null)
        {
            if(!Learn(me,s,a.Training,authorize)) return "lesson-changed";
            observation.RefreshSkills();
            nextSkills=0;
        }
        else return "service-changed";
        if(s.Ui.Pane==Pane.Merchant) nextBags=0;
        next=s.Time+.2;
        observation.Refresh(s.Time);
        return a.Op.ToString();
    }
}
