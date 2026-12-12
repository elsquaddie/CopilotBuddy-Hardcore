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
        foreach(var item in me.BagItems)
        {
            if(!item.IsValid || upgrade?.Item==item.Entry || ids.Contains(item.Entry) || names.Contains(item.Name) ||
                water.Contains(item.Entry) || item.Entry==best?.Entry || item.Entry==6948) continue;
            if(item.ItemInfo is not {SellPrice:>0,BeginQuestId:0} info || info.Bond==WoWItemBondType.Quest ||
                info.ItemClass is WoWItemClass.Quest or WoWItemClass.Key or WoWItemClass.Container ||
                !Equipment.Locate(me,item.Guid,out int bag,out int slot) || item.StackCount<=0) continue;
            string kind;
            if(info.ItemClass is WoWItemClass.Armor or WoWItemClass.Weapon)
            {
                if(me.Inventory?.Equipped==null || item.Quality>WoWItemQuality.Uncommon ||
                   info.ItemSetId!=0 || item.IsUniqueEquipped || item.ItemSpells.Count!=0 ||
                   item.GetEnchantment(0) is {Id:>0} || info.SocketColor?.Any(x=>(uint)x!=0)!=false ||
                   Equipment.Improve(me,item)!=null || Equipment.WouldImprove(me,item)) continue;
                kind="spare";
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

    // A trainer menu can reorder entries after each purchase. Bind a price to the
    // live spell name and rank, then check them again immediately before buying.
    private static string TrainerQuery(int skill)
    {
        var profession=Secondary.Trades.GetValueOrDefault(skill);
        return $"""
        if not ClassTrainerFrame or not ClassTrainerFrame:IsVisible() or
           ({skill}==0 and IsTradeskillTrainer and IsTradeskillTrainer()) or UnitAffectingCombat('player') then return '' end
        local function entry(i)
            local name,rank,status=GetTrainerServiceInfo(i)
            if not name or status~='available' then return end
            if {skill}~=0 and name~=GetSpellInfo({profession.spell}) and name~=GetSpellInfo({profession.lesson}) then return end
            local label=name..' '..(rank or '')
            local token=0
            for j=1,#label do token=(token*131+string.byte(label,j))%2147483629 end
            return token,GetTrainerServiceCost(i),label
        end

        """;
    }
    private const string ReadLessons="""
        local rows={}
        for i=1,GetNumTrainerServices() do
            local token,cost,label=entry(i)
            if token and cost then table.insert(rows,i..','..token..','..cost..','..label) end
        end
        return 'ok|'..table.concat(rows,'|')
        """;
    // Quantities and discounted prices are those shown by this merchant.
    private const string WaterQuery="""
        if UnitAffectingCombat('player') or not MerchantFrame or not MerchantFrame:IsVisible() then return '' end
        local function offer(i)
            local id=tonumber(string.match(GetMerchantItemLink(i) or '','item:(%d+)'))
            if id~=159 and not (id==1179 and UnitLevel('player')>=5) then return end
            local name,_,price,quantity,left,usable,extended=GetMerchantItemInfo(i)
            if name and usable and not extended and price and quantity and left and left~=0 then
                return id,price,quantity
            end
        end

        """;
    private static WaterPack[] ReadWater()
    {
        string result=Lua.GetReturnVal<string>(WaterQuery+"""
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
    private static bool BuyWater(Snapshot s,WaterPack pack)
    {
        if(!pack.Fits(s) || s.Camp?.Water?.Contains(pack)!=true) return false;
        string code=WaterQuery+$"""
            local id,price,qty=offer({pack.Slot})
            local have=GetItemCount(159)+(UnitLevel('player')>=5 and GetItemCount(1179) or 0)
            if id~={pack.Item} or price~={pack.Price} or qty~={pack.Quantity} or have~={s.Bag!.Water} or
                have+qty>{WaterPack.Target} or GetMoney()~={s.Camp.Coins} or CursorHasItem() then return 0 end
            BuyMerchantItem({pack.Slot},1)
            return 1
            """;
        return Lua.GetReturnVal<int>(code,0)==1;
    }
    public readonly Recipes Recipes=new();
    public int ClassReviewed {get;private set;}
    private Junk[] junk=[];
    private BagState? pouch;
    private double nextBags,nextSkills;
    private int trade;
    private int[] skills=[];
    public CampFrame Observe(LocalPlayer me,Shop[] shops,int coins,Pane pane,Upgrade? upgrade,double now)
    {
        if(!me.Combat && (now>=nextBags || pane==Pane.Merchant))
        {
            nextBags=now+1;
            junk=Merchandise(me,upgrade).ToArray();
            pouch=StarterBag.Read(pane==Pane.Merchant && owner!=0);
        }
        if(!me.Combat && (now>=nextSkills || pane==Pane.Trainer))
        {
            nextSkills=now+3;
            skills=me.GetAllSkills().Select(k=>k.SkillLineId).Where(Secondary.Trades.ContainsKey).ToArray();
        }
        var recipes=Recipes.Observe(me,shops,pane,owner,now);
        if(pane!=Pane.Trainer) return new(shops,junk,coins,[],pane==Pane.Merchant,skills,recipes,Recipes.Ingredients,
            pane==Pane.Merchant && owner!=0 && !me.Combat?ReadWater():null,Pouch:pouch);
        var text=Lua.GetReturnVal<string>(TrainerQuery(trade)+ReadLessons,0)??"";
        List<Lesson> lessons=[];
        foreach(var line in text.Split('|').Skip(1))
        {
            var parts=line.Split(',',4);
            if(parts.Length==4 && int.TryParse(parts[0],out int i) && int.TryParse(parts[1],out int token) &&
               int.TryParse(parts[2],out int price) && price>=0)
                lessons.Add(new(i,token,parts[3],price,trade));
        }
        return new(shops,junk,coins,lessons.ToArray(),text.StartsWith("ok|",StringComparison.Ordinal),skills,recipes,Recipes.Ingredients);
    }

    private static bool Sell(LocalPlayer me,Snapshot s,Junk sale)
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
            UseContainerItem(b,i)
            return 1
            """;
        return Lua.GetReturnVal<int>(code,0)==1;
    }

    private bool Learn(Snapshot s,Lesson lesson)
    {
        if(s.Camp?.Lessons.Contains(lesson)!=true || lesson.Price>s.Camp.Coins) return false;
        if(lesson.Trade!=trade || trade!=0 && (!Secondary.Trades.ContainsKey(trade) ||
            s.Camp.Skills?.Contains(trade)!=false || lesson.Price>100)) return false;
        string code=TrainerQuery(trade)+$"""
            local token,cost=entry({lesson.Index})
            if token~={lesson.Token} or cost~={lesson.Price} or GetMoney()<cost then return 'changed' end
            BuyTrainerService({lesson.Index})
            return 'sent'
            """;
        return Lua.GetReturnVal<string>(code,0)=="sent";
    }

    private ulong owner;
    private bool training,inn;
    private double bindUntil;
    public bool Binding(double now)=>inn && owner!=0 && bindUntil>now;
    private double next;
    public string Execute(ActionPlan a,Snapshot s,LocalPlayer me,Observation observation)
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
            Lua.DoString(close);
            if(training && trade==0 && s.Ui.Pane==Pane.Trainer && s.Camp is {Loaded:true,Lessons.Length:0})
                ClassReviewed=s.Level;
        }
        else if(a.Op==Op.BuyBag && s.Ui.Pane==Pane.Merchant && !training && !inn && a.Pouch!=null)
        {
            if(!StarterBag.Buy(s,a.Pouch)) return "bag-changed";
        }
        else if(a.Op==Op.StockWater && s.Ui.Pane==Pane.Merchant && !training && !inn && a.Pack!=null)
        {
            if(!BuyWater(s,a.Pack)) return "water-changed";
        }
        else if(a.Op==Op.BuyRecipe && s.Ui.Pane==Pane.Merchant && !training && !inn && a.Book!=null)
        {
            if(!Recipes.Buy(me,s,shop,a.Book)) return "recipe-changed";
        }
        else if(a.Op==Op.Sell && s.Ui.Pane==Pane.Merchant && !training && !inn && a.Sale!=null)
        {
            if(!Sell(me,s,a.Sale)) return "sale-changed";
            nextBags=0;
        }
        else if(a.Op==Op.Learn && s.Ui.Pane==Pane.Trainer && training && a.Training!=null)
        {
            if(!Learn(s,a.Training)) return "lesson-changed";
            observation.RefreshSkills();
        }
        else return "service-changed";
        next=s.Time+.2;
        observation.Refresh(s.Time);
        return a.Op.ToString();
    }
}
