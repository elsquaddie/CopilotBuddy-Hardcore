    // Only select a new job when the preceding one has actually yielded control.
    if (BuddyHardcore::Find(bot) && std::find(candidateStatus.begin(), candidateStatus.end(), RPG_DO_QUEST) != candidateStatus.end())
    {
        auto& journey = BuddyHardcore::Local<BuddyHardcore::Journey>(*BuddyHardcore::Find(bot));
        auto near = BuddyHardcore::Watch(bot, 80.f);
        uint32 best = 0;
        float score = FLT_MAX;
        float elevationChange = 0;
        WorldPosition destination;
        int32 objective = 0;
        for (uint8 slot = 0; slot < MAX_QUEST_LOG_SIZE; ++slot)
        {
            uint32 id = bot->GetQuestSlotQuestId(slot);
            if (!id || botAI->lowPriorityQuest.count(id) || journey.Delayed(bot, id))
                continue;
            auto* quest = sObjectMgr->GetQuestTemplate(id);
            if (!quest)
                continue;
            auto status = bot->GetQuestStatus(id);
            bool ready = status == QUEST_STATUS_COMPLETE;
            if (!ready && status != QUEST_STATUS_INCOMPLETE)
                continue;
            int difference = int(bot->GetQuestLevel(quest)) - int(bot->GetLevel());
            if (!ready && (difference > 1 || quest->GetSuggestedPlayers() > 1))
                continue;
            std::vector<POIInfo> points;
            if (!GetQuestPOIPosAndObjectiveIdx(id, points, true))
                continue;
            for (auto const& spot : points)
            {
                float x = spot.pos.x, y = spot.pos.y;
                float ground = std::max(bot->GetMap()->GetHeight(x, y, MAX_HEIGHT), bot->GetMap()->GetWaterLevel(x, y));
                float correction = BuddyHardcore::ObjectiveFloor(bot, id, spot.objectiveIdx, x, y, ground);
                if (journey.Blocked(bot, x, y))
                    continue;
                float distance = bot->GetDistance2d(x, y);
                // A close objective can share a return trip. Give completed jobs
                // priority over long detours, and prefer safer objectives.
                float cost = ready ? 0.30f * distance : 55.f + distance + 13.f * std::max(0, difference + 2);
                float danger = BuddyHardcore::Exposure(bot, x, y, ground);
                if (!ready && danger >= .65f && difference >= -1)
                    continue;
                cost += danger * (ready ? 110.f : 360.f);
                cost += BuddyHardcore::TravelCost(bot, {x, y, ground}, near);
                if (cost < score)
                {
                    best = id;
                    destination = WorldPosition(bot->GetMapId(), x, y, ground);
                    objective = spot.objectiveIdx;
                    score = cost;
                    elevationChange = correction;
                }
            }
        }
        if (best)
        {
            botAI->rpgInfo.ChangeToDoQuest(best, sObjectMgr->GetQuestTemplate(best));
            // Use the objective we scored instead of drawing a second random
            // point that can be on the other side of the dangerous area.
            if (objective >= 0)
            {
                auto& task = std::get<NewRpgInfo::DoQuest>(botAI->rpgInfo.data);
                task.pos = destination;
                task.objectiveIdx = objective;
            }
            if (elevationChange > 0)
                BuddyHardcore::Record(bot, "floor_target", best, uint32(elevationChange), uint32(objective));
            BuddyHardcore::Record(bot, "plan_quest", best, bot->GetQuestStatus(best));
            return true;
        }
        // Don't fall back to an unsafe quest in the upstream random draw.
        candidateStatus.erase(std::remove(candidateStatus.begin(), candidateStatus.end(), RPG_DO_QUEST), candidateStatus.end());
    }
