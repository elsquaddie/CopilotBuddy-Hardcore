    // Only select a new job when the preceding one has actually yielded control.
    if (auto* member = BuddyHardcore::Find(bot); member
        && std::find(candidateStatus.begin(), candidateStatus.end(), RPG_DO_QUEST) != candidateStatus.end())
    {
        auto& journey = BuddyHardcore::Local<BuddyHardcore::Journey>(*member);
        auto& travel = BuddyHardcore::Local<BuddyHardcore::QuestTravel>(*member);
        travel.Visit(bot);
        auto near = BuddyHardcore::Watch(bot, 80.f);
        uint32 best = 0;
        uint32 resume = journey.plannedQuest;
        auto priorityFor = [resume](uint32 quest, uint8 priority) -> uint8 {
            return quest == resume && priority < 5 ? uint8(priority + 1) : priority;
        };
        uint8 bestPriority = 0;
        float score = FLT_MAX;
        float elevationChange = 0;
        WorldPosition destination;
        int32 objective = 0;
        uint32 pendingLocal = 0;
        ObjectGuid selectedGiver;
        std::optional<std::vector<WorldObject*>> givers;
        for (uint8 slot = 0; slot < MAX_QUEST_LOG_SIZE; ++slot)
        {
            uint32 id = bot->GetQuestSlotQuestId(slot);
            if (!id)
                continue;
            auto* quest = sObjectMgr->GetQuestTemplate(id);
            if (!quest)
                continue;
            if (journey.Delayed(bot, id))
            {
                auto const& pause = journey.delays.at(id);
                if (pause.failures == 1 && quest->GetZoneOrSort() == int32(bot->GetZoneId()))
                    pendingLocal = id;
                continue;
            }
            auto status = bot->GetQuestStatus(id);
            bool ready = status == QUEST_STATUS_COMPLETE;
            if (!ready && (status != QUEST_STATUS_INCOMPLETE || botAI->lowPriorityQuest.count(id)))
                continue;
            int difference = int(bot->GetQuestLevel(quest)) - int(bot->GetLevel());
            if (!ready && !BuddyHardcore::SoloWorldQuest(bot, *quest))
                continue;
            if (ready)
            {
                if (travel.RewardCooling(bot, id))
                    continue;
                if (!BuddyHardcore::AvailableReward(bot, *quest))
                {
                    travel.ReportRewardBlocked(bot, id);
                    continue;
                }
                if (!givers)
                    givers = BuddyHardcore::NearbyQuestGivers(bot);
                bool reachableGiver = false;
                for (auto* giver : *givers)
                {
                    if (!giver->hasInvolvedQuest(id) || journey.SkipGiver(giver->GetGUID())
                        || botAI->rpgInfo.ignoredQuestGivers.count(giver->GetGUID()))
                        continue;
                    auto position = BuddyHardcore::LocationOf(giver);
                    bool interactable = bot->CanInteractWithQuestGiver(giver);
                    if (!interactable && journey.DestinationBlocked(bot, position))
                        continue;
                    float danger = BuddyHardcore::Exposure(bot, position.x, position.y, position.z);
                    float risk = BuddyHardcore::TravelCost(bot, position, near);
                    if (!interactable && (danger >= .5f || risk >= 80.f))
                        continue;
                    reachableGiver = true;
                    uint8 priority = priorityFor(id, interactable ? 5 : 4);
                    float cost = bot->GetExactDist(giver) + risk + 110.f * danger - 20.f;
                    if (priority < bestPriority || (priority == bestPriority && cost >= score))
                        continue;
                    best = id;
                    bestPriority = priority;
                    destination = WorldPosition(bot->GetMapId(), position.x, position.y, position.z);
                    objective = BuddyHardcore::PlannedTurnIn;
                    selectedGiver = giver->GetGUID();
                    score = cost;
                    elevationChange = 0;
                }
                if (reachableGiver)
                    continue;
                auto catalog = BuddyHardcore::SelectCatalogSource(bot, journey, travel, near, id);
                if (catalog.source)
                {
                    uint8 priority = priorityFor(id, catalog.local ? 4 : 2);
                    float cost = catalog.score - 20.f;
                    if (priority > bestPriority || (priority == bestPriority && cost < score))
                    {
                        best = id;
                        bestPriority = priority;
                        destination = BuddyHardcore::SourcePosition(*catalog.source);
                        objective = BuddyHardcore::PlannedTurnIn;
                        selectedGiver.Clear();
                        score = cost;
                        elevationChange = 0;
                    }
                    continue;
                }
            }
            std::vector<POIInfo> points;
            if (!GetQuestPOIPosAndObjectiveIdx(id, points, true))
                continue;
            for (auto const& spot : points)
            {
                if (!ready)
                {
                    auto support = BuddyHardcore::WorkObjective(bot, *quest, spot.objectiveIdx);
                    if (support != BuddyHardcore::ObjectiveSupport::Workable)
                    {
                        journey.ReportUnsupported(bot, id, uint32(spot.objectiveIdx), support);
                        continue;
                    }
                }
                float x = spot.pos.x, y = spot.pos.y;
                float ground = std::max(bot->GetMap()->GetHeight(x, y, MAX_HEIGHT), bot->GetMap()->GetWaterLevel(x, y));
                float correction = BuddyHardcore::ObjectiveFloor(bot, id, spot.objectiveIdx, x, y, ground);
                if (!std::isfinite(ground) || ground <= INVALID_HEIGHT || journey.DestinationBlocked(bot, {x, y, ground}))
                    continue;
                float distance = bot->GetDistance2d(x, y);
                // A close objective can share a return trip. Give completed jobs
                // priority over long detours, and prefer safer objectives.
                float cost = ready ? distance - 20.f : distance + 13.f * std::max(0, difference + 2);
                float danger = BuddyHardcore::Exposure(bot, x, y, ground);
                if (!ready && danger >= .65f && difference >= -1)
                    continue;
                cost += danger * (ready ? 110.f : 360.f);
                float travelRisk = BuddyHardcore::TravelCost(bot, {x, y, ground}, near);
                cost += travelRisk;
                bool local = bot->GetMap()->GetZoneId(bot->GetPhaseMask(), x, y, ground) == bot->GetZoneId();
                uint8 priority = priorityFor(id, local ? 4 : (ready ? 2 : 1));
                if (priority > bestPriority || (priority == bestPriority && cost < score))
                {
                    best = id;
                    bestPriority = priority;
                    destination = WorldPosition(bot->GetMapId(), x, y, ground);
                    objective = ready ? BuddyHardcore::PlannedTurnIn : spot.objectiveIdx;
                    selectedGiver.Clear();
                    score = cost;
                    elevationChange = correction;
                }
            }
        }
        auto now = std::time(nullptr);
        // Bound a cycle across *different* stalled quests. Prefer a nearby
        // hand-in and never leave the current task to start a new pull.
        auto localTarget = [&]() {
            auto* target = BuddyHardcore::NearbyExperience(bot, journey, near);
            if (!target)
                return false;
            auto pos = BuddyHardcore::LocationOf(target);
            travel.source = nullptr;
            journey.turnInGiver.Clear();
            journey.turnInQuest = 0;
            botAI->rpgInfo.ChangeToGoGrind(WorldPosition(bot->GetMapId(), pos.x, pos.y, pos.z));
            BuddyHardcore::Record(bot, "plan_local_xp", target->GetEntry(), uint32(bot->GetExactDist(target)));
            return true;
        };
        if (bestPriority < 5 && (!best || bot->GetExactDist(destination) > 95.f)
            && now >= journey.nextLocalAttempt && BuddyHardcore::NormalSpace(bot) > 2)
        {
            uint32 failed = 0;
            for (auto const& [id, pause] : journey.delays)
                if (pause.forget > now && pause.mark == BuddyHardcore::Journey::Mark(bot, id))
                    failed += pause.failures;
            if (failed >= 3 && localTarget())
            {
                journey.nextLocalAttempt = now + 60;
                BuddyHardcore::Record(bot, "route_alternative", best, failed);
                return true;
            }
        }
        if (bestPriority < 5 && now >= travel.scanAfter)
        {
            travel.scanAfter = now + 8;
            auto offer = BuddyHardcore::SelectCatalogSource(bot, journey, travel, near);
            if (offer.source && (offer.local ? bestPriority < 4 || offer.score + 12.f < score : !best))
            {
                travel.source = offer.source;
                travel.sinceArrival = 0;
                journey.turnInGiver.Clear();
                journey.turnInQuest = 0;
                botAI->rpgInfo.ChangeToGoCamp(BuddyHardcore::SourcePosition(*offer.source));
                BuddyHardcore::Record(bot, offer.local ? "plan_quest_offer" : "plan_region",
                                      offer.source->quest, bot->GetZoneId(), offer.source->zone);
                return true;
            }
        }
        travel.source = nullptr;
        if (!best && pendingLocal)
        {
            if (now >= travel.regionReportAfter)
            {
                travel.regionReportAfter = now + 60;
                BuddyHardcore::Record(bot, "region_wait_local", pendingLocal, bot->GetZoneId());
            }
            candidateStatus.erase(std::remove(candidateStatus.begin(), candidateStatus.end(), RPG_GO_CAMP), candidateStatus.end());
        }
        if (best)
        {
            journey.plannedQuest = best;
            botAI->rpgInfo.ChangeToDoQuest(best, sObjectMgr->GetQuestTemplate(best));
            auto& task = std::get<NewRpgInfo::DoQuest>(botAI->rpgInfo.data);
            task.pos = destination;
            task.objectiveIdx = objective;
            journey.turnInGiver = selectedGiver;
            journey.turnInQuest = selectedGiver ? best : 0;
            if (elevationChange > 0)
                BuddyHardcore::Record(bot, "floor_target", best, uint32(elevationChange), uint32(objective));
            BuddyHardcore::Record(bot, "plan_quest", best, bot->GetQuestStatus(best), bestPriority);
            return true;
        }
        journey.turnInGiver.Clear();
        journey.turnInQuest = 0;
        // Don't fall back to an unsafe quest in the upstream random draw.
        candidateStatus.erase(std::remove(candidateStatus.begin(), candidateStatus.end(), RPG_DO_QUEST), candidateStatus.end());
        if (std::find(candidateStatus.begin(), candidateStatus.end(), RPG_GO_GRIND) != candidateStatus.end() && localTarget())
            return true;
    }
