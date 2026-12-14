#pragma once
#include "Field.h"
#include "DBCStores.h"
#include "LootMgr.h"
#include "PlayerbotAIConfig.h"

namespace BuddyHardcore
{
enum class ChestAccess : uint8 { Unavailable, Ordinary, Quest, Gathering };

inline ChestAccess ChestLock(GameObjectTemplate const& info)
{
    if (!info.GetLockId())
        return ChestAccess::Ordinary;
    auto const* lock = sLockStore.LookupEntry(info.GetLockId());
    if (!lock)
        return ChestAccess::Unavailable;
    bool gathering = false;
    for (uint8 i = 0; i < MAX_LOCK_CASE; ++i)
    {
        if (lock->Type[i] != LOCK_KEY_SKILL)
            continue;
        auto type = LockType(lock->Index[i]);
        if (type == LOCKTYPE_OPEN && !lock->Skill[i])
            return ChestAccess::Ordinary;
        auto skill = SkillByLockType(type);
        gathering |= skill == SKILL_HERBALISM || skill == SKILL_MINING;
    }
    return gathering ? ChestAccess::Gathering : ChestAccess::Unavailable;
}

inline bool QuestChest(GameObjectTemplate const& info)
{
    auto const* items = sObjectMgr->GetGameObjectQuestItemList(info.entry);
    auto starters = sObjectMgr->GetGOQuestRelationBounds(info.entry);
    auto finishers = sObjectMgr->GetGOQuestInvolvedRelationBounds(info.entry);
    return info.chest.questId || (items && !items->empty())
        || LootTemplates_Gameobject.HaveQuestLootFor(info.GetLootId())
        || starters.first != starters.second || finishers.first != finishers.second;
}

inline bool NeedsChest(Player* p, GameObjectTemplate const& info)
{
    auto const* items = sObjectMgr->GetGameObjectQuestItemList(info.entry);
    return LootTemplates_Gameobject.HaveQuestLootForPlayer(info.GetLootId(), p)
        || (items && std::ranges::any_of(*items, [p](uint32 item) { return item && p->HasQuestForItem(item); }));
}

inline ChestAccess AvailableChest(Player* p, GameObject* go)
{
    if (!go || !go->isSpawned() || go->GetGoType() != GAMEOBJECT_TYPE_CHEST
        || go->GetGoState() != GO_STATE_READY || go->getLootState() != GO_READY
        || go->GetOwnerGUID() || go->GetLootRecipientGUID() || go->GetLootRecipientGroupGUID()
        || go->IsHostileTo(p) || sPlayerbotAIConfig.DisallowedGameObjects.contains(go->GetEntry())
        || go->HasFlag(GAMEOBJECT_FLAGS, GO_FLAG_NOT_SELECTABLE | GO_FLAG_IN_USE))
        return ChestAccess::Unavailable;

    auto const& info = *go->GetGOInfo();
    if (!info.GetLootId() || info.chest.linkedTrapId || info.chest.eventId
        || info.chest.groupLootRules || !LootTemplates_Gameobject.GetLootFor(info.GetLootId()))
        return ChestAccess::Unavailable;

    bool conditional = go->HasGameObjectFlag(GO_FLAG_INTERACT_COND);
    if (conditional && !go->ActivateToQuest(p))
        return ChestAccess::Unavailable;
    auto access = ChestLock(info);
    if (access != ChestAccess::Ordinary)
        return access;
    if (go->HasGameObjectFlag(GO_FLAG_LOCKED))
        return ChestAccess::Unavailable;
    if (conditional || QuestChest(info))
        return NeedsChest(p, info) ? ChestAccess::Quest : ChestAccess::Unavailable;
    return access;
}

inline bool LootRouteSafe(Player* p, WorldObject* target)
{
    if (!target || p->IsInCombat() || !p->getAttackers().empty() || !NormalSpace(p))
        return false;
    auto from = LocationOf(p), to = LocationOf(target);
    return std::ranges::none_of(Watch(p, 65.f), [p, from, to](Creature* mob) {
        return ForecastClearance(p, mob, from, to) <= 3.f;
    });
}
}
