        if (BuddyHardcore::Find(bot) && !bot->IsInCombat())
        {
            // Existing attackers were returned above. Only veto voluntary pulls.
            if (BuddyHardcore::Provisioning(bot) || !BuddyHardcore::SafePull(bot, unit, surroundings))
                continue;
            auto* task = std::get_if<NewRpgInfo::DoQuest>(&botAI->rpgInfo.data);
            if (task && (bot->GetQuestStatus(task->questId) == QUEST_STATUS_COMPLETE
                         || (!needForQuest(unit) && !task->lastReachPOI)))
                continue;
            if (task && BuddyHardcore::QuestInteraction(*task->quest, task->objectiveIdx).entry == unit->GetEntry())
                continue;
        }
