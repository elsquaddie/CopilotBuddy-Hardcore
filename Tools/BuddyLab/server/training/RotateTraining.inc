    // The world thread alone creates replacements and commits the roster.
    BuddyHardcore::Training::Duel(BuddyHardcore::Root);
    bool created = false;
    auto now = std::time(nullptr);
    // Reconcile a committed, delayed replacement once at startup. The normal
    // ConfirmAttempt path still verifies the pristine GUID and its placement.
    static bool reconciled = false;
    if (!reconciled)
    {
        reconciled = true;
        auto slots = BuddyHardcore::Cohort().slots;
        for (auto& slot : slots)
        {
            if (!slot.rotationFailed || !(slot.retired || slot.roundEnded) || slot.setupFailed)
                continue;
            std::ifstream marker(BuddyHardcore::Training::BlockedPath(BuddyHardcore::Root, slot.guid.load()));
            std::string line;
            constexpr char prefix[] = "pending replacement was not confirmed ";
            if (!std::getline(marker, line) || line.rfind(prefix, 0) != 0)
                continue;
            auto suffix = line.substr(sizeof(prefix) - 1);
            uint32 candidate = uint32(std::strtoul(suffix.c_str(), nullptr, 10));
            if (!candidate || suffix != std::to_string(candidate) || std::any_of(slots.begin(), slots.end(),
                [candidate](auto const& other) { return other.guid == candidate || other.pending == candidate; }))
                continue;
            if (!CharacterDatabase.Query("SELECT guid FROM characters WHERE guid={} AND online=0 AND level=1 "
                "AND xp=0 AND totaltime=0 AND money=0 AND health>0 AND death_expire_time=0", candidate))
                continue;
            slot.pending = candidate;
            slot.pendingUntil = now + 900;
            slot.rotationFailed = false;
        }
    }
    for (auto& slot : BuddyHardcore::Cohort().slots)
    {
        uint32 id = slot.guid;
        auto guid = ObjectGuid::Create<HighGuid::Player>(id);
        auto* bot = GetPlayerBot(guid);
        if (bot && slot.roundEnded && !slot.retired && !botLoading.contains(guid))
        {
            // The map workers have joined. Recheck live flags before logout.
            if (bot->isDead())
                BuddyHardcore::Retire(bot, slot);
            else if (!bot->IsInWorld() || bot->IsInCombat() || bot->GetVictim() || !bot->getAttackers().empty()
                || bot->isMoving() || bot->IsFalling() || bot->IsInFlight() || bot->IsInWater() || bot->GetTransport()
                || bot->IsNonMeleeSpellCast(false))
            {
                slot.roundEnded = false;
                continue;
            }
            else
            {
                auto path = BuddyHardcore::Training::RoundPath(BuddyHardcore::Root, id);
                auto pending = path + ".next";
                std::ofstream marker(pending);
                marker << now << '\n';
                marker.close();
                if (!marker || std::rename(pending.c_str(), path.c_str()) != 0)
                {
                    slot.roundEnded = false;
                    continue;
                }
                auto const& round = slot.roundExit;
                if (round.exhaustion)
                    BuddyHardcore::Record(bot, "training_exhausted", round.exhaustion, round.idle, round.fights);
                BuddyHardcore::Record(bot, "round_end", round.fights, round.kills, round.elapsed);
            }
        }
        if (slot.retired || slot.roundEnded || slot.setupFailed || slot.rotationFailed)
        {
            currentBots.erase(id);
            if (botLoading.contains(guid))
                continue;
            if (bot)
            {
                LogoutPlayerBot(guid);
                continue;
            }
            if (slot.setupFailed || slot.rotationFailed || slot.retry > now)
                continue;
            if (!slot.pending)
            {
                if (created)
                    continue;
                created = true;
                bool duel = BuddyHardcore::Training::DuelSlot(BuddyHardcore::Root, slot.index);
                bool provisioning = false;
                slot.pending = BuddyHardcore::NewAttempt(duel ? CLASS_MAGE : CLASS_DRUID, &provisioning);
                slot.retry = now + (slot.pending ? 0 : 4);
                slot.pendingUntil = now + 900;
                if (!slot.pending && !provisioning && ++slot.rotationFailures >= 8)
                {
                    slot.rotationFailed = true;
                    std::ofstream(BuddyHardcore::Training::BlockedPath(BuddyHardcore::Root, id))
                        << "creation failed\n";
                }
                continue;
            }
            if (!BuddyHardcore::ConfirmAttempt(slot))
            {
                slot.retry = now + 3;
                if (slot.pendingUntil <= now)
                {
                    slot.rotationFailed = true;
                    std::ofstream(BuddyHardcore::Training::BlockedPath(BuddyHardcore::Root, id))
                        << "pending replacement was not confirmed " << slot.pending << '\n';
                }
                continue;
            }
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
