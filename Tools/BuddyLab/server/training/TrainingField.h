#pragma once
#include "ObjectMgr.h"
#include "Retreat.h"
#include "CombatRead.h"
#include "SpellInfo.h"
#include "SpellMgr.h"

namespace BuddyHardcore
{
struct OpeningSpellRisk
{
    float largest = 0.f;
    float opening = 0.f;
    bool timedCast = false;

    bool Exceeds(float health) const
    {
        // Keep a reserve for the melee swing and the time it takes to disengage.
        return largest >= .45f * health || opening >= .55f * health;
    }

    bool ModerateCaster(float health) const
    {
        return timedCast && opening >= .12f * health && !Exceeds(health);
    }
};

inline unsigned OpeningSpellCasts(SmartScriptHolder const& row, uint32 castTime)
{
    constexpr uint32 QuietWindow = 8000;
    auto const& timer = row.event.minMaxRepeat;
    uint32 wait = row.event.type == SMART_EVENT_UPDATE_IC || row.event.type == SMART_EVENT_UPDATE ? timer.max : 0;
    if (wait >= QuietWindow || castTime > QuietWindow - wait)
        return 0;
    if (row.event.type == SMART_EVENT_AGGRO || (row.event.event_flags & SMART_EVENT_FLAG_NOT_REPEATABLE)
        || !timer.repeatMax)
        return 1;
    uint32 interval = std::max({timer.repeatMax, castTime, 1500u});
    return 1 + std::min(2u, (QuietWindow - wait - castTime) / interval);
}

inline OpeningSpellRisk PracticeSpellRisk(Creature* enemy)
{
    OpeningSpellRisk risk;
    for (auto const& row : PracticeCombatScript(enemy))
    {
        if (!IsOpeningCast(row))
            continue;
        auto const* spell = sSpellMgr->GetSpellInfo(row.action.cast.spell);
        if (!spell)
            continue;
        auto castTime = spell->CalcCastTime(enemy);
        auto count = OpeningSpellCasts(row, castTime);
        if (!count)
            continue;
        float hit = SpellOpeningDamage(enemy, *spell);
        risk.timedCast |= hit > 0.f && castTime >= 500;
        uint32 chance = row.event.event_chance ? std::min(100u, row.event.event_chance) : 100u;
        if (chance >= 50)
            risk.largest = std::max(risk.largest, hit);
        risk.opening += hit * count * chance / 100.f;
    }
    return risk;
}

// Establish a dry approach before committing the stock combat AI to a chase.
inline bool ReachablePracticePull(Player* p, Creature* target, Neighbors const& nearby, bool ranged)
{
    auto start = LocationOf(p);
    auto end = LocationOf(target);
    float distance = p->GetDistance(target);
    if (ranged && distance <= 26.f)
        return true;
    if (!ranged && p->IsWithinMeleeRange(target))
        return true;
    if (!ranged && target->IsInWater())
        return false;
    if (ranged)
        end = start + (end - start) * ((distance - 22.f) / distance);
    else
        target->GetContactPoint(p, end.x, end.y, end.z);
    end.z = p->GetMap()->GetHeight(end.x, end.y, end.z + 4.f, true, 10.f);
    if (!std::isfinite(end.z))
        return false;
    Movement::PointsArray path{start};
    if (!AppendLeg(p, path, end))
        return false;
    float length = 0;
    for (size_t i = 1; i < path.size(); ++i)
        length += std::sqrt((path[i] - path[i-1]).squaredLength());
    if (length > distance * 1.65f + 4.f)
        return false;
    auto others = nearby;
    others.remove(target);
    return Additional(p, others, path) == 0;
}

inline Creature* RoundThreat(Player* p, Neighbors const& nearby)
{
    Creature* nearest = nullptr;
    float distance = std::numeric_limits<float>::infinity();
    for (auto* mob : nearby)
    {
        float current = p->GetDistance(mob);
        if (current < distance && current <= mob->GetAggroRange(p) + 8.f && p->IsWithinLOSInMap(mob))
        {
            nearest = mob;
            distance = current;
        }
    }
    return nearest;
}

inline bool StableRoundGround(Player* p)
{
    return p->IsAlive() && !p->IsInCombat() && p->getAttackers().empty() && !p->IsFalling()
        && !p->GetTransport() && !p->IsNonMeleeSpellCast(false) && !p->IsInFlight() && !p->IsInWater();
}

inline bool RoundExitClear(Player* p, Neighbors const& nearby, G3D::Vector3 end)
{
    return std::none_of(nearby.begin(), nearby.end(), [p, end](Creature* mob) {
        return ForecastClearance(p, mob, end, end) <= 8.f;
    });
}

inline void ConsiderRoundExit(Player* p, Neighbors const& nearby, Route& best, Position end, float bonus)
{
    if (RoundExitClear(p, nearby, {end.GetPositionX(), end.GetPositionY(), end.GetPositionZ()}))
        Consider(p, nearby, best, end, false, bonus);
}

inline Route PlanRoundExit(Player* p, Trail const& trail, Neighbors const& nearby, Creature const* threat)
{
    Route best;
    for (auto it = trail.path.rbegin(); it != trail.path.rend(); ++it)
        ConsiderRoundExit(p, nearby, best, *it, 4.f);
    if (best.usable)
        return best;
    constexpr float Step = 3.14159265f / 4.f;
    auto start = LocationOf(p);
    float heading = threat->GetAngle(p);
    for (float radius : {18.f, 32.f})
    {
        for (int i = -3; i <= 4; ++i)
        {
            float angle = heading + i * Step;
            float x = start.x + radius * std::cos(angle);
            float y = start.y + radius * std::sin(angle);
            float z = p->GetMap()->GetHeight(x, y, start.z + 6.f, true, 15.f);
            if (std::isfinite(z) && std::abs(z - start.z) <= 8.f)
                ConsiderRoundExit(p, nearby, best, Position(x, y, z), 6.f * std::cos(angle - heading));
        }
        if (best.usable)
            break;
    }
    return best;
}

inline bool MoveToRoundExit(Player* p, Trail& trail, Neighbors const& nearby, Creature const* threat)
{
    Route route = PlanRoundExit(p, trail, nearby, threat);
    if (!route.usable)
        return false;
    trail.moving = 9600;
    trail.check = 200;
    trail.last = p->GetPosition();
    p->GetMotionMaster()->MoveSplinePath(&route.points);
    Record(p, "training_round_exit", threat->GetEntry(), uint32(p->GetDistance(route.end)));
    return true;
}

inline bool ApproachPracticeTarget(Player* p, Trail& trail, Creature* target, Neighbors const& nearby)
{
    auto start = LocationOf(p);
    auto delta = LocationOf(target) - start;
    float distance = std::hypot(delta.x, delta.y);
    float stop = std::max(27.f, target->GetAggroRange(p) + 12.f);
    float stride = std::min(24.f, distance - stop);
    if (stride < 5.f)
        return false;
    auto end = start + delta * (stride / distance);
    end.z = p->GetMap()->GetHeight(end.x, end.y, end.z + 5.f, true, 15.f);
    if (!std::isfinite(end.z) || std::abs(end.z - start.z) > 8.f || !RoundExitClear(p, nearby, end))
        return false;
    Route best;
    Consider(p, nearby, best, Position(end.x, end.y, end.z), false, 8.f);
    if (!best.usable)
        return false;
    trail.moving = 8500;
    trail.check = 200;
    trail.last = p->GetPosition();
    p->GetMotionMaster()->MoveSplinePath(&best.points);
    Record(p, "training_approach", target->GetEntry(), target->GetLevel(), uint32(distance),
           target->GetGUID().GetCounter(), nearby.size());
    return true;
}
}
