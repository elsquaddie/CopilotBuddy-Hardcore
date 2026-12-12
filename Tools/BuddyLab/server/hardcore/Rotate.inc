    // Called on the world thread before RandomPlayerbotMgr copies currentBots.
    // Read the retirement marker on startup and the atomic death flag in play.
    bool created = false;
    for (auto& slot : BuddyHardcore::Cohort().slots)
    {
        uint32 id = slot.guid;
        auto guid = ObjectGuid::Create<HighGuid::Player>(id);
        auto* bot = GetPlayerBot(guid);
        if (bot && !slot.retired && !slot.completed && bot->GetLevel() >= BuddyHardcore::Goal
            && bot->IsAlive() && !bot->IsInCombat() && bot->getAttackers().empty() && !bot->IsInFlight())
        {
            bot->SaveToDB(false, false);
            BuddyHardcore::Record(bot, "goal");
            std::ofstream(BuddyHardcore::Completed(id)) << std::time(nullptr) << '\n';
            slot.completed = true;
        }
        if (slot.retired || slot.completed)
        {
            // Remove eligibility before the next login pass, even when logout
            // or an earlier asynchronous login needs another tick to finish.
            currentBots.erase(id);
            if (botLoading.contains(guid))
                continue;
            if (bot)
            {
                LogoutPlayerBot(guid);
                continue;
            }
            if (slot.completed || slot.retry > std::time(nullptr))
                continue;
            if (!slot.pending)
            {
                if (created)
                    continue;
                auto const* old = sCharacterCache->GetCharacterCacheByGuid(guid);
                created = true;
                slot.pending = old ? BuddyHardcore::NewAttempt(old->Class) : 0;
                if (!slot.pending)
                    slot.retry = std::time(nullptr) + 3;
                continue;
            }
            if (!BuddyHardcore::ConfirmAttempt(slot))
                continue;
            SetEventValue(id, "add", 0, 0);
            id = slot.guid;
            guid = ObjectGuid::Create<HighGuid::Player>(id);
        }
        if (currentBots.contains(id))
            continue;
        uint32 account = sCharacterCache->GetCharacterAccountIdByGuid(guid);
        if (!account)
            continue;
        if (!sPlayerbotAIConfig.IsInRandomAccountList(account))
            sPlayerbotAIConfig.RandomBotAccounts.push_back(account);
        if (!GetEventValue(id, "add"))
            SetEventValue(id, "add", 1, YEAR);
        currentBots.insert(id);
    }
