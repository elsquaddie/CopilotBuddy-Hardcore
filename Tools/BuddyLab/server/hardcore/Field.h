#pragma once
#include "Hardcore.h"
#include "Bag.h"
#include "Survival.h"
#include "Creature.h"
#include "GridNotifiersImpl.h"
#include "CellImpl.h"
#include "PathGenerator.h"
#include "MoveSpline.h"
#include "ItemTemplate.h"
#include "ObjectMgr.h"
#include "QuestDef.h"
#include "GameObject.h"
#include "Formulas.h"
#include "ConditionMgr.h"
#include "SpellMgr.h"
#include <array>
#include <unordered_map>
#include <vector>
#include <list>
#include <optional>

namespace BuddyHardcore
{
constexpr int32 PlannedTurnIn = -2;

// An empty herb or ammunition slot cannot hold an ordinary quest reward.
inline uint32 NormalSpace(Player* p)
{
    uint32 space = 0;
    for (uint8 slot = INVENTORY_SLOT_ITEM_START; slot < INVENTORY_SLOT_ITEM_END; ++slot)
        space += p->GetItemByPos(INVENTORY_SLOT_BAG_0, slot) == nullptr;
    for (uint8 slot = INVENTORY_SLOT_BAG_START; slot < INVENTORY_SLOT_BAG_END; ++slot)
        if (auto* bag = p->GetBagByPos(slot); bag && bag->GetTemplate()->Class == ITEM_CLASS_CONTAINER
            && bag->GetTemplate()->SubClass == ITEM_SUBCLASS_CONTAINER)
            space += bag->GetFreeSlots();
    return space;
}

inline std::vector<WorldObject*> NearbyQuestGivers(Player* p)
{
    constexpr float radius = 65.f;
    std::vector<WorldObject*> nearby;
    auto npc = [p](Creature* c) {
        return c->IsAlive() && c->IsFriendlyTo(p) && c->HasNpcFlag(UNIT_NPC_FLAG_QUESTGIVER)
            && p->IsWithinDistInMap(c, radius);
    };
    Acore::CreatureListSearcher<decltype(npc)> creatureSearch(p, nearby, npc);
    Cell::VisitObjects(p, creatureSearch, radius);
    auto object = [p](GameObject* go) {
        return go->isSpawned() && go->GetGoType() == GAMEOBJECT_TYPE_QUESTGIVER
            && !go->HasGameObjectFlag(GO_FLAG_NOT_SELECTABLE) && p->IsWithinDistInMap(go, radius);
    };
    Acore::GameObjectListSearcher<decltype(object)> objectSearch(p, nearby, object);
    Cell::VisitObjects(p, objectSearch, radius);
    return nearby;
}

// The progress observer atomically publishes prior contact and death points.
// Refresh a thread-local snapshot at most once every five seconds.
inline std::vector<Hazard> const& History()
{
    static thread_local std::vector<Hazard> marks;
    static thread_local std::time_t refresh = 0;
    auto now = std::time(nullptr);
    if (now >= refresh)
    {
        refresh = now + 5;
        std::ifstream src(std::string(Root) + "risk.tsv");
        if (src)
        {
            std::vector<Hazard> fresh;
            Hazard mark{};
            while (src >> mark.owner >> mark.map >> mark.x >> mark.y >> mark.z >> mark.level >> mark.peak)
                fresh.push_back(mark);
            if (src.eof())
                marks.swap(fresh);
        }
    }
    return marks;
}

inline float Exposure(Player* p, float x, float y, float z)
{
    float score = 0;
    for (auto const& mark : History())
        score = std::max(score, mark.Cost(p->GetMapId(), x, y, z, p->GetLevel()));
    return score;
}

inline float Crossing(Player* p, G3D::Vector3 const& a, G3D::Vector3 const& b)
{
    float score = 0;
    for (auto const& mark : History())
        score = std::max(score, mark.Along(p->GetMapId(), a.x, a.y, a.z, b.x, b.y, b.z, p->GetLevel()));
    return score;
}

using Neighbors = std::list<Creature*>;

inline Neighbors Watch(Player* p, float radius)
{
    Neighbors near;
    auto check = [p, radius](Creature* c) {
        return c->IsAlive() && !c->IsCivilian() && !c->IsImmuneToPC() && !c->IsNeutralToAll()
            && c->IsHostileTo(p) && c->GetVictim() != p && p->IsWithinDistInMap(c, radius)
            && !p->getAttackers().count(c);
    };
    Acore::CreatureListSearcher<decltype(check)> search(p, near, check);
    Cell::VisitObjects(p, search, radius);
    return near;
}

// Test the whole segment, including the approach between sparse navmesh points.
inline float SegmentDistance(G3D::Vector3 center, G3D::Vector3 a, G3D::Vector3 b)
{
    auto line = b - a;
    float u = std::clamp((center - a).dot(line) / std::max(.01f, line.dot(line)), 0.f, 1.f);
    auto offset = center - (a + line * u);
    return std::sqrt(offset.dot(offset));
}

inline G3D::Vector3 LocationOf(WorldObject const* unit)
{
    return {unit->GetPositionX(), unit->GetPositionY(), unit->GetPositionZ()};
}

inline float Clearance(Player* p, Creature* c, G3D::Vector3 a, G3D::Vector3 b)
{
    return SegmentDistance(LocationOf(c), a, b) - c->GetAggroRange(p);
}

inline G3D::Vector3 PatrolLead(Creature* mob, G3D::Vector3 here, float seconds, float limit)
{
    auto const* path = mob->movespline;
    if (!mob->isMoving() || !path || !path->Initialized() || path->Finalized() || path->onTransport)
        return here;
    auto step = path->CurrentDestination() - here;
    float length = std::sqrt(step.dot(step));
    if (length < .1f)
        return here;
    float horizon = std::min(limit, seconds * path->Velocity());
    return here + step * std::min(1.f, horizon / length);
}

// Compare current clearance with a short prediction of a moving patrol.
// A turn or stopped mover ends the forecast at the next spline point.
inline float ForecastClearance(Player* p, Creature* mob, G3D::Vector3 a, G3D::Vector3 b)
{
    float now = Clearance(p, mob, a, b);
    auto ahead = PatrolLead(mob, LocationOf(mob), 1.5f, 9.f);
    return std::min(now, SegmentDistance(ahead, a, b) - mob->GetAggroRange(p));
}

inline uint32 ChannelThreat(Player* p)
{
    auto position = LocationOf(p);
    for (auto* mob : Watch(p, 70.f))
    {
        auto here = LocationOf(mob);
        auto ahead = PatrolLead(mob, here, 2.5f, 18.f);
        if (SegmentDistance(position, here, ahead) <= mob->GetAggroRange(p) + 3.f)
            return mob->GetEntry();
    }
    return 0;
}

// The enemies can be away from their home while returning after an escape.
// Don't let a neutral quest target pull us straight back across that gap.
struct RecentFight
{
    G3D::Vector3 origin{0, 0, 0};
    uint32 map = 0;
    std::time_t until = 0;
};

inline bool Returning(Player* p, G3D::Vector3 a, G3D::Vector3 b)
{
    auto* slot = Find(p);
    if (!slot)
        return false;
    auto const& last = Local<RecentFight>(*slot);
    if (!last.until || p->GetMapId() != last.map || std::time(nullptr) >= last.until)
        return false;
    if (std::min(a.z, b.z) > last.origin.z + 9.f || std::max(a.z, b.z) < last.origin.z - 9.f)
        return false;
    float start = SegmentDistance(last.origin, a, a);
    return SegmentDistance(last.origin, a, b) < std::min(23.f, start - .25f);
}

// The incomplete-quest follower can fight and loot at its POI. Direct object
// use and quest-item spells on non-hostile creatures need a different action.
enum class ObjectiveSupport : uint32 { Workable, Object, Protected, QuestItem };

inline bool SoloWorldQuest(Player* p, Quest const& quest)
{
    uint32 type = quest.GetType();
    return p->GetQuestLevel(&quest) <= int32(p->GetLevel()) + 4
        && quest.GetSuggestedPlayers() <= 1
        && (type == 0 || type == QUEST_TYPE_LIFE || type == QUEST_TYPE_WORLD_EVENT)
        && !quest.IsDFQuest();
}

struct QuestUse
{
    uint32 entry = 0, item = 0, spell = 0;
    float range = 0;
    bool object = false, self = false;
};

inline QuestUse QuestInteraction(Quest const& quest, int32 objective)
{
    if (objective < 0 || objective >= QUEST_OBJECTIVES_COUNT)
        return {};
    int32 credit = quest.RequiredNpcOrGo[objective];
    auto const* item = sObjectMgr->GetItemTemplate(quest.GetSrcItemId());
    if (item)
    {
        for (auto const& effect : item->Spells)
        {
            if (effect.SpellId <= 0 || effect.SpellTrigger != ITEM_SPELLTRIGGER_ON_USE)
                continue;
            auto const* spell = sSpellMgr->GetSpellInfo(effect.SpellId);
            if (!spell)
                continue;
            auto conditions = sConditionMgr->GetConditionsForNotGroupedEntry(CONDITION_SOURCE_TYPE_SPELL, spell->Id);
            for (auto const* condition : conditions)
            {
                if (condition->NegativeCondition)
                    continue;
                if (condition->ConditionType == CONDITION_NEAR_GAMEOBJECT && condition->ConditionTarget == 0
                    && credit < 0 && condition->ConditionValue1 == uint32(-credit) && condition->ConditionValue2)
                    return {condition->ConditionValue1, item->ItemId, spell->Id, float(condition->ConditionValue2), true, true};
                if (condition->ConditionType == CONDITION_OBJECT_ENTRY_GUID && condition->ConditionTarget == 1
                    && condition->ConditionValue1 == TYPEID_UNIT && credit > 0 && condition->ConditionValue2)
                    return {condition->ConditionValue2, item->ItemId, spell->Id,
                            std::clamp(spell->GetMaxRange(), 3.f, 25.f), false, false};
            }
        }
    }
    if (credit < 0)
    {
        auto const* object = sObjectMgr->GetGameObjectTemplate(uint32(-credit));
        if (object && object->type == GAMEOBJECT_TYPE_GOOBER && object->goober.questId == int32(quest.GetQuestId()))
            return {uint32(-credit), 0, 0, INTERACTION_DISTANCE, true, false};
    }
    return {};
}

inline ObjectiveSupport WorkObjective(Player* p, Quest const& quest, int32 objective)
{
    if (objective < 0)
        return ObjectiveSupport::Object;
    if (objective >= QUEST_OBJECTIVES_COUNT)
        return ObjectiveSupport::Workable; // Required-item POIs may have ordinary loot sources.
    if (QuestInteraction(quest, objective).entry)
        return ObjectiveSupport::Workable;
    int32 target = quest.RequiredNpcOrGo[objective];
    if (target <= 0)
        return ObjectiveSupport::Object;
    auto const* creature = sObjectMgr->GetCreatureTemplate(uint32(target));
    if (!creature || (creature->unit_flags & (UNIT_FLAG_NON_ATTACKABLE | UNIT_FLAG_IMMUNE_TO_PC)))
        return ObjectiveSupport::Protected;
    auto const* own = p->GetFactionTemplateEntry();
    auto const* other = sFactionTemplateStore.LookupEntry(creature->faction);
    if (!own || !other)
        return ObjectiveSupport::Workable;
    if (other->IsFriendlyTo(*own) || own->IsFriendlyTo(*other))
        return ObjectiveSupport::Protected;
    if (other->IsHostileTo(*own) || own->IsHostileTo(*other))
        return ObjectiveSupport::Workable;
    auto const* source = sObjectMgr->GetItemTemplate(quest.GetSrcItemId());
    if (source && std::any_of(std::begin(source->Spells), std::end(source->Spells), [](auto const& spell)
    {
        return spell.SpellId > 0 && spell.SpellTrigger == ITEM_SPELLTRIGGER_ON_USE;
    }))
        return ObjectiveSupport::QuestItem;
    return ObjectiveSupport::Workable;
}

inline ObjectiveSupport OfferSupport(Player* p, Quest const& quest)
{
    auto unsupported = ObjectiveSupport::Workable;
    for (int32 objective = 0; objective < QUEST_OBJECTIVES_COUNT; ++objective)
    {
        if (!quest.RequiredNpcOrGoCount[objective])
            continue;
        auto support = WorkObjective(p, quest, objective);
        if (support == ObjectiveSupport::Workable)
            return support;
        unsupported = support;
    }
    for (auto count : quest.RequiredItemCount)
        if (count)
            return ObjectiveSupport::Workable;
    return unsupported;
}

inline bool QuestAvailable(Player* p, Quest const& quest)
{
    return SoloWorldQuest(p, quest) && p->GetQuestStatus(quest.GetQuestId()) == QUEST_STATUS_NONE
        && p->CanTakeQuest(&quest, false) && p->CanAddQuest(&quest, false);
}

inline bool CanPlanOffer(Player* p, Quest const& quest)
{
    return QuestAvailable(p, quest) && OfferSupport(p, quest) == ObjectiveSupport::Workable;
}

inline std::optional<uint32> QuestRewardExtraSlots(Player* p, Quest const& quest, uint32 choice)
{
    // The core reserves these positions before it removes delivery items.
    ItemPosCountVec positions;
    uint32 extra = 0;
    auto reserve = [&](uint32 entry, uint32 count) {
        if (!entry)
            return true;
        uint32 overflow = 0;
        auto result = p->CanStoreNewItem(NULL_BAG, NULL_SLOT, positions, entry, count, &overflow);
        if (result == EQUIP_ERR_OK)
            return true;
        auto const* item = sObjectMgr->GetItemTemplate(entry);
        if (result != EQUIP_ERR_INVENTORY_FULL || !item || !overflow)
            return false;
        extra += 1 + (overflow - 1) / item->GetMaxStackSize();
        return true;
    };
    if (quest.GetRewChoiceItemsCount() && !reserve(quest.RewardChoiceItemId[choice], quest.RewardChoiceItemCount[choice]))
        return std::nullopt;
    for (uint32 i = 0; i < quest.GetRewItemsCount(); ++i)
        if (!reserve(quest.RewardItemId[i], quest.RewardItemIdCount[i]))
            return std::nullopt;
    return extra;
}

inline bool QuestRewardFits(Player* p, Quest const& quest, uint32 choice)
{
    return QuestRewardExtraSlots(p, quest, choice) == 0u;
}

inline uint32 RewardChoices(Quest const& quest)
{
    return std::max(1u, uint32(quest.GetRewChoiceItemsCount()));
}

inline std::optional<uint32> AvailableReward(Player* p, Quest const& quest)
{
    if (!p->CanRewardQuest(&quest, false))
        return std::nullopt;
    for (uint32 choice = 0; choice < RewardChoices(quest); ++choice)
        if (QuestRewardFits(p, quest, choice))
            return choice;
    return std::nullopt;
}

// Local detours can temporarily increase straight-line distance. Use the
// remaining mesh path where the core can supply a complete local route.
inline std::optional<float> LocalRouteRemaining(Player* p, Position const& goal)
{
    if (p->GetExactDist(goal) > 70.f)
        return std::nullopt;
    PathGenerator path(p);
    if (!path.CalculatePath(goal.GetPositionX(), goal.GetPositionY(), goal.GetPositionZ(), false)
        || path.GetPathType() != PATHFIND_NORMAL)
        return std::nullopt;
    return path.getPathLength();
}

// One strategy per character. Cooldowns belong to individual tasks, never
// to the character as a whole. A completed objective is a new task.
struct Journey
{
    struct QuestMark
    {
        uint32 status, level, objectives = 0;

        bool operator==(QuestMark const&) const = default;
    };
    struct Pause { QuestMark mark; std::time_t until, forget; uint32 failures; };
    std::unordered_map<uint32, Pause> delays;
    std::time_t nextLocalAttempt = 0;
    uint32 vendorFailures = 0;
    std::time_t lastVendorFailure = 0;
    std::unordered_map<uint64, std::time_t> unsupportedReports;
    uint32 vendor = 0;
    uint32 vendorSpawn = 0;
    uint32 vendorMap = 0;
    uint32 shopSales = 0;
    std::time_t retry = 0;
    std::time_t progress = 0;
    float remaining = 0;
    std::optional<float> shopPathRemaining;
    Position routeSample;
    Position shop;
    std::time_t deadline = 0;
    std::time_t shopSuspended = 0;
    ObjectGuid stalledGiver;
    ObjectGuid turnInGiver;
    uint32 turnInQuest = 0;
    uint32 plannedQuest = 0;
    std::time_t giverRetry = 0;

    enum class ShopFailure : uint32 { Route = 1, Missing, Sale, Danger };
    struct FailedShop
    {
        uint32 map, spawn;
        ShopFailure reason;
        std::time_t until;
    };
    std::vector<FailedShop> failedShops;

    bool SkipShop(uint32 map, uint32 spawn, std::time_t now) const
    {
        return std::any_of(failedShops.begin(), failedShops.end(), [&](FailedShop const& failure) {
            return failure.map == map && failure.spawn == spawn && failure.until > now;
        });
    }

    bool SkipGiver(ObjectGuid id) const
    {
        return id == stalledGiver && std::time(nullptr) < giverRetry;
    }

    // A second NPC can be just behind the same choke point. Let the hero
    // choose a different direction while this approach is unavailable.
    struct Block
    {
        G3D::Vector3 from{0, 0, 0};
        float heading = 0;
        uint32 map = 0;
        std::time_t until = 0;
        bool descent = false;
    };
    std::array<Block, 4> blocks{};
    struct DestinationBlock
    {
        G3D::Vector3 from{0, 0, 0}, goal{0, 0, 0};
        uint32 map = 0;
        std::time_t until = 0;
    };
    std::array<DestinationBlock, 8> destinations{};

    void RememberDestination(Player* p, G3D::Vector3 goal, uint32 quest)
    {
        auto now = std::time(nullptr);
        auto from = LocationOf(p);
        auto map = p->GetMapId();
        auto same = std::find_if(destinations.begin(), destinations.end(), [&](DestinationBlock const& block)
        {
            return block.map == map && std::abs(from.z - block.from.z) < 5.f
                && std::abs(goal.z - block.goal.z) < 5.f && (from - block.from).squaredLength() < 20.f * 20.f
                && (goal - block.goal).squaredLength() < 18.f * 18.f && block.until > now;
        });
        if (same == destinations.end())
            same = std::min_element(destinations.begin(), destinations.end(), [](auto const& a, auto const& b)
            {
                return a.until < b.until;
            });
        *same = {from, goal, map, now + 180};
        Record(p, "blocked_destination", quest);
    }

    void RememberBlock(Player* p, float heading, bool descent = false)
    {
        auto now = std::time(nullptr);
        auto from = LocationOf(p);
        auto map = p->GetMapId();
        auto same = std::find_if(blocks.begin(), blocks.end(), [&](Block const& block)
        {
            return block.until > now && block.map == map && block.descent == descent && std::abs(from.z - block.from.z) < 5.f
                && (from - block.from).squaredLength() < 10.f * 10.f
                && std::cos(heading - block.heading) > .92f;
        });
        if (same == blocks.end())
            same = std::min_element(blocks.begin(), blocks.end(), [](Block const& a, Block const& b)
            {
                return a.until < b.until;
            });
        *same = {from, heading, map, now + (descent ? 240 : 120), descent};
        Record(p, descent ? "blocked_descent" : "blocked_approach", vendor);
    }

    bool Blocked(Player* p, G3D::Vector3 goal) const
    {
        auto now = std::time(nullptr);
        auto from = LocationOf(p);
        auto map = p->GetMapId();
        return std::any_of(blocks.begin(), blocks.end(), [&](Block const& block)
        {
            float radius = block.descent ? 70.f : 45.f;
            if (block.map != map || block.until <= now || std::abs(from.z - block.from.z) >= 5.f
                || (from - block.from).squaredLength() > radius * radius)
                return false;
            if (block.descent && goal.z >= block.from.z - 3.f)
                return false;
            float dx = goal.x - block.from.x, dy = goal.y - block.from.y;
            float minimum = block.descent ? 3.f : 20.f;
            return dx * dx + dy * dy > minimum * minimum && std::cos(std::atan2(dy, dx) - block.heading) > .65f;
        });
    }

    bool DestinationBlocked(Player* p, G3D::Vector3 goal) const
    {
        auto now = std::time(nullptr);
        auto from = LocationOf(p);
        auto map = p->GetMapId();
        return Blocked(p, goal) || std::any_of(destinations.begin(), destinations.end(), [&](auto const& block)
        {
            return block.map == map && block.until > now && std::abs(from.z - block.from.z) < 5.f
                && std::abs(goal.z - block.goal.z) < 5.f && (from - block.from).squaredLength() < 80.f * 80.f
                && (goal - block.goal).squaredLength() < 18.f * 18.f;
        });
    }

    static QuestMark Mark(Player* p, uint32 id)
    {
        QuestMark mark{uint32(p->GetQuestStatus(id)), p->GetLevel()};
        auto const& log = p->getQuestStatusMap();
        if (auto it = log.find(id); it != log.end())
        {
            for (auto value : it->second.CreatureOrGOCount)
                mark.objectives += value;
            for (auto value : it->second.ItemCount)
                mark.objectives += value;
        }
        return mark;
    }

    bool Delayed(Player* p, uint32 id) const
    {
        auto it = delays.find(id);
        return it != delays.end() && it->second.until > std::time(nullptr) && it->second.mark == Mark(p, id);
    }

    void PauseQuest(Player* p, uint32 id)
    {
        auto now = std::time(nullptr);
        std::erase_if(delays, [now](auto const& entry){ return entry.second.forget <= now; });
        auto mark = Mark(p, id);
        auto old = delays.find(id);
        uint32 failures = 1;
        if (old != delays.end() && old->second.mark == mark)
        {
            if (old->second.until > now)
                return;
            failures = std::min(3u, old->second.failures + 1);
        }
        uint32 seconds = mark.status == QUEST_STATUS_INCOMPLETE ? 120 * failures : 180;
        delays[id] = {mark, now + seconds, now + 900, failures};
        Record(p, "quest_retry_delay", id, failures, seconds);
    }

    void ArrivedHome()
    {
        // The origin and NPCs have changed. Incomplete tasks still have the
        // same objectives and should keep any remaining retry delay.
        auto old = std::move(delays);
        auto failures = std::move(failedShops);
        auto quest = plannedQuest;
        *this = Journey{};
        std::erase_if(old, [](auto const& entry){ return entry.second.mark.status != QUEST_STATUS_INCOMPLETE; });
        delays = std::move(old);
        failedShops = std::move(failures);
        plannedQuest = quest;
    }

    void ReportUnsupported(Player* p, uint32 quest, uint32 objective, ObjectiveSupport reason)
    {
        auto now = std::time(nullptr);
        uint64 key = (uint64(quest) << 32) | objective;
        if (auto it = unsupportedReports.find(key); it != unsupportedReports.end() && it->second > now)
            return;
        std::erase_if(unsupportedReports, [now](auto const& entry){ return entry.second <= now; });
        unsupportedReports[key] = now + 180;
        Record(p, "quest_objective_unavailable", quest, uint32(reason), objective);
    }

    void CancelShop(Player* p, ShopFailure reason = ShopFailure::Route)
    {
        if (!vendor)
            return;
        auto now = std::time(nullptr);
        vendorFailures = now - lastVendorFailure > 600 ? 1u : std::min(8u, vendorFailures + 1);
        lastVendorFailure = now;
        std::erase_if(failedShops, [now](auto const& entry) { return entry.until <= now; });
        failedShops.push_back({vendorMap, vendorSpawn, reason, now + 180});
        if (reason == ShopFailure::Route && vendorMap == p->GetMapId())
            RememberDestination(p, {shop.GetPositionX(), shop.GetPositionY(), shop.GetPositionZ()}, 0);
        Record(p, "defer_vendor", vendor, uint32(reason), vendorSpawn);
        vendor = 0;
        retry = now + std::min(90u, 15u + 15u * vendorFailures);
    }
};

inline bool Provisioning(Player* p)
{
    auto* member = Find(p);
    return member && Local<Journey>(*member).vendor;
}

// The long-range chord is only an estimate. A closer safe objective should
// outrank a shorter trip through past losses. Actual travel uses the spline.
inline float TravelCost(Player* p, G3D::Vector3 target, Neighbors const& near)
{
    auto from = LocationOf(p);
    float risk = Crossing(p, from, target);
    float here = Exposure(p, from.x, from.y, from.z);
    float cost = 165.f * std::max(0.f, risk - here);
    if (Returning(p, from, target))
        cost += 250.f;
    unsigned pressure = 0;
    for (auto* mob : near)
    {
        float buffer = Clearance(p, mob, from, target);
        if (buffer > 4.f || buffer >= Clearance(p, mob, from, from) - .25f)
            continue;
        ++pressure;
        if (mob->isElite() || mob->GetLevel() > p->GetLevel())
            cost += 135.f;
    }
    if (pressure > 1)
        cost += 105.f + 35.f * std::min(pressure, 5u);
    return cost;
}

inline bool Healthy(Player* p)
{
    return p->GetHealthPct() >= 88.f && (p->getPowerType() != POWER_MANA || !p->GetMaxPower(POWER_MANA)
        || 100u * p->GetPower(POWER_MANA) >= 42u * p->GetMaxPower(POWER_MANA));
}

inline bool SafePull(Player* p, Unit* target, Neighbors const& near)
{
    if (p->IsInCombat() || !p->getAttackers().empty() || target->GetVictim() == p)
        return true;
    auto* mob = target->ToCreature();
    if (!mob || !Healthy(p) || mob->isElite() || mob->GetLevel() > p->GetLevel() || mob->IsInCombat())
        return false;
    auto here = LocationOf(p);
    auto there = LocationOf(mob);
    if (Returning(p, here, there))
        return false;
    float memory = Exposure(p, there.x, there.y, there.z);
    if (memory > .72f && mob->GetLevel() + 1 >= p->GetLevel())
        return false;
    for (auto* other : near)
    {
        if (other == mob)
            continue;
        if (ForecastClearance(p, other, here, there) < 3.f + 6.f * memory
            && (other->IsWithinLOSInMap(mob) || other->IsWithinLOSInMap(p)))
            return false;
    }
    return true;
}

inline float LocalXpCost(Player* p, Creature* mob, Neighbors const& near)
{
    auto at = LocationOf(mob);
    float risk = TravelCost(p, at, near) + 80.f * Exposure(p, at.x, at.y, at.z);
    return (15.f + p->GetExactDist(mob) + risk) / std::max(1u, Acore::XP::Gain(p, mob));
}

inline Creature* NearbyExperience(Player* p, Journey const& journey, Neighbors const& near)
{
    if (!NormalSpace(p) || journey.vendor || !Healthy(p) || p->IsInCombat())
        return nullptr;
    Creature* best = nullptr;
    float score = FLT_MAX;
    for (auto* mob : near)
    {
        if (p->GetExactDist(mob) >= 55.f || !p->isHonorOrXPTarget(mob)
            || !p->IsValidAttackTarget(mob) || !p->IsWithinLOSInMap(mob)
            || journey.DestinationBlocked(p, LocationOf(mob)) || !SafePull(p, mob, near))
            continue;
        float cost = LocalXpCost(p, mob, near);
        if (cost < score)
        {
            best = mob;
            score = cost;
        }
    }
    return best;
}
}
