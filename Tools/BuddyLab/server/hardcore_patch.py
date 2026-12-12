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
    start = text.index('bool NewRpgDoQuestAction::DoIncompleteQuest(')
    end = text.index('bool NewRpgDoQuestAction::DoCompletedQuest(', start)
    marker = '        // double check for GetQuestPOIPosAndObjectiveIdx'
    body = change(text[start:end], marker,
                  '        BuddyHardcore::ObjectiveFloor(bot, questId, objectiveIdx, dx, dy, dz);\n' + marker)
    return '#include "ObjectiveFloor.h"\n' + text[:start] + body + text[end:]


def walking(text):
    text = '#include "Field.h"\n#include "ObjectiveFloor.h"\n' + text
    text = guard(text, 'bool NewRpgBaseAction::SearchQuestGiverAndAcceptOrReward()',
                 'if (BuddyHardcore::Provisioning(bot)) return false;')
    marker = '    std::vector<NewRpgStatus> availableStatus;'
    text = change(text, marker, (POLICY / 'ChooseQuest.inc').read_text() + '\n' + marker)
    start = text.index('        // No meaningful progress toward dest')
    end = text.index('        return bot->TeleportTo(dest);', start)
    alt = '''        if (BuddyHardcore::Find(bot))
        {
            // Leave the failed destination. Never cross a wall by teleporting.
            auto& journey = BuddyHardcore::Local<BuddyHardcore::Journey>(*BuddyHardcore::Find(bot));
            uint32 id = 0;
            if (auto* task = std::get_if<NewRpgInfo::DoQuest>(&botAI->rpgInfo.data))
            {
                id = task->questId;
                journey.PauseQuest(bot, id);
            }
            journey.CancelShop(bot);
            BuddyHardcore::Record(bot, "replan", id);
            botAI->rpgInfo.Reset();
            botAI->rpgInfo.ChangeToWanderRandom();
            return false;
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
    text = change(text, 'bool OnPlayerBeforeTeleport(Player* /*player*/,', 'bool OnPlayerBeforeTeleport(Player* traveler,')
    text = change(text, '        /* for now commmented out until proven its actually required',
                  '''        if (BuddyHardcore::Find(traveler))
        {
            BuddyHardcore::Record(traveler, "teleport_blocked");
            return false;
        }
        /* for now commmented out until proven its actually required''')
    return '#include "Workshop.h"\n' + text


def maintenance(text):
    return change(text, '    AutoPickTalents();',
                  '    AutoPickTalents();\n    if (BuddyHardcore::Find(bot)) return true;')


def write_if_changed(path, data):
    if not path.exists() or path.read_text() != data:
        path.write_text(data)


def sources(module, output, manager):
    for header in ['Hardcore.h', 'Workshop.h', 'Defense.h', 'Camp.h', 'Retreat.h', 'Rotation.h', 'Survival.h', 'Field.h', 'Supplies.h', 'ObjectiveFloor.h']:
        write_if_changed(output / header, (POLICY / header).read_text())
    parts = {'Script/Playerbots.cpp': player_script,
             'Bot/RandomPlayerbotMgr.cpp': scheduler,
             'Bot/Factory/PlayerbotFactory.cpp': factory,
             'Ai/Base/Actions/AutoMaintenanceOnLevelupAction.cpp': maintenance,
             'Ai/Base/Value/GrindTargetValue.cpp': grinding,
             'Ai/Base/Actions/AttackAction.cpp': attack,
             'Ai/World/Rpg/Action/NewRpgBaseAction.cpp': walking,
             'Ai/World/Rpg/Action/NewRpgAction.cpp': quest_action}
    for path, transform in parts.items():
        src = module / path
        original = manager if transform is scheduler else src.read_text()
        yield src, '#include "Hardcore.h"\n' + transform(original)
