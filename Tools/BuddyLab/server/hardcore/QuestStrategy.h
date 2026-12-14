#pragma once
#include "Field.h"
#include "QuestCatalog.h"
#include "NewRpgInfo.h"
#include "PlayerbotAI.h"
#include "WorldSession.h"
#include <optional>

namespace BuddyHardcore
{
struct QuestTravel
{
    CatalogQuestSource const* source = nullptr;
    uint32 sinceArrival = 0;
    std::time_t scanAfter = 0;
    std::time_t regionReportAfter = 0;
    ObjectGuid nearbyGiver;
    uint32 nearbyCheck = 0;
    std::unordered_map<uint32, std::time_t> missed;
    std::unordered_map<uint32, std::time_t> rewardReview;
    struct RewardRetry { std::time_t until, forget; uint32 slots, failures; };
    std::unordered_map<uint32, RewardRetry> rewardRetries;
    std::unordered_set<uint32> conditionalStarters;
    std::unordered_set<uint32> repeatOffers;
    uint32 repeatZone = 0, repeatMap = 0;

    void Visit(Player* p)
    {
        if (repeatZone != p->GetZoneId() || repeatMap != p->GetMapId())
        {
            repeatZone = p->GetZoneId();
            repeatMap = p->GetMapId();
            repeatOffers.clear();
        }
    }

    void Defer(Player* p, uint32 reason)
    {
        if (!source)
            return;
        auto now = std::time(nullptr);
        std::erase_if(missed, [now](auto const& entry) { return entry.second <= now; });
        missed[source->quest] = now + 180;
        Record(p, "quest_source_deferred", source->quest, reason, source->entry);
        source = nullptr;
        sinceArrival = 0;
        nearbyGiver.Clear();
        nearbyCheck = 0;
    }

    bool Missed(uint32 quest) const
    {
        auto it = missed.find(quest);
        return it != missed.end() && it->second > std::time(nullptr);
    }

    bool RewardCooling(Player* p, uint32 quest) const
    {
        auto it = rewardRetries.find(quest);
        return it != rewardRetries.end() && it->second.until > std::time(nullptr)
            && NormalSpace(p) <= it->second.slots;
    }

    void DeferReward(Player* p, uint32 quest, uint32 giver)
    {
        auto now = std::time(nullptr);
        std::erase_if(rewardRetries, [now](auto const& entry) { return entry.second.forget <= now; });
        auto slots = NormalSpace(p);
        auto& retry = rewardRetries[quest];
        uint32 failures = slots > retry.slots ? 1 : std::min(4u, retry.failures + 1);
        retry = {now + 45 * failures, now + 900, slots, failures};
        nearbyGiver.Clear();
        nearbyCheck = 0;
        Record(p, "quest_reward_unconfirmed", quest, giver, NormalSpace(p));
    }

    void ReportRewardBlocked(Player* p, uint32 quest)
    {
        auto now = std::time(nullptr);
        if (rewardReview[quest] > now)
            return;
        std::erase_if(rewardReview, [now](auto const& entry) { return entry.second <= now; });
        rewardReview[quest] = now + 120;
        Record(p, "quest_reward_blocked", quest, NormalSpace(p));
    }
};

// The real turn-in still uses the core inventory validator. A full-bag
// result reserves at least one extra slot for that reward item or stack.
inline uint32 RewardSpace(Player* p, Quest const& quest)
{
    if (!p->CanRewardQuest(&quest, false))
        return 0;
    uint32 least = UINT32_MAX;
    for (uint32 choice = 0; choice < RewardChoices(quest); ++choice)
        if (auto extra = QuestRewardExtraSlots(p, quest, choice))
            least = std::min(least, *extra);
    return least == UINT32_MAX ? 0 : least;
}

struct QuestInteractionAttempt
{
    uint32 quest = 0, at = 0, before = 0, failures = 0, retrySince = 0;
    int32 objective = -1;
    ObjectGuid target;
};

enum class InteractionReview { Continue, Waiting, Finished };

inline InteractionReview ReviewQuestInteraction(Player* p, PlayerbotAI* ai, Member& member)
{
    auto& state = Local<QuestInteractionAttempt>(member);
    auto* task = std::get_if<NewRpgInfo::DoQuest>(&ai->rpgInfo.data);
    if (!state.quest || !task || task->questId != state.quest || task->objectiveIdx != state.objective)
        return InteractionReview::Continue;
    auto const& log = p->getQuestStatusMap();
    auto it = log.find(state.quest);
    if (it == log.end())
        return InteractionReview::Continue;
    uint32 count = it->second.CreatureOrGOCount[state.objective];
    if (count > state.before || p->GetQuestStatus(state.quest) == QUEST_STATUS_COMPLETE)
    {
        if (state.at || state.failures)
        {
            Record(p, "quest_interaction_confirmed", state.quest, state.before, count);
            state = {};
            return InteractionReview::Finished;
        }
    }
    if (state.at)
    {
        if (GetMSTimeDiffToNow(state.at) < 5500u || p->IsNonMeleeSpellCast(false))
            return InteractionReview::Waiting;
        state.at = 0;
        state.retrySince = getMSTime();
        ++state.failures;
        Record(p, "quest_interaction_timeout", state.quest, uint32(state.objective), state.failures);
    }
    if (state.failures >= 2 || (state.retrySince && GetMSTimeDiffToNow(state.retrySince) >= 8500u))
    {
        Local<Journey>(member).PauseQuest(p, state.quest);
        Record(p, "quest_interaction_unconfirmed", state.quest, uint32(state.objective), state.failures);
        ai->rpgInfo.ChangeToIdle();
        state = {};
        return InteractionReview::Finished;
    }
    return InteractionReview::Continue;
}

inline WorldObject* InteractionTarget(Player* p, QuestUse const& use, ObjectGuid excluded)
{
    constexpr float scan = 35.f;
    auto nearby = Watch(p, scan + 15.f);
    auto allowed = [&](WorldObject* target) {
        if (target->GetEntry() != use.entry || target->GetGUID() == excluded
            || !p->IsWithinDistInMap(target, use.range) || !p->IsWithinLOSInMap(target))
            return false;
        auto here = LocationOf(p), there = LocationOf(target);
        return std::none_of(nearby.begin(), nearby.end(), [&](Creature* mob) {
            return mob == target || ForecastClearance(p, mob, here, there) < 3.f;
        });
    };
    if (use.object)
    {
        GameObject* object = nullptr;
        auto check = [&](GameObject* go) {
            return go->isSpawned() && (use.item || (go->GetGoType() == GAMEOBJECT_TYPE_GOOBER
                && !go->HasGameObjectFlag(GO_FLAG_LOCKED) && !go->HasGameObjectFlag(GO_FLAG_NOT_SELECTABLE)
                && !go->HasGameObjectFlag(GO_FLAG_IN_USE)))
                && allowed(go);
        };
        Acore::GameObjectSearcher<decltype(check)> search(p, object, check);
        Cell::VisitObjects(p, search, scan);
        return object;
    }
    Creature* creature = nullptr;
    auto check = [&](Creature* target) { return target->IsAlive() && !target->IsInCombat() && allowed(target); };
    Acore::CreatureSearcher<decltype(check)> search(p, creature, check);
    Cell::VisitObjects(p, search, scan);
    return creature;
}

inline bool SendQuestInteraction(Player* p, WorldObject* target, QuestUse const& use)
{
    auto* session = p->GetSession();
    if (!use.item)
    {
        auto* object = target->ToGameObject();
        if (!object || !p->IsWithinDistInMap(object, object->GetInteractionDistance()))
            return false;
        WorldPacket packet(CMSG_GAMEOBJ_USE);
        packet << target->GetGUID();
        session->HandleGameObjectUseOpcode(packet);
        return true;
    }
    auto* item = p->GetItemByEntry(use.item);
    if (!item || item->IsInTrade() || p->CanUseItem(item) != EQUIP_ERR_OK)
        return false;
    WorldPacket packet(CMSG_USE_ITEM);
    packet << item->GetBagSlot() << item->GetSlot() << uint8(1) << use.spell << item->GetGUID() << uint32(0) << uint8(0);
    packet << uint32(use.self ? TARGET_FLAG_NONE : use.object ? TARGET_FLAG_GAMEOBJECT : TARGET_FLAG_UNIT);
    if (!use.self)
        packet << target->GetGUID().WriteAsPacked();
    session->HandleUseItemOpcode(packet);
    return true;
}

inline bool ActOnQuestObjective(Player* p, PlayerbotAI* ai, Member& member, NewRpgInfo::DoQuest const& task)
{
    auto use = QuestInteraction(*task.quest, task.objectiveIdx);
    if (!use.entry)
        return false;
    auto& state = Local<QuestInteractionAttempt>(member);
    auto const& log = p->getQuestStatusMap();
    auto it = log.find(task.questId);
    if (it == log.end())
        return false;
    uint32 count = it->second.CreatureOrGOCount[task.objectiveIdx];
    if (state.quest != task.questId || state.objective != task.objectiveIdx)
    {
        state = {};
        state.quest = task.questId;
        state.objective = task.objectiveIdx;
    }
    if (ReviewQuestInteraction(p, ai, member) != InteractionReview::Continue)
        return true;
    if (p->IsInCombat() || !p->getAttackers().empty() || p->IsFalling() || p->GetTransport()
        || p->GetLootGUID() || p->IsNonMeleeSpellCast(false))
        return false;
    auto* target = InteractionTarget(p, use, state.target);
    if (!target && state.failures)
        target = InteractionTarget(p, use, ObjectGuid::Empty);
    if (!target)
        return false;
    if (p->isMoving())
        p->StopMoving();
    if (!SendQuestInteraction(p, target, use))
        return false;
    state.before = count;
    state.target = target->GetGUID();
    state.at = getMSTime();
    Record(p, "quest_interaction", task.questId, uint32(task.objectiveIdx), use.entry);
    ai->SetNextCheckDelay(500);
    return true;
}

inline WorldPosition SourcePosition(CatalogQuestSource const& source)
{
    auto const& at = source.position;
    return WorldPosition(source.map, at.GetPositionX(), at.GetPositionY(), at.GetPositionZ());
}

inline std::optional<bool> StarterFlag(Player* p, CatalogQuestSource const& source)
{
    if (source.object || !source.starter)
        return std::nullopt;
    auto loaded = p->GetMap()->GetCreatureBySpawnIdStore().equal_range(source.spawn);
    bool observed = false;
    for (auto it = loaded.first; it != loaded.second; ++it)
    {
        auto* npc = it->second;
        if (!npc->IsInWorld() || !npc->IsAlive() || !(npc->GetPhaseMask() & p->GetPhaseMask()))
            continue;
        observed = true;
        if (npc->HasNpcFlag(UNIT_NPC_FLAG_QUESTGIVER))
            return true;
    }
    return observed ? std::optional<bool>(false) : std::nullopt;
}

inline bool WorldSource(Player* p, CatalogQuestSource const& source)
{
    if (source.map != p->GetMapId() || !(source.phase & p->GetPhaseMask()) || !QuestSourceActive(p, source))
        return false;
    if (source.object)
    {
        auto objects = p->GetMap()->GetGameObjectBySpawnIdStore().equal_range(source.spawn);
        if (objects.first != objects.second && std::none_of(objects.first, objects.second, [&](auto const& spawn) {
            auto* go = spawn.second;
            return go->IsInWorld() && go->isSpawned() && go->GetGoType() == GAMEOBJECT_TYPE_QUESTGIVER
                && !go->HasGameObjectFlag(GO_FLAG_NOT_SELECTABLE);
        }))
            return false;
        return true;
    }
    auto creatures = p->GetMap()->GetCreatureBySpawnIdStore().equal_range(source.spawn);
    if (creatures.first != creatures.second)
        return std::any_of(creatures.first, creatures.second, [p](auto const& spawn) {
            auto* npc = spawn.second;
            return npc->IsInWorld() && npc->IsAlive() && npc->IsFriendlyTo(p)
                && npc->HasNpcFlag(UNIT_NPC_FLAG_QUESTGIVER);
        });
    auto* own = p->GetFactionTemplateEntry();
    auto* faction = sFactionTemplateStore.LookupEntry(source.faction);
    return own && faction && !faction->IsHostileTo(*own) && !own->IsHostileTo(*faction);
}

inline WorldObject* ResolveStarter(Player* p, CatalogQuestSource const& source)
{
    for (auto* giver : NearbyQuestGivers(p))
    {
        if (giver->GetEntry() != source.entry || !giver->hasQuest(source.quest))
            continue;
        if (auto* npc = giver->ToCreature(); npc && !source.object && npc->GetSpawnId() == source.spawn)
            return giver;
        if (auto* object = giver->ToGameObject(); object && source.object && object->GetSpawnId() == source.spawn)
            return giver;
    }
    return nullptr;
}

inline bool LocalOffer(Player* p, WorldObject* giver, QuestTravel const& travel)
{
    auto bounds = giver->ToCreature() ? sObjectMgr->GetCreatureQuestRelationBounds(giver->GetEntry())
                                      : sObjectMgr->GetGOQuestRelationBounds(giver->GetEntry());
    for (auto it = bounds.first; it != bounds.second; ++it)
        if (auto const* quest = sObjectMgr->GetQuestTemplate(it->second); quest && !travel.Missed(it->second) && CanPlanOffer(p, *quest)
            && (!quest->IsRepeatable() || !travel.repeatOffers.count(it->second)))
            return true;
    return false;
}

inline bool LocalReward(Player* p, WorldObject* giver, QuestTravel const& travel)
{
    auto bounds = giver->ToCreature() ? sObjectMgr->GetCreatureQuestInvolvedRelationBounds(giver->GetEntry())
                                      : sObjectMgr->GetGOQuestInvolvedRelationBounds(giver->GetEntry());
    for (auto it = bounds.first; it != bounds.second; ++it)
        if (p->GetQuestStatus(it->second) == QUEST_STATUS_COMPLETE && !travel.RewardCooling(p, it->second))
            if (auto const* quest = sObjectMgr->GetQuestTemplate(it->second); quest && AvailableReward(p, *quest))
                return true;
    return false;
}

inline ObjectGuid NearbyWork(Player* p, PlayerbotAI* ai, Journey const& journey, QuestTravel& travel)
{
    travel.Visit(p);
    bool activeTrip = travel.source || std::holds_alternative<NewRpgInfo::DoQuest>(ai->rpgInfo.data);
    if (GetMSTimeDiffToNow(travel.nearbyCheck) < 1200u)
    {
        if (activeTrip && travel.nearbyGiver)
        {
            auto* giver = ai->GetWorldObject(travel.nearbyGiver);
            if (!giver || !p->CanInteractWithQuestGiver(giver))
                return ObjectGuid::Empty;
        }
        return travel.nearbyGiver;
    }
    travel.nearbyCheck = getMSTime();
    travel.nearbyGiver.Clear();
    float best = FLT_MAX;
    auto near = Watch(p, 80.f);
    for (auto* giver : NearbyQuestGivers(p))
    {
        if (journey.SkipGiver(giver->GetGUID()) || ai->rpgInfo.ignoredQuestGivers.count(giver->GetGUID()))
            continue;
        bool reward = LocalReward(p, giver, travel);
        if (!reward && !LocalOffer(p, giver, travel))
            continue;
        bool contact = p->CanInteractWithQuestGiver(giver);
        if (!contact && activeTrip)
            continue; // an unrelated distant offer cannot replace a selected trip
        auto at = LocationOf(giver);
        float danger = Exposure(p, at.x, at.y, at.z);
        float risk = TravelCost(p, at, near);
        if (!contact && (danger >= .5f || risk >= 80.f || journey.DestinationBlocked(p, at)))
            continue;
        float score = p->GetExactDist(giver) + risk + 100.f * danger - (reward ? 20.f : 0.f)
            - (contact ? 100.f : 0.f);
        if (score < best)
        {
            best = score;
            travel.nearbyGiver = giver->GetGUID();
        }
    }
    return travel.nearbyGiver;
}

struct QuestDestination
{
    CatalogQuestSource const* source = nullptr;
    float score = FLT_MAX;
    bool local = false;
};

inline QuestDestination SelectCatalogSource(Player* p, Journey& journey, QuestTravel& travel,
                                           Neighbors const& near, uint32 turnIn = 0)
{
    QuestDestination best;
    auto zone = p->GetZoneId();
    for (auto const& source : QuestSources(p->GetMapId()))
    {
        if (turnIn ? source.starter || source.quest != turnIn : !source.starter || travel.Missed(source.quest))
            continue;
        float distance = p->GetExactDist(source.position);
        bool local = source.zone == zone;
        if ((!local && distance > 8500.f) || (best.local && !local)
            || (local == best.local && distance >= best.score))
            continue;
        auto active = StarterFlag(p, source);
        if (active && !*active && travel.conditionalStarters.insert(source.entry).second)
            Record(p, "quest_source_requires_activation", source.quest, source.entry);
        if (travel.conditionalStarters.count(source.entry) && !active.value_or(false))
            continue;
        auto const* quest = sObjectMgr->GetQuestTemplate(source.quest);
        if (!quest || (!turnIn && (!QuestAvailable(p, *quest)
            || (quest->IsRepeatable() && travel.repeatOffers.count(source.quest)))) || !WorldSource(p, source))
            continue;
        if (!turnIn)
        {
            auto capability = OfferSupport(p, *quest);
            if (capability != ObjectiveSupport::Workable)
            {
                if (local && distance < 100.f)
                    journey.ReportUnsupported(p, source.quest, uint32(-1), capability);
                continue;
            }
        }
        auto const& at = source.position;
        G3D::Vector3 point(at.GetPositionX(), at.GetPositionY(), at.GetPositionZ());
        if (journey.DestinationBlocked(p, point))
            continue;
        float exposure = Exposure(p, point.x, point.y, point.z);
        if (exposure >= .65f)
            continue;
        float cost = distance + TravelCost(p, point, near) + 160.f * exposure;
        if ((local && !best.local) || cost < best.score)
            best = {&source, cost, local};
    }
    return best;
}
}
