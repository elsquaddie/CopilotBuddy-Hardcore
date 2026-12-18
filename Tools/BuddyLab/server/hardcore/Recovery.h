#pragma once
#include "Retreat.h"
#include "Supplies.h"
#include "QuestStrategy.h"
#include "QuestDef.h"
#include "SpellHistory.h"
#include <deque>
#include <optional>

namespace BuddyHardcore
{
// Incidental kills, cash and inventory changes do not advance an itinerary.
struct ActivityMark
{
    uint32 map;
    uint32 objectives = 0;
    std::array<uint32, MAX_QUEST_LOG_SIZE> entries{};

    explicit ActivityMark(Player* p) : map(p->GetMapId())
    {
        auto const& log = p->getQuestStatusMap();
        for (uint8 i = 0; i < MAX_QUEST_LOG_SIZE; ++i)
        {
            uint32 id = p->GetQuestSlotQuestId(i);
            if (!id)
                continue;
            auto it = log.find(id);
            if (it == log.end())
                continue;
            entries[i] = id * 16 + it->second.Status;
            for (auto value : it->second.CreatureOrGOCount)
                objectives += value;
            for (auto value : it->second.ItemCount)
                objectives += value;
        }
    }

    bool operator==(ActivityMark const&) const = default;
};

// Recover the direction of a settlement after a loop. The route to the
// settlement only supplies a heading. Check every actual step separately.
inline float ExitHeading(Player* p, float fallback, float& climb)
{
    float nearest = 1500.f;
    auto* own = p->GetFactionTemplateEntry();
    for (auto const& spot : Shops())
    {
        if (spot.map != p->GetMapId() || !(spot.phase & p->GetPhaseMask()))
            continue;
        float d = p->GetExactDist(spot.position);
        if (d >= nearest || d < 45.f)
            continue;
        auto* other = sFactionTemplateStore.LookupEntry(spot.faction);
        if (own && other && other->IsFriendlyTo(*own))
        {
            nearest = d;
            fallback = p->GetAngle(&spot.position);
            climb = std::clamp((spot.position.GetPositionZ() - p->GetPositionZ()) / 20.f, -1.f, 1.f);
        }
    }
    return fallback;
}

inline bool StepOut(Player* p, Trail& t, Journey const& trip, float heading, uint32 attempt, Position const& origin,
                   std::deque<Position> const& visited)
{
    auto near = Watch(p, 80.f);
    auto revisits = [&visited](Position const& end)
    {
        return std::any_of(visited.begin(), visited.end(), [&end](Position const& previous)
        {
            return end.GetExactDist(previous) < 7.f;
        });
    };
    auto candidate = [&](Position const& end)
    {
        return !revisits(end) && !trip.DestinationBlocked(p, {end.GetPositionX(), end.GetPositionY(), end.GetPositionZ()});
    };
    Route best;
    if (attempt == 1)
    {
        for (auto const& old : t.path)
            if (p->GetExactDist(old) >= 10.f && p->GetExactDist(old) <= 28.f && candidate(old))
                Consider(p, near, best, old, false, 16.f);
    }
    float climb = 0;
    if (attempt > 1)
        heading = ExitHeading(p, heading, climb);
    for (float radius : {30.f, 22.f, 12.f, 7.f})
    {
        if (best.usable)
            break;
        if (attempt == 1 && radius == 30.f)
            continue;
        for (int i = 0; i < 16; ++i)
        {
            float angle = heading + i * .39269908f;
            float x = p->GetPositionX() + radius * std::cos(angle);
            float y = p->GetPositionY() + radius * std::sin(angle);
            float reach = std::min(20.f, .93f * radius);
            float z = p->GetMap()->GetHeight(x, y, p->GetPositionZ() + reach, true, 2.f * reach);
            if (!std::isfinite(z) || std::abs(z - p->GetPositionZ()) > reach)
                continue;
            Position end(x, y, z);
            if (!candidate(end))
                continue;
            float gain = end.GetExactDist(origin) - p->GetExactDist(origin);
            float bias = attempt == 1 ? 0.f : std::clamp(gain, -25.f, 25.f) * 1.8f;
            Consider(p, near, best, end, false, bias + (attempt == 1 ? 8.f : 24.f) * std::cos(angle - heading));
        }
        if (best.usable)
            break;
    }
    if (!best.usable && attempt > 1 && FindGroundExit(p, near, heading, climb, best.points, nullptr,
        [&](G3D::Vector3 const& end) {
            Position pos(end.x, end.y, end.z);
            // A stale long-range heading isn't a collision. After repeated
            // failures allow a local exit across it only on sampled ground.
            // FindGroundExit still rejects steep steps, patrols and real pulls.
            return attempt >= 3 ? !revisits(pos) && pos.GetExactDist(origin) > 9.f : candidate(pos);
        }))
    {
        auto const& end = best.points.back();
        best.usable = true;
        Record(p, "surface_path", uint32(best.points.size()), attempt, uint32(std::abs(end.z - p->GetPositionZ())));
    }
    if (!best.usable)
        return false;
    Halt(p);
    t.moving = 10000;
    t.check = 200;
    p->GetMotionMaster()->MoveSplinePath(&best.points);
    return true;
}

// Last resort for repeated local failures. A successful item request
// does not prove that the spell completed or that we arrived at the inn.
struct HomeReturn
{
    static constexpr uint32 item = 6948, spell = 8690;
    enum class Result { Idle, Casting, Arrived };
    enum class Block { Busy = 1, Health, NearBind, NoItem, Cooldown, Patrol };
    std::time_t deadline = 0, retry = 0, reportAfter = 0;
    uint32 quest = 0;
    uint32 threatCheck = 0;
    bool casting = false;

    bool Permits(Player* p, uint32 map, float x, float y, float z, uint32 options) const
    {
        return casting && deadline > std::time(nullptr) && (options & TELE_TO_SPELL)
            && !p->IsInCombat() && p->getAttackers().empty() && map == p->m_homebindMapId
            && std::abs(x - p->m_homebindX) < .5f && std::abs(y - p->m_homebindY) < .5f
            && std::abs(z - p->m_homebindZ) < .5f;
    }

    static bool NearHome(Player* p, float limit)
    {
        return p->GetMapId() == p->m_homebindMapId
            && p->GetExactDist(p->m_homebindX, p->m_homebindY, p->m_homebindZ) < limit;
    }

    bool ReportBlock(Player* p, uint32 id, Block reason, uint32 detail = 0)
    {
        auto now = std::time(nullptr);
        if (now >= reportAfter)
        {
            reportAfter = now + 15;
            Record(p, "home_blocked", id, uint32(reason), detail);
        }
        return false;
    }

    bool Begin(Player* p, PlayerbotAI* ai, uint32 id, uint32 failures)
    {
        auto now = std::time(nullptr);
        if (now < retry || deadline)
            return false;
        if (p->IsInCombat() || !p->getAttackers().empty() || p->IsNonMeleeSpellCast(false)
            || p->IsFalling() || p->GetTransport() || p->GetLootGUID())
            return ReportBlock(p, id, Block::Busy);
        if (!Healthy(p))
            return ReportBlock(p, id, Block::Health);
        if (NearHome(p, 120.f))
            return ReportBlock(p, id, Block::NearBind);
        if (!p->HasItemCount(item, 1, false))
            return ReportBlock(p, id, Block::NoItem);
        if (p->GetSpellHistory()->HasCooldown(spell))
            return ReportBlock(p, id, Block::Cooldown);
        if (uint32 threat = ChannelThreat(p))
            return ReportBlock(p, id, Block::Patrol, threat);
        Halt(p);
        retry = now + 120;
        if (!UseHearthStone(ai).Execute(Event("hearthstone")))
        {
            Record(p, "home_rejected", id, failures);
            return false;
        }
        quest = id;
        threatCheck = 200;
        casting = false;
        deadline = now + 18;
        Record(p, "home_request", id, failures);
        return true;
    }

    Result Wait(Player* p, PlayerbotAI* ai, uint32 elapsed, bool fighting, Trail& trail, Journey& trip)
    {
        if (!deadline)
            return Result::Idle;
        if (p->IsBeingTeleported() || !p->IsInWorld())
            return Result::Idle; // the normal teleport acknowledgement must still run
        if (NearHome(p, 18.f))
        {
            trail = Trail{};
            trip.ArrivedHome();
            ai->rpgInfo.Reset();
            ai->rpgInfo.SetMoveFarTo(WorldPosition());
            ai->SetNextCheckDelay(0);
            Record(p, "home_arrived", quest);
            deadline = 0;
            casting = false;
            return Result::Arrived;
        }
        threatCheck -= std::min(elapsed, threatCheck);
        uint32 threat = 0;
        if (!fighting && !threatCheck)
        {
            threat = ChannelThreat(p);
            threatCheck = 200;
        }
        if (!fighting && !threat && std::time(nullptr) < deadline)
        {
            auto* active = p->GetCurrentSpell(CURRENT_GENERIC_SPELL);
            casting = active && active->GetSpellInfo()->Id == spell;
            return Result::Casting;
        }
        p->InterruptNonMeleeSpells(false, spell);
        Record(p, "home_unconfirmed", quest, fighting, threat);
        ai->SetNextCheckDelay(0);
        deadline = 0;
        casting = false;
        return Result::Idle;
    }
};

struct Recovery
{
    static constexpr float LocalRadius = 58.f;
    struct FailedNeighborhood
    {
        Position center;
        bool left = false;
        bool revisited = false;
    };

    HomeReturn home;
    bool boxedIn = false;
    uint32 exitCheck = 0;
    std::optional<ActivityMark> previous;
    Position anchor;
    Position origin;
    uint32 stationary = 0;
    uint32 attempts = 0;
    uint32 unproductive = 0;
    uint32 stepQuest = 0;
    bool pending = false;
    std::time_t yieldUntil = 0;
    uint32 failedLegs = 0;
    std::deque<Position> visited;
    WorldPosition routeGoal;
    float routeRemaining = 0;
    std::optional<float> pathRemaining;
    Position routeSample;
    std::deque<FailedNeighborhood> failedNeighborhoods;
    uint32 loopRevisits = 0;

    void ObserveNeighborhoods(Player* p)
    {
        for (auto& area : failedNeighborhoods)
            if (!area.left && p->GetExactDist(area.center) > LocalRadius)
                area.left = true;
    }

    bool RevisitFailedNeighborhood(Position const& at)
    {
        auto nearby = [&at](FailedNeighborhood const& area) { return at.GetExactDist(area.center) < 14.f; };
        auto found = std::find_if(failedNeighborhoods.begin(), failedNeighborhoods.end(), nearby);
        if (found == failedNeighborhoods.end())
        {
            if (failedNeighborhoods.size() == 16)
                failedNeighborhoods.pop_front();
            failedNeighborhoods.push_back({at});
            return false;
        }
        if (found->left)
        {
            found->left = false;
            found->revisited = true;
            ++loopRevisits;
        }
        return found->revisited && loopRevisits >= 2;
    }

    void Restart(Player* p, Journey& trip)
    {
        boxedIn = false;
        exitCheck = 0;
        anchor = origin = p->GetPosition();
        stationary = attempts = unproductive = failedLegs = 0;
        pending = false;
        yieldUntil = 0;
        routeGoal = WorldPosition();
        pathRemaining.reset();
        visited.clear();
        failedNeighborhoods.clear();
        loopRevisits = 0;
        trip.stalledGiver.Clear();
    }

    static WorldPosition RouteTarget(NewRpgInfo const& info)
    {
        if (auto const* task = std::get_if<NewRpgInfo::DoQuest>(&info.data))
            return task->pos;
        if (auto const* camp = std::get_if<NewRpgInfo::GoCamp>(&info.data))
            return camp->pos;
        if (auto const* grind = std::get_if<NewRpgInfo::GoGrind>(&info.data))
            return grind->pos;
        return info.moveFarPos;
    }

    bool RouteProgress(Player* p, WorldPosition const& goal)
    {
        if (goal == WorldPosition() || goal.GetMapId() != p->GetMapId())
            return false;
        float remaining = p->GetExactDist(goal);
        if (!(goal == routeGoal))
        {
            routeGoal = goal;
            routeRemaining = remaining;
            routeSample = p->GetPosition();
            pathRemaining = LocalRouteRemaining(p, goal);
            return false;
        }
        if (p->GetExactDist(routeSample) < 2.f)
            return false;
        routeSample = p->GetPosition();
        auto path = LocalRouteRemaining(p, goal);
        bool improved = path && pathRemaining ? *path + 5.f < *pathRemaining
                                              : remaining + 5.f < routeRemaining;
        if (path && (!pathRemaining || improved))
            pathRemaining = path;
        if (improved)
            routeRemaining = std::min(routeRemaining, remaining);
        return improved;
    }

    // Do not return movement to the ordinary quest planner while its next
    // few steps can edge us into a pack. Combat always preempts this state.
    bool CheckExit(Player* p, PlayerbotAI* ai, Trail& t, Journey& trip, uint32 elapsed, bool fighting)
    {
        if (!boxedIn)
            return false;
        if (fighting || p->IsBeingTeleported() || !p->IsAlive() || p->IsInFlight() || p->IsInWater())
        {
            boxedIn = false;
            return false;
        }
        if (p->isMoving())
            Halt(p);
        exitCheck -= std::min(elapsed, exitCheck);
        if (exitCheck || p->IsNonMeleeSpellCast(false))
            return true;
        exitCheck = 2000;
        if (!ChannelThreat(p))
        {
            boxedIn = false;
            if (home.Begin(p, ai, stepQuest, attempts))
                return true;
            return false;
        }
        auto near = Watch(p, 70.f);
        auto start = LocationOf(p);
        Movement::PointsArray best;
        float gain = 0;
        PathGenerator probe(p);
        for (unsigned i = 0; i < 16; ++i)
        {
            G3D::Vector3 step(std::cos(i * .39269908f), std::sin(i * .39269908f), 0);
            Movement::PointsArray path{start};
            for (unsigned n = 0; n < 8; ++n)
            {
                auto from = path.back();
                auto end = from + step;
                if (!GroundEdge(p, probe, from, end) || !ClearEdge(p, near, from, end, false))
                    break;
                path.push_back(end);
                if (n < 1 || Additional(p, near, path))
                    continue;
                float was = 100.f, now = 100.f;
                for (auto* mob : near)
                {
                    was = std::min(was, ForecastClearance(p, mob, start, start));
                    now = std::min(now, ForecastClearance(p, mob, end, end));
                }
                if (now - was > gain + .5f)
                {
                    best = path;
                    gain = now - was;
                }
            }
        }
        if (!best.empty())
        {
            t.moving = 3000;
            t.check = 150;
            boxedIn = false;
            pending = true;
            anchor = p->GetPosition();
            p->GetMotionMaster()->MoveSplinePath(&best);
            Record(p, "exit_clearance", stepQuest, uint32(best.size()), uint32(gain * 10));
        }
        return true;
    }

    bool Check(Player* p, PlayerbotAI* ai, Trail& t, Journey& trip)
    {
        ActivityMark mark(p);
        if (!previous || mark.map != previous->map)
        {
            previous = mark;
            Restart(p, trip);
            return false;
        }
        if (mark != *previous)
        {
            previous = mark;
            anchor = origin = p->GetPosition();
            stationary = unproductive = attempts = failedLegs = 0;
            pending = false;
            yieldUntil = 0;
            visited.clear();
            return false;
        }
        ObserveNeighborhoods(p);
        if (t.recovery || t.moving || t.hold || p->GetHealthPct() < 88.f)
            return false;
        float moved = p->GetExactDist(anchor);
        auto goal = RouteTarget(ai->rpgInfo);
        if (goal == WorldPosition() && pending)
            goal = routeGoal;
        bool routeImproved = RouteProgress(p, goal);
        bool confirmedStep = false;
        if (pending && !p->isMoving())
        {
            pending = false;
            confirmedStep = moved > 5.f;
            Record(p, confirmedStep ? "unstuck_moved" : "unstuck_unconfirmed", stepQuest, attempts, uint32(moved));
            if (confirmedStep)
            {
                if (visited.size() == 12)
                    visited.pop_front();
                visited.push_back(p->GetPosition());
                if (routeImproved)
                {
                    Record(p, "unstuck_route_progress", stepQuest, attempts);
                    failedLegs = 0;
                }
                else
                    ++failedLegs;
            }
            else
                ++failedLegs;
        }
        if (routeImproved || (goal == WorldPosition() && moved > 5.f))
        {
            anchor = p->GetPosition();
            stationary = 0;
            if (routeImproved)
                unproductive = 0;
        }
        else
            ++stationary;
        if (routeImproved && p->GetExactDist(origin) > LocalRadius)
        {
            unproductive = attempts = failedLegs = 0;
            origin = p->GetPosition();
            visited.clear();
            yieldUntil = 0;
        }
        // A completed step must return control to the planner. Calling Recover
        // immediately here used to chain successful steps forever without a task.
        if (confirmedStep && !routeImproved && (failedLegs >= 3 || attempts >= 3))
        {
            yieldUntil = std::time(nullptr) + 60;
            Record(p, "recovery_replan", stepQuest, attempts, failedLegs);
            stationary = unproductive = 0;
            ai->SetNextCheckDelay(0);
            return false;
        }
        if (std::time(nullptr) < yieldUntil)
            return false;
        if (++unproductive < 46 && stationary < 9 + std::min(12u, 3 * failedLegs))
            return false;
        if (p->isMoving() && moved > 2.f && unproductive < 46)
            return false;
        return Recover(p, ai, t, trip);
    }

    bool Recover(Player* p, PlayerbotAI* ai, Trail& t, Journey& trip)
    {
        auto& info = ai->rpgInfo;
        auto* task = std::get_if<NewRpgInfo::DoQuest>(&info.data);
        uint32 id = task ? task->questId : 0;
        auto goal = RouteTarget(info);
        auto& questTravel = Local<QuestTravel>(*Find(p));
        if (auto* camp = std::get_if<NewRpgInfo::GoCamp>(&info.data);
            camp && questTravel.source && camp->pos == SourcePosition(*questTravel.source))
        {
            id = questTravel.source->quest;
            questTravel.Defer(p, 4);
        }
        float heading = p->GetOrientation();
        if (goal != WorldPosition() && goal.GetMapId() == p->GetMapId() && p->GetExactDist(goal) > 10.f)
        {
            heading = p->GetAngle(&goal);
            trip.RememberDestination(p, {goal.GetPositionX(), goal.GetPositionY(), goal.GetPositionZ()}, id);
            if (failedLegs >= 2)
                trip.RememberBlock(p, heading);
        }
        if (info.questGiver && GetMSTimeDiffToNow(info.questGiverLastTry) < 15000u)
        {
            trip.stalledGiver = info.questGiver;
            trip.giverRetry = std::time(nullptr) + 90;
        }
        if (task)
            trip.PauseQuest(p, id);
        trip.CancelShop(p);
        ++attempts;
        Record(p, "stalled", id, attempts, NormalSpace(p));
        info.Reset();
        info.SetMoveFarTo(WorldPosition());
        ai->SetNextCheckDelay(0);
        anchor = p->GetPosition();
        stationary = unproductive = 0;
        pending = false;
        if (attempts == 1)
        {
            origin = anchor;
            visited.push_back(origin);
        }
        bool repeatedLoop = RevisitFailedNeighborhood(anchor);
        if (repeatedLoop)
            Record(p, "unstuck_loop", id, loopRevisits, attempts);
        if (repeatedLoop || failedLegs >= 3)
        {
            yieldUntil = std::time(nullptr) + 60;
            Record(p, "recovery_alternative", id, attempts, failedLegs);
            failedLegs = 0;
            if (home.Begin(p, ai, id, attempts))
                return true;
            // Never issue another random step on an exhausted route.
            return false;
        }
        if (!StepOut(p, t, trip, heading + (attempts - 1) * 2.4f, attempts, origin, visited))
        {
            ++failedLegs;
            Record(p, "unstuck_no_path", id);
            if (uint32 patrol = ChannelThreat(p))
            {
                Halt(p);
                stepQuest = id;
                boxedIn = true;
                exitCheck = 0;
                Record(p, "exit_guard", id, patrol, attempts);
                return true;
            }
            if (failedLegs >= 3 || attempts >= 9 || repeatedLoop)
                return home.Begin(p, ai, id, attempts);
            return false;
        }
        stepQuest = id;
        pending = true;
        Record(p, "unstuck_step", id, attempts);
        return true;
    }
};
}
