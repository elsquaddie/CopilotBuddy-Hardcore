#pragma once
#include "Camp.h"
#include "Field.h"
#include "Retreat.h"
#include "Bag.h"
#include "DBCStores.h"
#include "ItemPackets.h"
#include "NewRpgInfo.h"
#include "PlayerbotAI.h"
#include "QuestDef.h"
#include "WorldSession.h"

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

inline bool Disposable(Player* p, Item* item)
{
    if (!item || item->IsInTrade() || item->IsRefundable() || item->IsWrapped() || item->IsSoulBound())
        return false;
    auto* proto = item->GetTemplate();
    return proto && proto->Quality == ITEM_QUALITY_POOR && proto->Class == ITEM_CLASS_MISC
        && proto->SubClass == ITEM_SUBCLASS_JUNK && proto->InventoryType == INVTYPE_NON_EQUIP
        && proto->SellPrice && !proto->StartQuest && !proto->BagFamily
        && !QuestSupply(p, item->GetEntry()) && !p->HasQuestForItem(item->GetEntry());
}

inline Item* NextJunk(Player* p)
{
    for (uint8 i = INVENTORY_SLOT_ITEM_START; i < INVENTORY_SLOT_ITEM_END; ++i)
        if (auto* item = p->GetItemByPos(INVENTORY_SLOT_BAG_0, i); Disposable(p, item))
            return item;
    for (uint8 i = INVENTORY_SLOT_BAG_START; i < INVENTORY_SLOT_BAG_END; ++i)
        if (auto* bag = p->GetBagByPos(i))
            for (uint32 j = 0; j < bag->GetBagSize(); ++j)
                if (auto* item = bag->GetItemByPos(j); Disposable(p, item))
                    return item;
    return nullptr;
}

inline bool SellStack(Player* p, Creature* shop, Item* item)
{
    auto guid = item->GetGUID();
    uint32 id = item->GetEntry(), money = p->GetMoney(), space = p->GetFreeInventorySpace();
    WorldPacket packet(CMSG_SELL_ITEM);
    packet << shop->GetGUID() << guid << item->GetCount();
    WorldPackets::Item::SellItem sale(std::move(packet));
    sale.Read();
    p->GetSession()->HandleSellItemOpcode(sale);
    bool sold = p->GetMoney() > money && p->GetFreeInventorySpace() > space && !p->GetItemByGuid(guid);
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

inline bool SelectShop(Player* p, Journey& trip)
{
    auto near = Watch(p, 80.f);
    auto* faction = p->GetFactionTemplateEntry();
    float best = 1800.f;
    for (auto const& spot : Shops())
    {
        if (spot.map != p->GetMapId() || !(spot.phase & p->GetPhaseMask())
            || (spot.entry == trip.missed && std::time(nullptr) < trip.rediscover))
            continue;
        float d = p->GetExactDist(spot.position);
        if (d >= best || !sObjectMgr->GetGridObjectGuids(spot.map, 0, spot.grid).creatures.count(spot.spawn))
            continue;
        auto const* other = sFactionTemplateStore.LookupEntry(spot.faction);
        if (!faction || !other || !other->IsFriendlyTo(*faction))
            continue;
        auto const& v = spot.position;
        if (trip.Blocked(p, v.GetPositionX(), v.GetPositionY()))
            continue;
        float cost = d + TravelCost(p, {v.GetPositionX(), v.GetPositionY(), v.GetPositionZ()}, near);
        if (cost < best)
        {
            best = cost;
            trip.shop = spot.position;
            trip.vendor = spot.entry;
        }
    }
    if (!trip.vendor)
    {
        trip.retry = std::time(nullptr) + 60;
        return false;
    }
    trip.progress = std::time(nullptr);
    trip.checkpoint = p->GetPosition();
    trip.deadline = trip.progress + 60 + uint32(best / 2.f);
    trip.remaining = p->GetExactDist(trip.shop);
    Record(p, "plan_vendor", trip.vendor, p->GetFreeInventorySpace(), uint32(trip.remaining));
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

// Return true only while the server is doing a transaction or a local approach.
// Longer travel belongs to the normal goal follower and its safety checks.
inline bool Restock(Player* p, PlayerbotAI* ai, Journey& trip, uint32& next)
{
    auto now = std::time(nullptr);
    if (!trip.vendor && (p->GetFreeInventorySpace() > 2 || trip.retry > now))
        return false;
    Item* junk = NextJunk(p);
    if (!junk)
    {
        if (trip.vendor)
        {
            Record(p, "shop_done", trip.vendor, 0, p->GetFreeInventorySpace());
            ai->rpgInfo.ChangeToIdle();
            trip.vendor = 0;
        }
        trip.retry = now + 20;
        return false;
    }
    if (!trip.vendor && !SelectShop(p, trip))
        return false;
    float d = p->GetExactDist(trip.shop);
    if (d + 5.f < trip.remaining || p->GetExactDist(trip.checkpoint) > 65.f)
    {
        trip.remaining = std::min(trip.remaining, d);
        trip.checkpoint = p->GetPosition();
        trip.progress = now;
    }
    if (now - trip.progress > 45 || now > trip.deadline)
    {
        trip.CancelShop(p);
        ai->rpgInfo.ChangeToIdle();
        return false;
    }
    if (d < 55.f)
    {
        auto* npc = p->FindNearestCreature(trip.vendor, 60.f, true);
        if (npc && npc->IsFriendlyTo(p) && npc->HasNpcFlag(UNIT_NPC_FLAG_VENDOR))
        {
            if (p->GetNPCIfCanInteractWith(npc->GetGUID(), UNIT_NPC_FLAG_VENDOR))
            {
                if (p->isMoving())
                    p->StopMoving();
                if (!SellStack(p, npc, junk))
                {
                    trip.CancelShop(p);
                    ai->rpgInfo.ChangeToIdle();
                }
                next = 300;
                return true;
            }
            if (ApproachShop(p, npc))
                return true;
        }
        else if (d < 14.f)
        {
            trip.CancelShop(p);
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
