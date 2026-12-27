using Styx;
using Styx.Logic.Inventory;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

// Character requirements and proficiency come from the client. Re-evaluate after
// a reward, a level change or a swap, even if the number of free cells is unchanged.
internal sealed class Equipment
{
    private static readonly WeightSet druid=new("BuddyLab early druid",new Dictionary<Stat,float>
    {
        [Stat.Stamina]=3,[Stat.Health]=.3f,[Stat.Armor]=.12f,[Stat.Intellect]=2,[Stat.Mana]=.12f,
        [Stat.Spirit]=1.2f,[Stat.Agility]=.4f,[Stat.SpellPower]=3,[Stat.HitRatingSpell]=1.25f,[Stat.DPS]=1.5f
    });
    private double nextScan;
    private Upgrade? best;
    public int Weapon {get;private set;}
    public int[] Weapons {get;private set;}=[];
    public void Invalidate()=>nextScan=0;

    private static bool Suitable(InventorySlot slot,InventoryType type,WoWPaperDoll gear)=>slot switch
    {
        <=InventorySlot.AmmoSlot or InventorySlot.ShirtSlot or >=InventorySlot.TabardSlot=>false,
        InventorySlot.MainHandSlot=>type!=InventoryType.TwoHandWeapon || gear.OffHand==null,
        InventorySlot.SecondaryHandSlot=>type!=InventoryType.Weapon && gear.MainHand?.ItemInfo.InventoryType!=InventoryType.TwoHandWeapon,
        _=>true
    };

    // Pending sales remove an item before the object cache forgets it. Never
    // ask the stale item to resolve its own container. Find the current GUID instead.
    public static bool Locate(LocalPlayer me,ulong id,out int bag,out int slot)
    {
        slot=0;
        for(bag=0;bag<=4;bag++)
        {
            var cells=bag==0?me.Inventory?.Backpack?.ItemGuids:
                me.GetBagGuidAtIndex((uint)bag-1)!=0?me.GetBagAtIndex((uint)bag-1)?.ItemGuids:null;
            if(cells!=null && id!=0 && (slot=Array.IndexOf(cells,id)+1)>0) return true;
        }
        return false;
    }

    // A higher-scoring usable item may still require explicit binding. Protect it
    // from sale even when the automatic swap deliberately leaves it in the bag.
    public static bool WouldImprove(LocalPlayer me,WoWItem item)
    {
        if(!item.IsValid || me.Inventory?.Equipped is not { } worn || item.ItemInfo is not { } info) return true;
        var slots=InventoryManager.GetInventorySlotsByEquipSlot(info.InventoryType);
        if(slots.Count==0) return true;
        float score=druid.EvaluateItem(info);
        if(!float.IsFinite(score)) return true;
        foreach(var slot in slots)
        {
            if(!Suitable(slot,info.InventoryType,worn)) continue;
            var old=worn.GetItemBySlot((uint)slot-1);
            if(old!=null && (!old.IsValid || old.ItemInfo==null)) return true;
            float gain=score-druid.EvaluateItem(old?.ItemInfo);
            if(!float.IsFinite(gain) || gain>.25f) return true;
        }
        return false;
    }

    public static Upgrade? Improve(LocalPlayer me,WoWItem item)
    {
        if(!item.IsValid || me.Inventory?.Equipped is not { } worn ||
           item.ItemInfo is not { ItemClass:WoWItemClass.Armor or WoWItemClass.Weapon,BeginQuestId:0 } info ||
           info.Bond==WoWItemBondType.Quest || item.IsUniqueEquipped ||
           !item.IsSoulbound && info.Bond is not (WoWItemBondType.None or WoWItemBondType.OnPickup)) return null;
        // The SDK's native equip probe can fault while a bag is changing.
        // Read only metadata and known skills here. The game checks the swap.
        if(!WearRules.Matches((int)me.Class,(int)me.Race,me.Level,(int)info.RequiredLevel,
            info.AllowedClasses,info.AllowedRaces)) return null;
        bool weapon=info.ItemClass==WoWItemClass.Weapon;
        int skill=weapon?WearRules.WeaponSkill(info.SubClassId):ArmorIndex.Skill(info.SubClassId);
        if(skill>0 ? me.GetSkill(skill)==null : weapon || info.SubClassId!=0) return null;
        float score=druid.EvaluateItem(info);
        Upgrade? best=null;
        foreach(var slot in InventoryManager.GetInventorySlotsByEquipSlot(info.InventoryType))
        {
            if(!Suitable(slot,info.InventoryType,worn)) continue;
            var old=worn.GetItemBySlot((uint)slot-1);
            if(old!=null && (!old.IsValid || old.Entry==item.Entry || old.ItemInfo==null)) continue;
            float gain=score-druid.EvaluateItem(old?.ItemInfo);
            if(!float.IsFinite(gain) || gain<=(best?.Gain??.25f)) continue;
            if(!Locate(me,item.Guid,out _,out _)) return null;
            best=new((int)item.Entry,(int)slot,(int)(old?.Entry??0),item.Guid,gain);
        }
        return best;
    }

    public Upgrade? Scan(LocalPlayer me,double time)
    {
        if(me.Combat || me.IsCasting || me.IsFalling) return null;
        if(time<nextScan) return best;
        nextScan=time+4;
        var items=me.BagItems.Where(i=>i.IsValid).ToArray();
        Weapon=(int)(me.Inventory?.Equipped?.MainHand?.Entry??0);
        Weapons=items.Where(i=>i.ItemInfo?.ItemClass==WoWItemClass.Weapon).Select(i=>(int)i.Entry).ToArray();
        best=items.Select(i=>Improve(me,i)).Where(u=>u!=null).OrderByDescending(u=>u!.Gain).FirstOrDefault();
        return best;
    }

    public static bool PutOn(LocalPlayer me,Upgrade upgrade,System.Action authorize)
    {
        var item=me.BagItems.FirstOrDefault(i=>i.IsValid && i.Guid==upgrade.Guid);
        if(item==null || Improve(me,item)!=upgrade || me.IsFalling) return false;
        if(!Locate(me,item.Guid,out int bag,out int slot)) return false;
        string command=$"""
            if not UnitExists('player') or CursorHasItem() or UnitAffectingCombat('player') then return 0 end
            local bag,slot={bag},{slot}
            local link=GetContainerItemLink(bag,slot) or ''
            local old=GetInventoryItemLink('player',{upgrade.Slot}) or ''
            local _,_,locked=GetContainerItemInfo(bag,slot)
            if locked or not IsEquippableItem(link) or tonumber(link:match('item:(%d+)'))~={upgrade.Item}
                or (tonumber(old:match('item:(%d+)')) or 0)~={upgrade.Old} then return 0 end
            PickupContainerItem(bag,slot)
            if not CursorHasItem() then return 0 end
            EquipCursorItem({upgrade.Slot})
            if CursorHasItem() then PickupContainerItem(bag,slot) end
            return 1
            """;
        authorize();
        return Lua.GetReturnVal<int>(command,0)==1;
    }
}
