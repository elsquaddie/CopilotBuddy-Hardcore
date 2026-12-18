#pragma once
#include "Camp.h"
#include "Field.h"
#include "Retreat.h"
#include "QuestStrategy.h"
#include "Bag.h"
#include "DBCStores.h"
#include "ItemPackets.h"
#include "NewRpgInfo.h"
#include "PlayerbotAI.h"
#include "QuestDef.h"
#include "SpellInfo.h"
#include "SpellMgr.h"
#include "WorldSession.h"
#include <tuple>
#include <unordered_map>
#include <unordered_set>

namespace BuddyHardcore
{
// The upstream turn-in check can return true for a blank objective (0 >= 0)
// even when this particular reagent is unrelated. Match item IDs explicitly.
inline bool QuestSupply(Player* p, uint32 item)
{
    for (uint8 slot = 0; slot < MAX_QUEST_LOG_SIZE; ++slot)
    {
        uint32 id = p->GetQuestSlotQuestId(slot);
        if (!id)
            continue;
        auto const* quest = sObjectMgr->GetQuestTemplate(id);
        if (!quest || quest->GetSrcItemId() == item)
            return true;
        for (auto required : quest->RequiredItemId)
            if (required == item)
                return true;
        for (auto source : quest->ItemDrop)
            if (source == item)
                return true;
    }
    return false;
}

inline bool PlainArmor(Item* item, ItemTemplate const* armor)
{
    if (!armor->Armor || armor->StatsCount || armor->ScalingStatDistribution
        || armor->ItemSet || armor->RandomProperty || armor->RandomSuffix || item->GetItemRandomPropertyId()
        || armor->Block || armor->HolyRes || armor->FireRes || armor->NatureRes || armor->FrostRes
        || armor->ShadowRes || armor->ArcaneRes || armor->ArmorDamageModifier
        || armor->InventoryType == INVTYPE_FINGER || armor->InventoryType == INVTYPE_TRINKET)
        return false;
    for (auto const& spell : armor->Spells)
        if (spell.SpellId)
            return false;
    for (auto const& socket : armor->Socket)
        if (socket.Color)
            return false;
    for (uint8 i = 0; i < MAX_ENCHANTMENT_SLOT; ++i)
        if (item->GetEnchantmentId(EnchantmentSlot(i)))
            return false;
    return true;
}

inline bool OutclassedArmor(Player* p, Item* item, ItemTemplate const* armor)
{
    if (!PlainArmor(item, armor))
        return false;
    auto slot = p->FindEquipSlot(armor, NULL_SLOT, true);
    if (slot >= EQUIPMENT_SLOT_END)
        return false;
    auto* equipped = p->GetItemByPos(INVENTORY_SLOT_BAG_0, slot);
    return equipped && !equipped->IsBroken() && equipped->GetTemplate()->Armor > armor->Armor;
}

inline bool PoorSaleCandidate(Player* p, Item* item)
{
    if (!item || item->IsInTrade() || item->IsRefundable() || item->IsWrapped() || item->IsSoulBound())
        return false;
    auto* proto = item->GetTemplate();
    return proto && proto->Quality == ITEM_QUALITY_POOR && proto->SellPrice && !proto->StartQuest
        && !proto->BagFamily && !QuestSupply(p, item->GetEntry()) && !p->HasQuestForItem(item->GetEntry());
}

inline bool Disposable(Player* p, Item* item)
{
    if (!PoorSaleCandidate(p, item))
        return false;
    auto* proto = item->GetTemplate();
    if (proto->Class == ITEM_CLASS_MISC)
        return proto->SubClass == ITEM_SUBCLASS_JUNK && proto->InventoryType == INVTYPE_NON_EQUIP;
    if (proto->Class != ITEM_CLASS_ARMOR || proto->InventoryType == INVTYPE_NON_EQUIP
        || proto->RequiredLevel > p->GetLevel())
        return false;
    return (proto->GetSkill() && !p->HasSkill(proto->GetSkill())) || OutclassedArmor(p, item, proto);
}

template<class Match>
inline Item* FindCarried(Player* p, Match match)
{
    for (uint8 i = INVENTORY_SLOT_ITEM_START; i < INVENTORY_SLOT_ITEM_END; ++i)
        if (auto* item = p->GetItemByPos(INVENTORY_SLOT_BAG_0, i); item && match(item))
            return item;
    for (uint8 i = INVENTORY_SLOT_BAG_START; i < INVENTORY_SLOT_BAG_END; ++i)
        if (auto* bag = p->GetBagByPos(i))
            for (uint32 j = 0; j < bag->GetBagSize(); ++j)
                if (auto* item = bag->GetItemByPos(j); item && match(item))
                    return item;
    return nullptr;
}

inline bool RedundantArmor(Player* p, Item* item)
{
    auto* proto = item->GetTemplate();
    if (!proto || proto->Class != ITEM_CLASS_ARMOR || proto->InventoryType == INVTYPE_NON_EQUIP
        || proto->RequiredLevel > p->GetLevel() || !PoorSaleCandidate(p, item) || !PlainArmor(item, proto))
        return false;

    // Leave an identical plain copy in at least as good a condition.
    auto retainsCopy = [item, proto](Item* other) {
        return other && other != item && other->GetEntry() == item->GetEntry()
            && !other->IsInTrade() && !other->IsWrapped() && PlainArmor(other, proto)
            && other->GetUInt32Value(ITEM_FIELD_DURABILITY) >= item->GetUInt32Value(ITEM_FIELD_DURABILITY);
    };
    auto slot = p->FindEquipSlot(proto, NULL_SLOT, true);
    return (slot < EQUIPMENT_SLOT_END && retainsCopy(p->GetItemByPos(INVENTORY_SLOT_BAG_0, slot)))
        || FindCarried(p, retainsCopy);
}

inline bool StandardBag(ItemTemplate const& proto)
{
    return proto.Class == ITEM_CLASS_CONTAINER && proto.SubClass == ITEM_SUBCLASS_CONTAINER
        && proto.InventoryType == INVTYPE_BAG && proto.ContainerSlots;
}

inline uint32 BagCapacity(Player* p, uint8 slot)
{
    auto* bag = p->GetBagByPos(slot);
    return !bag ? 0 : StandardBag(*bag->GetTemplate()) ? bag->GetBagSize() : MAX_BAG_SIZE;
}

inline uint8 BagUpgradeSlot(Player* p, uint32 size, uint8 sourceBag = NULL_BAG)
{
    uint8 target = NULL_SLOT;
    for (uint8 slot = INVENTORY_SLOT_BAG_START; slot < INVENTORY_SLOT_BAG_END; ++slot)
    {
        uint32 capacity = BagCapacity(p, slot);
        if (slot != sourceBag && capacity < size)
        {
            target = slot;
            size = capacity;
        }
    }
    return target;
}

struct CarriedBagUpgrade
{
    Item* item = nullptr;
    uint16 target = 0;
    uint32 gain = 0;
};

inline CarriedBagUpgrade FindBagUpgrade(Player* p, bool fromTarget)
{
    CarriedBagUpgrade best;
    FindCarried(p, [&](Item* item) {
        auto const* proto = item->GetTemplate();
        if (!StandardBag(*proto) || item->IsInTrade() || item->IsWrapped() || item->IsNotEmptyBag()
            || QuestSupply(p, item->GetEntry()) || p->HasQuestForItem(item->GetEntry()))
            return false;
        uint8 source = item->GetPos() >> 8;
        uint8 slot = BagUpgradeSlot(p, proto->ContainerSlots, fromTarget ? NULL_BAG : source);
        if (slot == NULL_SLOT || (fromTarget && slot != source))
            return false;
        uint32 gain = proto->ContainerSlots - BagCapacity(p, slot);
        uint16 dest = 0;
        if (gain > best.gain && p->CanEquipItem(slot, dest, item, BagCapacity(p, slot) != 0) == EQUIP_ERR_OK)
            best = {item, dest, gain};
        return false;
    });
    return best;
}

inline bool StageBagUpgrade(Player* p, Item* item)
{
    uint16 source = item->GetPos();
    uint8 sourceBag = source >> 8;
    uint16 staging = 0;
    auto consider = [&](uint8 bag, uint8 slot) {
        auto* occupant = p->GetItemByPos(bag, slot);
        ItemPosCountVec positions;
        bool swap = occupant != nullptr;
        if ((swap && (staging || occupant->IsInTrade() || occupant->IsBag()
                     || p->CanStoreItem(sourceBag, uint8(source), positions, occupant, true) != EQUIP_ERR_OK)))
            return false;
        positions.clear();
        if (p->CanStoreItem(bag, slot, positions, item, swap) != EQUIP_ERR_OK)
            return false;
        staging = (uint16(bag) << 8) | slot;
        return !swap;
    };
    auto move = [&] {
        auto guid = item->GetGUID();
        p->SwapItem(source, staging);
        auto* moved = p->GetItemByPos(staging);
        return moved && moved->GetGUID() == guid;
    };
    for (uint8 slot = INVENTORY_SLOT_ITEM_START; slot < INVENTORY_SLOT_ITEM_END; ++slot)
        if (consider(INVENTORY_SLOT_BAG_0, slot))
            return move();
    for (uint8 bag = INVENTORY_SLOT_BAG_START; bag < INVENTORY_SLOT_BAG_END; ++bag)
    {
        auto* container = p->GetBagByPos(bag);
        if (bag != sourceBag && container && StandardBag(*container->GetTemplate()))
            for (uint8 slot = 0; slot < container->GetBagSize(); ++slot)
                if (consider(bag, slot))
                    return move();
    }
    return staging && move();
}

inline bool EquipCarriedBag(Player* p)
{
    auto best = FindBagUpgrade(p, false);
    auto nested = FindBagUpgrade(p, true);
    if (nested.gain > best.gain && StageBagUpgrade(p, nested.item))
        best = nested;
    if (!best.item)
        return false;
    auto guid = best.item->GetGUID();
    uint32 entry = best.item->GetEntry(), before = NormalSpace(p);
    p->SwapItem(best.item->GetPos(), best.target);
    auto* equipped = p->GetItemByPos(best.target);
    if (!equipped || equipped->GetGUID() != guid || NormalSpace(p) <= before)
        return false;
    Record(p, "bag_equipped", entry, before, NormalSpace(p));
    return true;
}

inline uint32 MealCategory(ItemTemplate const& proto)
{
    if (proto.Class != ITEM_CLASS_CONSUMABLE || proto.SubClass != ITEM_SUBCLASS_FOOD)
        return 0;
    for (auto const& spell : proto.Spells)
        if (spell.SpellTrigger == ITEM_SPELLTRIGGER_ON_USE
            && (spell.SpellCategory == SPELL_CATEGORY_FOOD || spell.SpellCategory == SPELL_CATEGORY_DRINK))
            return spell.SpellCategory;
    return 0;
}

inline bool PlainFood(ItemTemplate const& proto)
{
    if (proto.ScriptId || MealCategory(proto) != SPELL_CATEGORY_FOOD)
        return false;
    bool restores = false;
    for (auto const& itemSpell : proto.Spells)
    {
        if (!itemSpell.SpellId)
            continue;
        auto const* spell = itemSpell.SpellId > 0 ? sSpellMgr->GetSpellInfo(itemSpell.SpellId) : nullptr;
        if (!spell || itemSpell.SpellTrigger != ITEM_SPELLTRIGGER_ON_USE)
            return false;
        for (auto const& effect : spell->Effects)
        {
            if (!effect.IsEffect())
                continue;
            if (effect.TriggerSpell || !effect.IsEffect(SPELL_EFFECT_APPLY_AURA)
                || effect.TargetA.GetTarget() != TARGET_UNIT_CASTER || uint32(effect.TargetB.GetTarget()) != 0
                || !(effect.IsAura(SPELL_AURA_MOD_REGEN) || effect.IsAura(SPELL_AURA_OBS_MOD_HEALTH)
                     || effect.IsAura(SPELL_AURA_PERIODIC_HEAL)))
                return false;
            restores = true;
        }
    }
    return restores;
}

inline bool SpellReagent(uint32 item)
{
    static auto const reagents = [] {
        std::unordered_set<uint32> result;
        for (uint32 id = 1; id < sSpellMgr->GetSpellInfoStoreSize(); ++id)
            if (auto const* spell = sSpellMgr->GetSpellInfo(id))
                for (int32 reagent : spell->Reagent)
                    if (reagent > 0)
                        result.insert(uint32(reagent));
        return result;
    }();
    return reagents.count(item);
}

inline bool Bandage(ItemTemplate const& proto)
{
    return proto.Class == ITEM_CLASS_CONSUMABLE && proto.SubClass == ITEM_SUBCLASS_BANDAGE;
}

inline bool SaleableSupply(Player* p, Item* item, ItemTemplate const& proto)
{
    return proto.SellPrice && !proto.StartQuest && !proto.BagFamily && !proto.ScriptId
        && !proto.IsConjuredConsumable() && !item->IsRefundable() && !item->IsSoulBound()
        && !QuestSupply(p, item->GetEntry()) && !p->HasQuestForItem(item->GetEntry()) && !SpellReagent(item->GetEntry());
}

struct CarriedSupply
{
    Item* item;
    uint32 category;
    bool usable;
};

inline constexpr uint32 FoodReserve = 8;
inline constexpr uint32 DrinkReserve = 20;
inline constexpr uint32 BandageReserve = 10;

inline bool SupplyReserveMet(Player* p, CarriedSupply const& surplus, std::vector<CarriedSupply> const& stock)
{
    auto const* proto = surplus.item->GetTemplate();
    if (!surplus.usable)
        return surplus.category == SPELL_CATEGORY_FOOD && proto->RequiredLevel > p->GetLevel() && PlainFood(*proto);
    uint32 portions = 0, same = 0;
    for (auto const& other : stock)
    {
        if (other.item == surplus.item || !other.usable || other.category != surplus.category)
            continue;
        if (other.item->GetTemplate()->RequiredLevel >= proto->RequiredLevel)
            portions += other.item->GetCount();
        if (other.item->GetEntry() == surplus.item->GetEntry())
            same += other.item->GetCount();
    }
    if (surplus.category == SPELL_CATEGORY_FOOD)
        return portions >= FoodReserve && (same || PlainFood(*proto));
    if (surplus.category == SPELL_CATEGORY_DRINK)
        return portions >= (p->GetMaxPower(POWER_MANA) ? DrinkReserve : 0);
    return portions >= BandageReserve;
}

inline Item* SurplusSupplies(Player* p)
{
    constexpr uint32 bandages = uint32(-1);
    std::vector<CarriedSupply> stock;
    FindCarried(p, [&](Item* item) {
        auto const* proto = item->GetTemplate();
        auto category = Bandage(*proto) ? bandages : MealCategory(*proto);
        if (category && !item->IsInTrade() && !item->IsWrapped() && !proto->IsConjuredConsumable())
            stock.push_back({item, category, p->CanUseItem(item) == EQUIP_ERR_OK});
        return false;
    });
    CarriedSupply const* surplus = nullptr;
    for (auto const& candidate : stock)
    {
        auto* item = candidate.item;
        auto const* proto = item->GetTemplate();
        if (!SupplyReserveMet(p, candidate, stock) || !SaleableSupply(p, item, *proto))
            continue;
        if (!surplus || std::tuple(candidate.usable, proto->RequiredLevel, item->GetCount())
                < std::tuple(surplus->usable, surplus->item->GetTemplate()->RequiredLevel, surplus->item->GetCount()))
            surplus = &candidate;
    }
    return surplus ? surplus->item : nullptr;
}

struct SupplyNeeds
{
    uint32 food = 0;
    uint32 drink = 0;
    uint32 healing = 0;
    uint8 bag = NULL_SLOT;
};

inline bool HealingDraught(ItemTemplate const& proto)
{
    if (proto.Class != ITEM_CLASS_CONSUMABLE || proto.SubClass != ITEM_SUBCLASS_POTION)
        return false;
    auto const* spell = sSpellMgr->GetSpellInfo(proto.Spells[0].SpellId);
    return spell && spell->IsPositive() && spell->HasEffect(SPELL_EFFECT_HEAL);
}

struct BagVisit
{
    uint32 city = 0;
    bool purchased = false;
};

inline BagVisit& UpdateBagVisit(Player* p, Member const& member)
{
    auto& visit = Local<BagVisit>(member);
    auto urban = [](uint32 id) {
        auto* area = sAreaTableStore.LookupEntry(id);
        return area && (area->flags & (AREA_FLAG_CAPITAL | AREA_FLAG_CITY | AREA_FLAG_SLAVE_CAPITAL));
    };
    uint32 city = urban(p->GetZoneId()) || urban(p->GetAreaId()) ? p->GetZoneId() : 0;
    if (visit.city != city)
        visit = {city, false};
    return visit;
}

// Check even trainers outside the loaded grid, including lessons still being saved for.
inline bool PendingCityLesson(Player* p, uint32 city)
{
    struct School { uint32 entry, map, phase, faction; float x, y, z; };
    static auto const schools = [] {
        std::vector<School> result;
        for (auto const& pair : sObjectMgr->GetAllCreatureData())
        {
            auto const& s = pair.second;
            auto* type = sObjectMgr->GetCreatureTemplate(s.id);
            if (type && (s.spawnMask & 1) && ((s.npcflag ? s.npcflag : type->npcflag) & UNIT_NPC_FLAG_TRAINER)
                && !((s.unit_flags ? s.unit_flags : type->unit_flags) & UNIT_FLAG_NOT_SELECTABLE))
                result.push_back({s.id, s.mapid, s.phaseMask, type->faction, s.posX, s.posY, s.posZ});
        }
        return result;
    }();
    auto* faction = p->GetFactionTemplateEntry();
    for (auto const& s : schools)
    {
        if (s.map != p->GetMapId() || !(s.phase & p->GetPhaseMask()))
            continue;
        auto* other = sFactionTemplateStore.LookupEntry(s.faction);
        if (other && faction && other->IsFriendlyTo(*faction) && TrainerLesson(p, s.entry, false)
            && p->GetMap()->GetZoneId(p->GetPhaseMask(), s.x, s.y, s.z) == city)
            return true;
    }
    return false;
}

constexpr uint32 CityBagSize = 8;

inline SupplyNeeds CheckSupplies(Player* p)
{
    SupplyNeeds needs;
    if (auto* member = Find(p))
    {
        auto& visit = UpdateBagVisit(p, *member);
        if (visit.city && !visit.purchased && NormalSpace(p) <= 5)
            needs.bag = BagUpgradeSlot(p, CityBagSize);
    }
    FindCarried(p, [&](Item* item) {
        if (item->IsInTrade() || p->CanUseItem(item->GetTemplate()) != EQUIP_ERR_OK)
            return false;
        if (HealingDraught(*item->GetTemplate()))
            needs.healing += item->GetCount();
        switch (MealCategory(*item->GetTemplate()))
        {
            case SPELL_CATEGORY_FOOD: needs.food += item->GetCount(); break;
            case SPELL_CATEGORY_DRINK: needs.drink += item->GetCount(); break;
        }
        return false;
    });
    needs.food = needs.food < 4 ? FoodReserve - needs.food : 0;
    needs.healing = needs.healing || NormalSpace(p) <= 2 ? 0 : 1;
    needs.drink = p->GetMaxPower(POWER_MANA) && needs.drink < DrinkReserve ? DrinkReserve - needs.drink : 0;
    return needs;
}

struct SupplyOffer
{
    uint32 entry = 0, slot = 0, size = 0, price = 0, priority = 0;
    uint8 count = 0, equipSlot = NULL_SLOT;
};

inline uint32 SupplyBudget(Player* p)
{
    uint32 money = p->GetMoney(), reserve = 20 + 5 * p->GetLevel();
    return money > reserve ? money - reserve : 0;
}

inline SupplyOffer PriceBag(Player* p, ItemTemplate const& proto, uint32 budget)
{
    if (!StandardBag(proto) || proto.ContainerSlots != CityBagSize || proto.StartQuest
        || proto.BuyCount != 1 || proto.BuyPrice <= 0 || uint32(proto.BuyPrice) > budget / 4)
        return {};
    uint8 slot = BagUpgradeSlot(p, proto.ContainerSlots);
    if (slot == NULL_SLOT)
        return {};
    uint32 capacity = BagCapacity(p, slot);
    uint16 dest = 0;
    if (p->CanEquipNewItem(slot, dest, proto.ItemId, capacity != 0) != EQUIP_ERR_OK)
        return {};
    ItemPosCountVec storage;
    if (capacity && p->CanStoreNewItem(NULL_BAG, NULL_SLOT, storage, proto.ItemId, 1) != EQUIP_ERR_OK)
        return {};
    return {proto.ItemId, 0, proto.ContainerSlots - capacity, uint32(proto.BuyPrice),
            1u, 1, uint8(capacity ? NULL_SLOT : slot)};
}

inline SupplyOffer PriceSupply(Player* p, ItemTemplate const& proto, SupplyNeeds const& needs, uint32 budget)
{
    if (needs.bag != NULL_SLOT && StandardBag(proto))
        return PriceBag(p, proto, budget);
    if (!proto.BuyCount || proto.BuyPrice <= 0 || uint32(proto.BuyPrice) > budget || proto.StartQuest)
        return {};
    auto price = uint32(proto.BuyPrice);
    if (needs.healing && proto.BuyCount == 1 && HealingDraught(proto) && p->CanUseItem(&proto) == EQUIP_ERR_OK)
    {
        ItemPosCountVec slots;
        if (p->CanStoreNewItem(NULL_BAG, NULL_SLOT, slots, proto.ItemId, 1) == EQUIP_ERR_OK)
            return {proto.ItemId, 0, 1u + proto.RequiredLevel, price, 4u, 1, NULL_SLOT};
    }
    auto category = MealCategory(proto);
    uint32 target = category == SPELL_CATEGORY_DRINK ? needs.drink : category == SPELL_CATEGORY_FOOD ? needs.food : 0;
    if (!target || p->CanUseItem(&proto) != EQUIP_ERR_OK)
        return {};
    uint32 bundles = std::min(target / proto.BuyCount, budget / price);
    ItemPosCountVec slots;
    while (bundles && p->CanStoreNewItem(NULL_BAG, NULL_SLOT, slots, proto.ItemId,
                                         bundles * proto.BuyCount) != EQUIP_ERR_OK)
    {
        slots.clear();
        --bundles;
    }
    if (!bundles)
        return {};
    return {proto.ItemId, 0, proto.BuyCount, price, category == SPELL_CATEGORY_DRINK ? 3u : 2u,
            uint8(bundles), NULL_SLOT};
}

inline bool BuySupplies(Player* p, Creature* vendor, SupplyNeeds const& needs)
{
    uint32 budget = SupplyBudget(p), money = p->GetMoney();
    auto const* items = vendor->GetVendorItems();
    if (!budget || !items || p->GetSession()->GetCurrentVendor()
        || !p->GetNPCIfCanInteractWith(vendor->GetGUID(), UNIT_NPC_FLAG_VENDOR))
        return false;
    SupplyOffer best;
    for (uint32 i = 0; i < items->GetItemCount(); ++i)
    {
        auto const* listed = items->GetItem(i);
        auto const* proto = listed && !listed->ExtendedCost ? sObjectMgr->GetItemTemplate(listed->item) : nullptr;
        if (!proto || QuestSupply(p, proto->ItemId))
            continue;
        auto offer = PriceSupply(p, *proto, needs, budget);
        if (!offer.entry || (listed->maxcount && vendor->GetVendorItemCurrentCount(listed) < offer.count * proto->BuyCount))
            continue;
        if (offer.priority > best.priority || (offer.priority == best.priority
            && uint64(offer.price) * best.size < uint64(best.price) * offer.size))
        {
            best = offer;
            best.slot = i;
        }
    }
    if (!best.entry)
        return false;
    bool buyingBag = StandardBag(*sObjectMgr->GetItemTemplate(best.entry));
    BagVisit* visit = nullptr;
    if (buyingBag)
    {
        auto* member = Find(p);
        if (!member)
            return false;
        visit = &UpdateBagVisit(p, *member);
        if (!visit->city || visit->purchased || PendingCityLesson(p, visit->city))
            return false;
    }
    uint32 prior = p->GetItemCount(best.entry), space = NormalSpace(p);
    uint8 bag = best.equipSlot == NULL_SLOT ? NULL_BAG : INVENTORY_SLOT_BAG_0;
    if (p->isMoving())
        p->StopMoving();
    p->BuyItemFromVendorSlot(vendor->GetGUID(), best.slot, best.entry, best.count, bag, best.equipSlot);
    auto* equipped = best.equipSlot == NULL_SLOT ? nullptr : p->GetItemByPos(bag, best.equipSlot);
    bool received = best.equipSlot == NULL_SLOT ? p->GetItemCount(best.entry) > prior
                                                : equipped && equipped->GetEntry() == best.entry
                                                    && NormalSpace(p) > space;
    bool bought = p->GetMoney() < money && received;
    Record(p, bought ? "supplies_bought" : "purchase_unconfirmed", best.entry, money, p->GetMoney());
    if (visit && p->GetMoney() < money)
    {
        visit->purchased = true; // Do not retry an unconfirmed charge.
        if (bought && best.equipSlot == NULL_SLOT)
            EquipCarriedBag(p);
    }
    return true; // at most one purchase attempt per service check
}

inline bool SellStack(Player* p, Creature* shop, Item* item)
{
    auto guid = item->GetGUID();
    uint32 id = item->GetEntry(), money = p->GetMoney(), space = NormalSpace(p);
    WorldPacket packet(CMSG_SELL_ITEM);
    packet << shop->GetGUID() << guid << item->GetCount();
    WorldPackets::Item::SellItem sale(std::move(packet));
    sale.Read();
    p->GetSession()->HandleSellItemOpcode(sale);
    bool sold = p->GetMoney() > money && NormalSpace(p) > space && !p->GetItemByGuid(guid);
    Record(p, sold ? "sold" : "sale_unconfirmed", id, money, p->GetMoney());
    return sold;
}

struct Merchant
{
    uint32 entry, map, phase, faction, spawn, grid;
    Position position;
};

// Non-owning pointers to grid creatures are valid only during a single scan.
// Keep spawn coordinates, then require a live friendly NPC before any sale.
inline std::vector<Merchant> const& Shops()
{
    static auto const shops = [] {
        std::vector<Merchant> result;
        for (auto const& pair : sObjectMgr->GetAllCreatureData())
        {
            auto const& spawn = pair.second;
            auto* type = sObjectMgr->GetCreatureTemplate(spawn.id);
            if (!type || !((spawn.npcflag ? spawn.npcflag : type->npcflag) & UNIT_NPC_FLAG_VENDOR)
                || ((spawn.unit_flags ? spawn.unit_flags : type->unit_flags) & UNIT_FLAG_NOT_SELECTABLE)
                || (type->flags_extra & CREATURE_FLAG_EXTRA_NO_SELL_VENDOR) || !(spawn.spawnMask & 1))
                continue;
            auto grid = Acore::ComputeGridCoord(spawn.posX, spawn.posY);
            result.push_back({spawn.id, spawn.mapid, spawn.phaseMask, type->faction, pair.first, grid.GetId(),
                              Position(spawn.posX, spawn.posY, spawn.posZ)});
        }
        return result;
    }();
    return shops;
}

inline bool SelectShop(Player* p, Journey& trip, bool nearbyOnly)
{
    auto near = Watch(p, 80.f);
    auto* faction = p->GetFactionTemplateEntry();
    auto now = std::time(nullptr);
    float best = nearbyOnly ? 35.f : 1800.f;
    for (auto const& spot : Shops())
    {
        if (spot.map != p->GetMapId() || !(spot.phase & p->GetPhaseMask())
            || trip.SkipShop(spot.map, spot.spawn, now))
            continue;
        float d = p->GetExactDist(spot.position);
        if (d >= best || !sObjectMgr->GetGridObjectGuids(spot.map, 0, spot.grid).creatures.count(spot.spawn))
            continue;
        auto const* other = sFactionTemplateStore.LookupEntry(spot.faction);
        if (!faction || !other || !other->IsFriendlyTo(*faction))
            continue;
        auto const& v = spot.position;
        if (trip.DestinationBlocked(p, {v.GetPositionX(), v.GetPositionY(), v.GetPositionZ()}))
            continue;
        float cost = d + TravelCost(p, {v.GetPositionX(), v.GetPositionY(), v.GetPositionZ()}, near);
        if (cost < best)
        {
            best = cost;
            trip.shop = spot.position;
            trip.vendor = spot.entry;
            trip.vendorSpawn = spot.spawn;
            trip.vendorMap = spot.map;
        }
    }
    if (!trip.vendor)
    {
        trip.retry = std::time(nullptr) + 60;
        return false;
    }
    trip.progress = now;
    trip.routeSample = p->GetPosition();
    trip.shopSales = 0;
    trip.shopSuspended = 0;
    trip.shopPathRemaining = LocalRouteRemaining(p, trip.shop);
    trip.deadline = trip.progress + 60 + uint32(best / 2.f);
    trip.remaining = p->GetExactDist(trip.shop);
    Record(p, "plan_vendor", trip.vendor, NormalSpace(p), uint32(trip.remaining));
    return true;
}

// Long-distance travel can finish outside interaction range or around
// a corner. Hand the last leg to the same checked spline as a detour.
inline float ShopLeg(Player* p, Neighbors const& near, Movement::PointsArray& plan, G3D::Vector3 end)
{
    plan.assign(1, LocationOf(p));
    if (!AppendLeg(p, plan, end) || plan.size() < 2)
        return 0;
    float length = 0;
    for (size_t i = 1; i < plan.size(); ++i)
        length += std::sqrt((plan[i] - plan[i-1]).squaredLength());
    if (length > 80.f || Additional(p, near, plan))
        return 0;
    return length;
}

inline float ShopEntrance(Player* p, Creature* npc, Neighbors const& near, Movement::PointsArray& plan)
{
    // The near side of a stall can face a wall or a steep bank. Try the
    // actual NPC position and other approach angles on the same floor.
    float x, y, z;
    npc->GetContactPoint(p, x, y, z, 1.f);
    if (float d = ShopLeg(p, near, plan, {x, y, z}))
        return d;
    auto center = LocationOf(npc);
    if (float d = ShopLeg(p, near, plan, center))
        return d;
    float distance = p->GetExactDist(npc);
    for (float radius : {3.f, 15.f})
    {
        if (radius + 6.f > distance)
            break; // every intermediate stop must bring us closer
        for (int i : {1, -1, 2, -2, 3, -3, 4})
        {
            float angle = npc->GetAngle(p) + i * .78539816f;
            x = center.x + radius * std::cos(angle);
            y = center.y + radius * std::sin(angle);
            z = p->GetMap()->GetHeight(x, y, center.z + 5.f, true, 10.f);
            if (!std::isfinite(z) || std::abs(z - center.z) > 4.f
                || !npc->IsWithinLOS(x, y, z + 1.f))
                continue;
            if (float d = ShopLeg(p, near, plan, {x, y, z}))
                return d;
        }
    }
    return 0;
}

inline bool ApproachShop(Player* p, Creature* npc)
{
    if (p->IsWithinDistInMap(npc, 2.f))
        return false;
    auto near = Watch(p, 110.f);
    if (p->IsWithinDistInMap(npc, 32.f) && Approach(p, npc, near))
        return true;
    Movement::PointsArray plan;
    float length = ShopEntrance(p, npc, near, plan);
    if (!length)
    {
        Record(p, "shop_no_path", npc->GetEntry(), uint32(p->GetExactDist(npc)), uint32(near.size()));
        return false;
    }
    auto& t = Local<Trail>(*Find(p));
    t.moving = 20000;
    t.check = 250;
    p->GetMotionMaster()->MoveSplinePath(&plan);
    Record(p, "shop_path", npc->GetEntry(), uint32(plan.size()), uint32(length));
    return true;
}

inline bool PermanentlyIncompatible(Player* p, Item* item)
{
    auto* proto = item->GetTemplate();
    if (!(proto->AllowableClass & p->getClassMask()) || !(proto->AllowableRace & p->getRaceMask()))
        return true;
    // The template overload does not check the actual armor proficiency.
    // A learnable skill (including mail/plate later) is not a disqualification.
    auto skill = proto->GetSkill();
    return skill && !p->HasSkill(skill) && !GetSkillRaceClassInfo(skill, p->getRace(), p->getClass())
        && !(p->GetArmorProficiency() & (1u << proto->SubClass))
        && p->CanUseItem(item) != EQUIP_ERR_OK;
}

inline bool SpareArmor(Player* p, Item* item)
{
    auto* proto = item->GetTemplate();
    if (proto->Class != ITEM_CLASS_ARMOR || proto->Quality < ITEM_QUALITY_NORMAL
        || proto->Quality > ITEM_QUALITY_RARE || !proto->SellPrice || proto->StartQuest
        || proto->InventoryType == INVTYPE_NON_EQUIP || proto->Bonding >= BIND_QUEST_ITEM
        || (proto->Flags & ITEM_FLAG_IS_BOUND_TO_ACCOUNT)
        || proto->BagFamily || proto->ScriptId || proto->ItemSet || proto->ScalingStatDistribution
        || proto->InventoryType == INVTYPE_TABARD || proto->InventoryType == INVTYPE_BODY || item->IsInTrade()
        || item->IsWrapped() || item->IsRefundable() || QuestSupply(p, proto->ItemId)
        || p->HasQuestForItem(proto->ItemId) || SpellReagent(proto->ItemId)
        || (proto->DisenchantID && (p->HasSkill(SKILL_ENCHANTING) || p->HasSpell(13262))))
        return false;
    // Random-property rolls are intrinsic. Preserve player enchants and gems.
    for (uint8 i = 0; i < MAX_INSPECTED_ENCHANTMENT_SLOT; ++i)
        if (item->GetEnchantmentId(EnchantmentSlot(i)))
            return false;
    if (PermanentlyIncompatible(p, item))
        return true;
    return proto->Quality == ITEM_QUALITY_NORMAL && proto->RequiredLevel <= p->GetLevel()
        && OutclassedArmor(p, item, proto);
}

inline Item* SupplySale(Player* p, uint32 space)
{
    if (auto* item = FindCarried(p, [p](Item* item) { return Disposable(p, item); }))
        return item;
    if (auto* item = SurplusSupplies(p))
        return item;
    return FindCarried(p, [p, space](Item* item) {
        return SpareArmor(p, item) || (space <= 2 && RedundantArmor(p, item));
    });
}

inline bool MergeableStack(Item* item)
{
    return item->GetCount() < item->GetTemplate()->GetMaxStackSize() && !item->IsInTrade()
        && !item->IsRefundable() && !item->IsWrapped() && !item->IsSoulBound()
        && !item->GetUInt32Value(ITEM_FIELD_DURATION) && !item->GetItemRandomPropertyId();
}

inline bool CompactCarriedStacks(Player* p)
{
    std::unordered_multimap<uint32, Item*> stacks;
    Item* destination = nullptr;
    auto* source = FindCarried(p, [&](Item* item) {
        if (!MergeableStack(item))
            return false;
        auto const& [first, last] = stacks.equal_range(item->GetEntry());
        for (auto it = first; it != last; ++it)
        {
            auto* other = it->second;
            if (item->GetCount() + other->GetCount() > item->GetTemplate()->GetMaxStackSize()
                || item->GetUInt32Value(ITEM_FIELD_FLAGS) != other->GetUInt32Value(ITEM_FIELD_FLAGS))
                continue;
            ItemPosCountVec positions;
            uint16 target = other->GetPos();
            if (p->CanStoreItem(target >> 8, uint8(target), positions, item, false) == EQUIP_ERR_OK
                && positions.size() == 1 && positions.front().pos == target)
            {
                destination = other;
                return true;
            }
        }
        stacks.emplace(item->GetEntry(), item);
        return false;
    });
    if (!source)
        return false;
    uint32 entry = source->GetEntry(), before = NormalSpace(p), count = p->GetItemCount(entry);
    p->SwapItem(source->GetPos(), destination->GetPos());
    uint32 after = NormalSpace(p);
    if (after <= before || p->GetItemCount(entry) != count)
        return false;
    Record(p, "supply_stacks_merged", entry, before, after);
    return true;
}

inline void FinishShop(Player* p, PlayerbotAI* ai, Journey& trip, std::time_t now)
{
    if (trip.vendor)
    {
        Record(p, trip.shopSales ? "shop_done" : "shop_no_saleable", trip.vendor, trip.shopSales, NormalSpace(p));
        if (trip.shopSales)
            trip.vendorFailures = 0;
        ai->rpgInfo.ChangeToIdle();
        trip.vendor = 0;
    }
    trip.retry = now + 60;
}

struct InventoryPressure
{
    uint32 rewardSlots = 0;
    bool turnInNow = false;
};

inline InventoryPressure ReviewInventory(Player* p, NewRpgInfo const& info, Journey const& trip, QuestTravel const& travel)
{
    InventoryPressure pressure;
    for (auto* giver : NearbyQuestGivers(p))
    {
        if (trip.SkipGiver(giver->GetGUID()) || info.ignoredQuestGivers.count(giver->GetGUID())
            || !p->CanInteractWithQuestGiver(giver))
            continue;
        auto bounds = giver->ToCreature() ? sObjectMgr->GetCreatureQuestInvolvedRelationBounds(giver->GetEntry())
                                          : sObjectMgr->GetGOQuestInvolvedRelationBounds(giver->GetEntry());
        for (auto it = bounds.first; it != bounds.second; ++it)
        {
            if (p->GetQuestStatus(it->second) != QUEST_STATUS_COMPLETE || travel.RewardCooling(p, it->second))
                continue;
            if (auto const* quest = sObjectMgr->GetQuestTemplate(it->second))
            {
                if (AvailableReward(p, *quest))
                    pressure.turnInNow = true;
                else
                    pressure.rewardSlots = std::max(pressure.rewardSlots, RewardSpace(p, *quest));
            }
        }
    }
    return pressure;
}

inline Creature* ResolveShop(Player* p, Journey const& trip)
{
    auto const loaded = p->GetMap()->GetCreatureBySpawnIdStore().equal_range(trip.vendorSpawn);
    for (auto it = loaded.first; it != loaded.second; ++it)
    {
        auto* npc = it->second;
        if (npc->IsInWorld() && npc->IsAlive() && (npc->GetPhaseMask() & p->GetPhaseMask())
            && npc->IsFriendlyTo(p) && npc->HasNpcFlag(UNIT_NPC_FLAG_VENDOR))
            return npc;
    }
    return nullptr;
}

inline bool ShopProgress(Player* p, Journey& trip, float distance)
{
    if (p->GetExactDist(trip.routeSample) < 2.f)
        return false;
    trip.routeSample = p->GetPosition();
    auto path = LocalRouteRemaining(p, trip.shop);
    bool improved = path && trip.shopPathRemaining ? *path + 4.f < *trip.shopPathRemaining
                                                  : distance + 5.f < trip.remaining;
    if (path && (!trip.shopPathRemaining || improved))
        trip.shopPathRemaining = path;
    if (improved)
        trip.remaining = std::min(trip.remaining, distance);
    return improved;
}

// Return true only while the server is doing a transaction or a local approach.
// Longer travel belongs to the normal goal follower and its safety checks.
inline bool Restock(Player* p, PlayerbotAI* ai, Journey& trip, uint32& next)
{
    auto now = std::time(nullptr);
    uint32 space = NormalSpace(p);
    if (trip.vendor && trip.vendorMap != p->GetMapId())
    {
        trip.vendor = 0;
        return false;
    }
    if (!trip.vendor && (space > 6 || trip.retry > now))
        return false;
    InventoryPressure pressure;
    if (!trip.vendor)
        if (auto* member = Find(p))
            pressure = ReviewInventory(p, ai->rpgInfo, trip, Local<QuestTravel>(*member));
    if (pressure.turnInNow)
        return false;
    bool urgent = space <= 2 || pressure.rewardSlots;
    if (!trip.vendor && !urgent && space > 4)
        return false;
    if (CompactCarriedStacks(p))
        return true;
    Item* junk = SupplySale(p, space);
    if (!junk)
    {
        if (!space)
            Record(p, "supply_no_saleable");
        FinishShop(p, ai, trip, now);
        return false;
    }
    if (!trip.vendor)
    {
        if (!SelectShop(p, trip, !urgent))
            return false;
        // A new merchant trip owns a fresh movement attempt. Discard the
        // preceding task's movement timers, but retain local risk history.
        ai->rpgInfo.SetMoveFarTo(WorldPosition());
        ai->SetNextCheckDelay(0);
    }
    if (trip.shopSuspended)
    {
        auto interrupted = std::max(std::time_t{0}, now - trip.shopSuspended);
        trip.progress += interrupted;
        trip.deadline += interrupted;
        trip.shopSuspended = 0;
    }
    float d = p->GetExactDist(trip.shop);
    if (ShopProgress(p, trip, d))
        trip.progress = now;
    if (now - trip.progress > 45 || now > trip.deadline)
    {
        trip.CancelShop(p);
        ai->rpgInfo.ChangeToIdle();
        return false;
    }
    if (d < 55.f)
    {
        auto* npc = ResolveShop(p, trip);
        if (npc && p->IsWithinDistInMap(npc, 60.f))
        {
            if (p->GetNPCIfCanInteractWith(npc->GetGUID(), UNIT_NPC_FLAG_VENDOR))
            {
                if (p->isMoving())
                    p->StopMoving();
                if (!trip.shopSales)
                    Record(p, "shop_contact", trip.vendor, trip.vendorSpawn);
                if (SellStack(p, npc, junk))
                {
                    ++trip.shopSales;
                    trip.vendorFailures = 0;
                    trip.progress = now;
                    trip.deadline = std::max(trip.deadline, now + 30);
                }
                else
                {
                    trip.CancelShop(p, Journey::ShopFailure::Sale);
                    ai->rpgInfo.ChangeToIdle();
                }
                next = 300;
                return true;
            }
            if (ApproachShop(p, npc))
                return true;
            if (p->GetExactDist(npc) > 6.f)
                trip.RememberBlock(p, p->GetAngle(npc));
            trip.CancelShop(p);
            ai->rpgInfo.ChangeToIdle();
            return false;
        }
        else if (d < 14.f)
        {
            trip.CancelShop(p, Journey::ShopFailure::Missing);
            ai->rpgInfo.ChangeToIdle();
            return false;
        }
    }
    auto& info = ai->rpgInfo;
    auto* goal = std::get_if<NewRpgInfo::GoCamp>(&info.data);
    if (!goal || goal->pos.GetExactDist(trip.shop) > 1.f)
        info.ChangeToGoCamp(WorldPosition(p->GetMapId(), trip.shop.GetPositionX(), trip.shop.GetPositionY(), trip.shop.GetPositionZ()));
    return false;
}
}
