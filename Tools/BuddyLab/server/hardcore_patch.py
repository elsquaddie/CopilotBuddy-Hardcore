"""Apply the simulation policy to private copies of pinned module sources only."""
from pathlib import Path

POLICY = Path(__file__).resolve().parent / 'hardcore'


def change(text, old, new):
    if text.count(old) != 1:
        raise ValueError('Unexpected module source at ' + old[:85])
    return text.replace(old, new)


def guard(text, signature, code):
    marker = signature + '\n{\n'
    return change(text, marker, marker + '    ' + code + '\n')


def scheduler(text):
    text = guard(text, 'bool RandomPlayerbotMgr::ProcessBot(uint32 bot)',
                 'if (auto* slot = BuddyHardcore::Find(bot); !slot || slot->retired || slot->completed) return false;')
    text = guard(text, 'bool RandomPlayerbotMgr::ProcessBot(Player* bot)',
                 'if (BuddyHardcore::Find(bot)) return false;')
    text = guard(text, 'void RandomPlayerbotMgr::Refresh(Player* bot)',
                 'if (BuddyHardcore::Find(bot)) return;')
    text = guard(text, 'void RandomPlayerbotMgr::Revive(Player* player)',
                 'if (BuddyHardcore::Find(player)) return;')
    text = guard(text, 'void RandomPlayerbotMgr::RandomTeleport(Player* bot, std::vector<WorldLocation>& locs, bool hearth)',
                 'if (BuddyHardcore::Find(bot)) return;')
    text = guard(text, 'uint32 RandomPlayerbotMgr::AddRandomBots()', 'return currentBots.size();')
    signature = 'void RandomPlayerbotMgr::GetBots()\n{\n'
    start = text.index(signature) + len(signature)
    end = text.index('\n}', start)
    return '#include "Rotation.h"\n' + text[:start] + (POLICY / 'Rotate.inc').read_text() + text[end:]


def factory(text):
    for name in ('Randomize(bool incremental)', 'Refresh()', 'InitSkills()', 'InitTradeSkills()',
                 'InitAvailableSpells()', 'InitClassSpells()'):
        text = guard(text, 'void PlayerbotFactory::' + name, 'if (BuddyHardcore::Find(bot)) return;')
    return text


def attack(text):
    marker = '    if (IsUnavailableCombatTarget(bot, target))'
    code = '''    if (BuddyHardcore::Find(bot) && !bot->IsInCombat() && bot->getAttackers().empty()
        && !BuddyHardcore::SafePull(bot, target, BuddyHardcore::Watch(bot, 85.f)))
        return false;
'''
    return '#include "Field.h"\n' + change(text, marker, code + marker)


def grinding(text):
    marker = '    std::unordered_map<uint32, bool> needForQuestMap;'
    text = change(text, marker, marker + '''
    auto surroundings = BuddyHardcore::Find(bot) && !bot->IsInCombat()
        ? BuddyHardcore::Watch(bot, 105.f) : BuddyHardcore::Neighbors{};''')
    text = '#include "Field.h"\n' + text
    marker = '        if (!bot->isHonorOrXPTarget(unit))'
    return change(text, marker, (POLICY / 'Pull.inc').read_text() + '\n' + marker)


def quest_action(text):
    first_camp = text.index('bool NewRpgGoCampAction::Execute(')
    after_camp = text.index('bool NewRpgWanderRandomAction::Execute(', first_camp)
    camp = text[first_camp:after_camp]
    marker = '        if (MoveFarTo(data->pos))'
    camp = change(camp, marker, '''        if (auto* member = BuddyHardcore::Find(bot))
        {
            auto& travel = BuddyHardcore::Local<BuddyHardcore::QuestTravel>(*member);
            if (travel.source && data->pos == BuddyHardcore::SourcePosition(*travel.source))
            {
                auto const* source = travel.source;
                auto const* quest = sObjectMgr->GetQuestTemplate(source->quest);
                if (bot->GetQuestStatus(source->quest) != QUEST_STATUS_NONE
                    || (quest && quest->IsRepeatable() && travel.repeatOffers.count(source->quest)))
                {
                    travel.source = nullptr;
                    botAI->rpgInfo.ChangeToIdle();
                    return true;
                }
                if (!quest || !BuddyHardcore::CanPlanOffer(bot, *quest) || !BuddyHardcore::WorldSource(bot, *source))
                {
                    auto flag = BuddyHardcore::StarterFlag(bot, *source);
                    if (flag && !*flag && travel.conditionalStarters.insert(source->entry).second)
                        BuddyHardcore::Record(bot, "quest_source_requires_activation", source->quest, source->entry);
                    travel.Defer(bot, 1);
                    botAI->rpgInfo.ChangeToIdle();
                    return true;
                }
                if (bot->GetExactDist(source->position) <= INTERACTION_DISTANCE)
                {
                    if (!travel.sinceArrival)
                        travel.sinceArrival = getMSTime();
                    else if (GetMSTimeDiffToNow(travel.sinceArrival) >= 6000u)
                    {
                        travel.Defer(bot, 2);
                        botAI->rpgInfo.ChangeToIdle();
                    }
                    botAI->SetNextCheckDelay(750);
                    return true;
                }
                travel.sinceArrival = 0;
                if (!MoveFarTo(data->pos))
                    botAI->SetNextCheckDelay(750);
                return true;
            }
        }
''' + marker)
    text = text[:first_camp] + camp + text[after_camp:]
    start = text.index('bool NewRpgDoQuestAction::DoIncompleteQuest(')
    end = text.index('bool NewRpgDoQuestAction::DoCompletedQuest(', start)
    next_action = text.index('bool NewRpgTravelFlightAction::Execute(', end)
    marker = '        // double check for GetQuestPOIPosAndObjectiveIdx'
    body = change(text[start:end], marker,
                  '        BuddyHardcore::ObjectiveFloor(bot, questId, objectiveIdx, dx, dy, dz);\n' + marker)
    marker = '    if (data.pos == WorldPosition())\n    {'
    body = change(body, marker, marker + '''
        if (BuddyHardcore::Find(bot))
        {
            botAI->rpgInfo.ChangeToIdle();
            return true;
        }''')
    marker = '    if (bot->GetDistance(data.pos) > 10.0f && !data.lastReachPOI)'
    body = change(body, marker, '''    if (auto* member = BuddyHardcore::Find(bot);
        member && BuddyHardcore::ActOnQuestObjective(bot, botAI, *member, data))
        return true;

''' + marker)
    turn_in = text[end:next_action]
    marker = '    Quest const* quest = data.quest;'
    turn_in = change(turn_in, marker, marker + '''

    if (auto* member = BuddyHardcore::Find(bot))
    {
        auto& travel = BuddyHardcore::Local<BuddyHardcore::QuestTravel>(*member);
        bool cooling = travel.RewardCooling(bot, questId);
        if (cooling || !BuddyHardcore::AvailableReward(bot, *quest))
        {
            if (!cooling)
                travel.ReportRewardBlocked(bot, questId);
            botAI->rpgInfo.ChangeToIdle();
            return true;
        }
    }''')
    first = turn_in.index('        std::vector<POIInfo> poiInfo;')
    last = turn_in.index('        data.objectiveIdx = -1;\n', first) + len('        data.objectiveIdx = -1;\n')
    selected = '''        if (data.objectiveIdx == BuddyHardcore::PlannedTurnIn)
        {
            data.lastReachPOI = 0;
            data.objectiveIdx = -1;
        }
        else
        {
'''
    stock = ''.join('    ' + line if line.strip() else line for line in turn_in[first:last].splitlines(keepends=True))
    turn_in = turn_in[:first] + selected + stock + '        }\n' + turn_in[last:]
    marker = '    if (bot->GetDistance(data.pos) > 10.0f && !data.lastReachPOI)'
    turn_in = change(turn_in, marker, '''    float arrivalRange = 10.f;
    if (auto* member = BuddyHardcore::Find(bot))
    {
        auto const& journey = BuddyHardcore::Local<BuddyHardcore::Journey>(*member);
        if (journey.turnInQuest == questId && journey.turnInGiver && !journey.SkipGiver(journey.turnInGiver))
        {
            auto* giver = ObjectAccessor::GetWorldObject(*bot, journey.turnInGiver);
            if (giver && giver->hasInvolvedQuest(questId))
                arrivalRange = bot->CanInteractWithQuestGiver(giver) ? 10.f : INTERACTION_DISTANCE;
        }
    }
    if (bot->GetDistance(data.pos) > arrivalRange && !data.lastReachPOI)''')
    marker = '        return MoveRandomNear(10.0f);'
    turn_in = change(turn_in, marker, '''        if (BuddyHardcore::Find(bot))
        {
            // MoveTo may defer while a prior command owns the spline.
            // The movement planner handles bounded stationary failures.
            botAI->SetNextCheckDelay(750);
            return true;
        }
''' + marker)
    text = text[:start] + body + turn_in + text[next_action:]
    marker = '    uint8 questStatus = bot->GetQuestStatus(questId);'
    text = change(text, marker, marker + '''
    if (questStatus == QUEST_STATUS_COMPLETE)
        if (auto* member = BuddyHardcore::Find(bot))
        {
            auto& interaction = BuddyHardcore::Local<BuddyHardcore::QuestInteractionAttempt>(*member);
            if (interaction.quest == questId && interaction.at)
            {
                BuddyHardcore::Record(bot, "quest_interaction_confirmed", questId, interaction.before, QUEST_STATUS_COMPLETE);
                interaction = {};
            }
        }''')
    return '#include "QuestStrategy.h"\n#include "ObjectiveFloor.h"\n' + text


def walking(text):
    text = '#include "QuestStrategy.h"\n#include "ObjectiveFloor.h"\n#include <optional>\n' + text
    text = guard(text, 'bool NewRpgBaseAction::OrganizeQuestLog()',
                 'if (BuddyHardcore::Find(bot)) return false;')
    text = change(text, '''        if (status == QUEST_STATUS_NONE && bot->CanTakeQuest(quest, false) && bot->CanAddQuest(quest, false) &&
            NewRpgHelpers::IsQuestWorthDoing(bot, quest) && NewRpgHelpers::IsQuestCapableDoing(bot, quest))''',
                  '''        auto* member = BuddyHardcore::Find(bot);
        auto* travel = member ? &BuddyHardcore::Local<BuddyHardcore::QuestTravel>(*member) : nullptr;
        if (travel)
            travel->Visit(bot);
        bool eligible = travel ? BuddyHardcore::CanPlanOffer(bot, *quest)
                && (!quest->IsRepeatable() || !travel->repeatOffers.count(item.QuestId))
            : status == QUEST_STATUS_NONE && bot->CanTakeQuest(quest, false) && bot->CanAddQuest(quest, false)
                && NewRpgHelpers::IsQuestWorthDoing(bot, quest) && NewRpgHelpers::IsQuestCapableDoing(bot, quest);
        if (eligible)''')
    text = change(text, '            AcceptQuest(quest, guid);', '''            AcceptQuest(quest, guid);
            if (travel && bot->GetQuestStatus(item.QuestId) == QUEST_STATUS_NONE && !bot->GetQuestRewardStatus(item.QuestId))
            {
                BuddyHardcore::Record(bot, "quest_offer_unconfirmed", item.QuestId);
                continue;
            }
            if (travel && quest->IsRepeatable())
                travel->repeatOffers.insert(item.QuestId);''')
    text = change(text, '            TurnInQuest(quest, guid);', '''            bool rewarded = TurnInQuest(quest, guid);
            if (travel && !rewarded)
            {
                travel->DeferReward(bot, item.QuestId, object->GetEntry());
                continue;
            }
            if (travel)
                travel->rewardRetries.erase(item.QuestId);''')
    text = change(text, '        if (status == QUEST_STATUS_COMPLETE && bot->CanRewardQuest(quest, 0, false))',
                  '''        if (status == QUEST_STATUS_COMPLETE
            && (travel ? !travel->RewardCooling(bot, item.QuestId) && BuddyHardcore::AvailableReward(bot, *quest).has_value()
                       : bot->CanRewardQuest(quest, 0, false)))''')
    text = change(text, '        uint32 bestId = BestRewardIndex(quest);', '''        uint32 bestId = BestRewardIndex(quest);
        if (BuddyHardcore::Find(bot) && !BuddyHardcore::QuestRewardFits(bot, *quest, bestId))
        {
            auto available = BuddyHardcore::AvailableReward(bot, *quest);
            if (!available)
                return false;
            bestId = *available;
        }''')
    turn_in = text.index('bool NewRpgBaseAction::TurnInQuest(')
    reward_index = text.index('uint32 NewRpgBaseAction::BestRewardIndex(', turn_in)
    method = text[turn_in:reward_index]
    method = change(method, '    return true;', '''    if (BuddyHardcore::Find(bot))
        return bot->GetQuestRewardStatus(questID)
            || (bot->IsQuestRewarded(questID) && bot->GetQuestStatus(questID) == QUEST_STATUS_NONE
                && bot->FindQuestSlot(questID) == MAX_QUEST_LOG_SIZE);
    return true;''')
    text = text[:turn_in] + method + text[reward_index:]
    for coord in ('            ', '        '):
        condition = coord + 'if (bot->GetZoneId() != bot->GetMap()->GetZoneId(bot->GetPhaseMask(), dx, dy, dz))'
        # Match the complete line, as the two POI branches have different indentation.
        text = change(text, '\n' + condition + '\n', '\n' + coord
                      + 'if (!BuddyHardcore::Find(bot) && bot->GetZoneId() != bot->GetMap()->GetZoneId(bot->GetPhaseMask(), dx, dy, dz))\n')
        distance = coord + 'if (bot->GetDistance2d(dx, dy) >= 1500.0f)'
        text = change(text, '\n' + distance + '\n', '\n' + coord
                      + 'if (bot->GetDistance2d(dx, dy) >= (BuddyHardcore::Find(bot) ? 8500.f : 1500.f))\n')
    text = guard(text, 'bool NewRpgBaseAction::SearchQuestGiverAndAcceptOrReward()',
                 'if (BuddyHardcore::Provisioning(bot)) return false;')
    marker = '    ObjectGuid npcOrGo = AI_VALUE(ObjectGuid, "new rpg quest giver");'
    text = change(text, marker, '''    ObjectGuid npcOrGo;
    if (auto* member = BuddyHardcore::Find(bot))
    {
        auto const& journey = BuddyHardcore::Local<BuddyHardcore::Journey>(*member);
        auto const& travel = BuddyHardcore::Local<BuddyHardcore::QuestTravel>(*member);
        auto* task = std::get_if<NewRpgInfo::DoQuest>(&botAI->rpgInfo.data);
        if (task && journey.turnInGiver && task->questId == journey.turnInQuest
            && bot->GetQuestStatus(task->questId) == QUEST_STATUS_COMPLETE
            && !journey.SkipGiver(journey.turnInGiver) && !travel.RewardCooling(bot, task->questId)
            && BuddyHardcore::AvailableReward(bot, *task->quest))
        {
            auto* giver = ObjectAccessor::GetWorldObject(*bot, journey.turnInGiver);
            if (giver && giver->hasInvolvedQuest(task->questId) && bot->CanInteractWithQuestGiver(giver))
                npcOrGo = journey.turnInGiver;
        }
    }
    if (auto* member = BuddyHardcore::Find(bot); member && !npcOrGo)
    {
        auto& travel = BuddyHardcore::Local<BuddyHardcore::QuestTravel>(*member);
        auto const& journey = BuddyHardcore::Local<BuddyHardcore::Journey>(*member);
        auto* camp = std::get_if<NewRpgInfo::GoCamp>(&botAI->rpgInfo.data);
        if (camp && travel.source && camp->pos == BuddyHardcore::SourcePosition(*travel.source)
            && bot->GetExactDist(travel.source->position) < 15.f)
        {
            auto* giver = BuddyHardcore::ResolveStarter(bot, *travel.source);
            if (giver && bot->CanInteractWithQuestGiver(giver) && !journey.SkipGiver(giver->GetGUID()))
                npcOrGo = giver->GetGUID();
        }
        if (!npcOrGo)
            npcOrGo = BuddyHardcore::NearbyWork(bot, botAI, journey, travel);
    }
    else if (!npcOrGo)
        npcOrGo = AI_VALUE(ObjectGuid, "new rpg quest giver");''')
    marker = '    if (info.questGiver != npcOrGo ||'
    text = change(text, marker, '''    if (auto* slot = BuddyHardcore::Find(bot);
        slot && BuddyHardcore::Local<BuddyHardcore::Journey>(*slot).SkipGiver(npcOrGo))
    {
        info.ignoredQuestGivers.insert(npcOrGo);
        return false;
    }
''' + marker)
    marker = '    std::vector<NewRpgStatus> availableStatus;'
    text = change(text, marker, (POLICY / 'ChooseQuest.inc').read_text() + '\n' + marker)
    marker = '    bool newDest = dest != botAI->rpgInfo.moveFarPos;'
    text = change(text, marker, '''    if (BuddyHardcore::Find(bot) && IsWaitingForLastMove(MovementPriority::MOVEMENT_NORMAL))
        return true; // The committed movement still owns this tick.

''' + marker)
    start = text.index('        // No meaningful progress toward dest')
    end = text.index('        return bot->TeleportTo(dest);', start)
    alt = '''        if (BuddyHardcore::Find(bot))
        {
            // Leave the failed destination. Never cross a wall by teleporting.
            auto& journey = BuddyHardcore::Local<BuddyHardcore::Journey>(*BuddyHardcore::Find(bot));
            auto& travel = BuddyHardcore::Local<BuddyHardcore::QuestTravel>(*BuddyHardcore::Find(bot));
            if (travel.source && dest == BuddyHardcore::SourcePosition(*travel.source))
                travel.Defer(bot, 3);
            uint32 id = 0;
            if (auto* task = std::get_if<NewRpgInfo::DoQuest>(&botAI->rpgInfo.data))
            {
                id = task->questId;
                journey.PauseQuest(bot, id);
                if (bot->GetQuestStatus(id) == QUEST_STATUS_COMPLETE)
                    BuddyHardcore::Record(bot, "turnin_route_unavailable", id, uint32(disToDest),
                                          botAI->rpgInfo.stuckAttempts);
            }
            if (dest.GetMapId() == bot->GetMapId() && disToDest > 10.f)
                journey.RememberDestination(bot, {dest.GetPositionX(), dest.GetPositionY(), dest.GetPositionZ()}, id);
            journey.CancelShop(bot);
            BuddyHardcore::Record(bot, "replan", id);
            botAI->rpgInfo.Reset();
            // Consume the tick. A false return makes the caller issue a
            // random step immediately, before the new plan is evaluated.
            return true;
        }
'''
    text = text[:start] + alt + text[start:]
    return change(text, 'GetMSTimeDiffToNow(botAI->rpgInfo.stuckTs) >= stuckTime)',
                  'GetMSTimeDiffToNow(botAI->rpgInfo.stuckTs) >= (BuddyHardcore::Find(bot) ? 16000u : stuckTime))')


def player_script(text):
    hook_names = ['ON_PLAYER_KILLED_BY_CREATURE', 'ON_PLAYER_JUST_DIED', 'CAN_RESURRECT', 'ON_LEVEL_CHANGED', 'ON_UPDATE_SKILL',
                  'ON_CREATE_ITEM', 'ON_LOOT_ITEM', 'ON_PLAYER_QUEST_ACCEPT', 'ON_PLAYER_COMPLETE_QUEST']
    hooks = ''.join(f'        PLAYERHOOK_{name},\n' for name in hook_names)
    text = change(text, '        PLAYERHOOK_ON_GIVE_EXP,', hooks + '        PLAYERHOOK_ON_GIVE_EXP,')
    marker = '    void OnPlayerAfterUpdate(Player* player, uint32 diff) override'
    text = change(text, marker, (POLICY / 'Hooks.inc').read_text() + '\n' + marker)
    text = change(text, '            botAI->UpdateAI(diff);',
                  '''            if (auto* member = BuddyHardcore::Find(player))
                if (BuddyHardcore::Tick(player, botAI, *member, diff)) return;
            botAI->UpdateAI(diff);''')
    text = change(text, '        GuildTaskMgr::instance().CheckKillTask(player, killed);',
                  '''        if (killed && BuddyHardcore::Find(player))
            BuddyHardcore::Record(player, "kill", killed->GetEntry());
        GuildTaskMgr::instance().CheckKillTask(player, killed);''')
    text = change(text, 'bool OnPlayerBeforeTeleport(Player* /*player*/, uint32 /*mapid*/, float /*x*/, float /*y*/, float /*z*/,',
                  'bool OnPlayerBeforeTeleport(Player* traveler, uint32 map, float x, float y, float z,')
    text = change(text, 'float /*orientation*/, uint32 /*options*/, Unit* /*target*/) override',
                  'float /*orientation*/, uint32 options, Unit* /*target*/) override')
    text = change(text, '        /* for now commmented out until proven its actually required',
                  '''        if (auto* member = BuddyHardcore::Find(traveler))
        {
            if (BuddyHardcore::Local<BuddyHardcore::Recovery>(*member).home.Permits(traveler, map, x, y, z, options))
                return true;
            BuddyHardcore::Record(traveler, "teleport_blocked");
            return false;
        }
        /* for now commmented out until proven its actually required''')
    text = change(text, 'void AddPlayerbotsScripts()\n{', '''void AddPlayerbotsScripts()
{
#ifdef BUDDY_CAMPAIGN
    new BuddyHardcore::CampaignSpells();
#endif''')
    return '#include "Workshop.h"\n' + text


def maintenance(text):
    return change(text, '    AutoPickTalents();',
                  '    AutoPickTalents();\n    if (BuddyHardcore::Find(bot)) return true;')


def druid_actions(text):
    return guard(text, 'bool CastBuffSpellAction::isUseful()',
                 'if (spell == "dash" && BuddyHardcore::Find(bot)) return false;')


def loot_targets(text):
    # Retain the stock radial scan and retry queue. Classify each campaign object
    # without rolling its loot table. The opening action rechecks live safety.
    marker = '        // The client refuses to use hostile game objects.'
    text = change(text, marker, '''        if (BuddyHardcore::Find(bot))
        {
            auto access = BuddyHardcore::AvailableChest(bot, go);
            if (access == BuddyHardcore::ChestAccess::Ordinary || access == BuddyHardcore::ChestAccess::Quest)
                guid = lootGUID;
            if (access != BuddyHardcore::ChestAccess::Gathering)
                return;
        }
''' + marker)
    marker = '        // Gathering does not need loot rights.'
    text = change(text, marker, '''        if (BuddyHardcore::Find(bot) && creature->HasFlag(UNIT_DYNAMIC_FLAGS, UNIT_DYNFLAG_LOOTABLE)
            && !bot->isAllowedToLoot(creature))
            return false;
''' + marker)
    return '#include "CampaignLoot.h"\n' + text


def loot_movement(text):
    start = text.index('bool MoveToLootAction::Execute(')
    end = text.index('bool MoveOutOfEnemyContactAction::Execute(', start)
    marker = '    float const distance = bot->GetDistance(target);'
    body = change(text[start:end], marker, '''    if (BuddyHardcore::Find(bot) && !BuddyHardcore::LootRouteSafe(bot, target))
    {
        BuddyHardcore::Record(bot, bot->GetFreeInventorySpace() ? "loot_unsafe" : "loot_no_space",
                              loot.guid.GetEntry(), loot.guid.GetCounter());
        availableLoot->DeferLoot(loot.guid);
        context->GetValue<LootObject>("loot target")->Set(LootObject());
        lootWatchGuid.Clear();
        return false;
    }

''' + marker)
    marker = '        availableLoot->DeferLoot(loot.guid);'
    # Only the original movement-watch failure should report an unreachable target.
    ordered = body.rindex(marker)
    body = body[:ordered] + '''        if (BuddyHardcore::Find(bot))
            BuddyHardcore::Record(bot, "loot_unreachable", loot.guid.GetEntry(), loot.guid.GetCounter());
''' + body[ordered:]
    return '#include "CampaignLoot.h"\n' + text[:start] + body + text[end:]


def loot_actions(text):
    marker = '    Creature* creature = botAI->GetCreature(lootObject.guid);'
    text = change(text, marker, '''    if (BuddyHardcore::Find(bot) && !BuddyHardcore::LootRouteSafe(bot, botAI->GetWorldObject(lootObject.guid)))
    {
        BuddyHardcore::Record(bot, bot->GetFreeInventorySpace() ? "loot_unsafe" : "loot_no_space",
                              lootObject.guid.GetEntry(), lootObject.guid.GetCounter());
        return false;
    }

''' + marker)
    marker = '        availableLoot->RetryLoot(guid);'
    text = change(text, marker, '''        if (BuddyHardcore::Find(bot))
            BuddyHardcore::Record(bot, "loot_open_failed", guid.GetEntry(), guid.GetCounter());
''' + marker)
    marker = '    availableLoot->LootOpened(guid);'
    text = change(text, marker, marker + '''
    bool const campaign = BuddyHardcore::Find(bot);
    auto* stockObject = campaign && guid.IsGameObject() ? botAI->GetGameObject(guid) : nullptr;
    bool const questChest = stockObject && stockObject->GetGoType() == GAMEOBJECT_TYPE_CHEST
        && BuddyHardcore::ChestLock(*stockObject->GetGOInfo()) != BuddyHardcore::ChestAccess::Gathering
        && (stockObject->HasGameObjectFlag(GO_FLAG_INTERACT_COND) || BuddyHardcore::QuestChest(*stockObject->GetGOInfo()));
    if (campaign)
        BuddyHardcore::Record(bot, guid.IsGameObject() ? "loot_open_object" : "loot_open_creature",
                              guid.GetEntry(), guid.GetCounter(), items);''')
    old = '''        WorldPacket* packet = new WorldPacket(CMSG_LOOT_MONEY, 0);
        bot->GetSession()->QueuePacket(packet);
        // bot->GetSession()->HandleLootMoneyOpcode(packet);'''
    text = change(text, old, '''        if (campaign)
        {
            uint32 before = bot->GetMoney();
            WorldPacket packet(CMSG_LOOT_MONEY, 0);
            bot->GetSession()->HandleLootMoneyOpcode(packet);
            if (bot->GetMoney() > before)
                BuddyHardcore::Record(bot, "loot_money", guid.GetEntry(), guid.GetCounter(), bot->GetMoney() - before);
        }
        else
        {
''' + ''.join('    ' + line + '\n' for line in old.splitlines()) + '        }')
    marker = '        if (!IsRealPlayer(botAI->GetMaster()) && AI_VALUE(uint8, "bag space") > 80)'
    text = change(text, marker, '''        if (campaign)
        {
            if (questChest && !bot->HasQuestForItem(itemid))
                continue;
            ItemPosCountVec dest;
            if (bot->CanStoreNewItem(INVENTORY_SLOT_BAG_0, NULL_SLOT, dest, itemid, itemcount) != EQUIP_ERR_OK)
                continue;
        }
        else if (!IsRealPlayer(botAI->GetMaster()) && AI_VALUE(uint8, "bag space") > 80)''')
    return '#include "CampaignLoot.h"\n' + text


def restrict_bags(text):
    return guard(text, 'bool BuyAction::BuyItem(VendorItemData const* tItems, ObjectGuid vendorguid, ItemTemplate const* proto)',
                 'if (BuddyHardcore::Find(bot) && proto && proto->Class == ITEM_CLASS_CONTAINER) return false;')


def equip_actions(text):
    text = guard(text, 'void EquipAction::EquipItem(Item* item)',
                 'BuddyHardcore::EquipmentChange const change(bot);')
    marker = '                // Try moving old main hand weapon to offhand if beneficial'
    text = change(text, marker, '''                if (BuddyHardcore::Find(bot) && bot->GetItemByPos(INVENTORY_SLOT_BAG_0, EQUIPMENT_SLOT_MAINHAND) != item)
                    return;

''' + marker)
    return '#include "EquipmentChange.h"\n' + text


def item_usage(text):
    return change(text, 'uint8 bag = INVENTORY_SLOT_BAG_START + 1;', 'uint8 bag = INVENTORY_SLOT_BAG_START;')


def write_if_changed(path, data):
    if not path.exists() or path.read_text() != data:
        path.write_text(data)


def sources(module, output, manager):
    for header in ('CombatRead.h', 'CampaignCombat.h'):
        write_if_changed(output / header, (POLICY / header).read_text())
    for header in ('FieldRotation.h', 'FieldOffense.h', 'LabRisk.h', 'RiskWeights.h'):
        write_if_changed(output / header, (POLICY.parent / 'training' / header).read_text())
    for header in ['Hardcore.h', 'Workshop.h', 'Defense.h', 'Camp.h', 'Retreat.h', 'Rotation.h', 'Survival.h',
                   'Field.h', 'Supplies.h', 'ObjectiveFloor.h', 'Recovery.h', 'DruidTactics.h',
                   'QuestCatalog.h', 'QuestStrategy.h', 'CampaignLoot.h', 'EquipmentChange.h']:
        write_if_changed(output / header, (POLICY / header).read_text())
    parts = {'Script/Playerbots.cpp': player_script,
             'Bot/RandomPlayerbotMgr.cpp': scheduler,
             'Bot/Factory/PlayerbotFactory.cpp': factory,
             'Ai/Base/Actions/AutoMaintenanceOnLevelupAction.cpp': maintenance,
             'Ai/Base/Value/GrindTargetValue.cpp': grinding,
             'Ai/Base/Actions/AttackAction.cpp': attack,
             'Ai/Base/Actions/GenericSpellActions.cpp': druid_actions,
             'Ai/Base/Actions/LootAction.cpp': loot_actions,
             'Ai/Base/Actions/MovementActions.cpp': loot_movement,
             'Ai/Base/Actions/EquipAction.cpp': equip_actions,
             'Ai/Base/Actions/BuyAction.cpp': restrict_bags,
             'Ai/Base/Value/ItemUsageValue.cpp': item_usage,
             'Mgr/Item/LootObjectStack.cpp': loot_targets,
             'Ai/World/Rpg/Action/NewRpgBaseAction.cpp': walking,
             'Ai/World/Rpg/Action/NewRpgAction.cpp': quest_action}
    for path, transform in parts.items():
        src = module / path
        original = manager if transform is scheduler else src.read_text()
        yield src, '#include "Hardcore.h"\n' + transform(original)
