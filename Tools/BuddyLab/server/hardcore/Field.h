#pragma once
#include "Hardcore.h"
#include "Survival.h"
#include "Creature.h"
#include "GridNotifiersImpl.h"
#include "CellImpl.h"
#include "PathGenerator.h"
#include "MoveSpline.h"
#include <unordered_map>
#include <vector>
#include <list>

namespace BuddyHardcore
{
// The progress observer atomically publishes prior contact and death points.
// Refresh a thread-local snapshot at most once every five seconds.
inline std::vector<Hazard> const& History()
{
    static thread_local std::vector<Hazard> marks;
    static thread_local std::time_t refresh = 0;
    auto now = std::time(nullptr);
    if (now >= refresh)
    {
        refresh = now + 5;
        std::ifstream src(std::string(Root) + "risk.tsv");
        if (src)
        {
            std::vector<Hazard> fresh;
            Hazard mark{};
            while (src >> mark.owner >> mark.map >> mark.x >> mark.y >> mark.z >> mark.level >> mark.peak)
                fresh.push_back(mark);
            if (src.eof())
                marks.swap(fresh);
        }
    }
    return marks;
}

inline float Exposure(Player* p, float x, float y, float z)
{
    float score = 0;
    for (auto const& mark : History())
        score = std::max(score, mark.Cost(p->GetMapId(), x, y, z, p->GetLevel()));
    return score;
}

inline float Crossing(Player* p, G3D::Vector3 const& a, G3D::Vector3 const& b)
{
    float score = 0;
    for (auto const& mark : History())
        score = std::max(score, mark.Along(p->GetMapId(), a.x, a.y, a.z, b.x, b.y, b.z, p->GetLevel()));
    return score;
}

using Neighbors = std::list<Creature*>;

inline Neighbors Watch(Player* p, float radius)
{
    Neighbors near;
    auto check = [p, radius](Creature* c) {
        return c->IsAlive() && !c->IsCivilian() && !c->IsImmuneToPC() && !c->IsNeutralToAll()
            && c->IsHostileTo(p) && c->GetVictim() != p && p->IsWithinDistInMap(c, radius)
            && !p->getAttackers().count(c);
    };
    Acore::CreatureListSearcher<decltype(check)> search(p, near, check);
    Cell::VisitObjects(p, search, radius);
    return near;
}

// Test the whole segment, including the approach between sparse navmesh points.
inline float SegmentDistance(G3D::Vector3 center, G3D::Vector3 a, G3D::Vector3 b)
{
    auto line = b - a;
    float u = std::clamp((center - a).dot(line) / std::max(.01f, line.dot(line)), 0.f, 1.f);
    auto offset = center - (a + line * u);
    return std::sqrt(offset.dot(offset));
}

inline G3D::Vector3 LocationOf(WorldObject const* unit)
{
    return {unit->GetPositionX(), unit->GetPositionY(), unit->GetPositionZ()};
}

inline float Clearance(Player* p, Creature* c, G3D::Vector3 a, G3D::Vector3 b)
{
    return SegmentDistance(LocationOf(c), a, b) - c->GetAggroRange(p);
}

// Compare current clearance with a short prediction of a moving patrol.
// A turn or stopped mover ends the forecast at the next spline point.
inline float ForecastClearance(Player* p, Creature* mob, G3D::Vector3 a, G3D::Vector3 b)
{
    float now = Clearance(p, mob, a, b);
    auto const* path = mob->movespline;
    if (!mob->isMoving() || !path || !path->Initialized() || path->Finalized() || path->onTransport)
        return now;
    auto here = LocationOf(mob);
    auto step = path->CurrentDestination() - here;
    float length = std::sqrt(step.dot(step));
    if (length < .1f)
        return now;
    float horizon = std::min(9.f, 1.5f * path->Velocity());
    auto ahead = here + step * std::min(1.f, horizon / length);
    return std::min(now, SegmentDistance(ahead, a, b) - mob->GetAggroRange(p));
}

// The enemies can be away from their home while returning after an escape.
// Don't let a neutral quest target pull us straight back across that gap.
struct RecentFight
{
    G3D::Vector3 origin{0, 0, 0};
    uint32 map = 0;
    std::time_t until = 0;
};

inline bool Returning(Player* p, G3D::Vector3 a, G3D::Vector3 b)
{
    auto* slot = Find(p);
    if (!slot)
        return false;
    auto const& last = Local<RecentFight>(*slot);
    if (!last.until || p->GetMapId() != last.map || std::time(nullptr) >= last.until)
        return false;
    if (std::min(a.z, b.z) > last.origin.z + 9.f || std::max(a.z, b.z) < last.origin.z - 9.f)
        return false;
    float start = SegmentDistance(last.origin, a, a);
    return SegmentDistance(last.origin, a, b) < std::min(23.f, start - .25f);
}

// One strategy per character. Cooldowns belong to individual tasks, never
// to the character as a whole. A completed objective is a new task.
struct Journey
{
    struct Pause { uint32 status; std::time_t until; };
    std::unordered_map<uint32, Pause> delays;
    uint32 vendor = 0;
    uint32 missed = 0;
    std::time_t retry = 0;
    std::time_t rediscover = 0;
    std::time_t progress = 0;
    float remaining = 0;
    Position shop;
    Position checkpoint;
    std::time_t deadline = 0;

    // A second NPC can be just behind the same choke point. Let the hero
    // choose a different direction while this approach is unavailable.
    G3D::Vector3 blockedFrom{0, 0, 0};
    float blockedHeading = 0;
    uint32 blockedMap = 0;
    std::time_t blockedUntil = 0;

    void RememberBlock(Player* p, float heading)
    {
        blockedFrom = LocationOf(p);
        blockedHeading = heading;
        blockedMap = p->GetMapId();
        blockedUntil = std::time(nullptr) + 120;
        Record(p, "blocked_approach", vendor);
    }

    bool Blocked(Player* p, float x, float y) const
    {
        if (blockedMap != p->GetMapId() || blockedUntil <= std::time(nullptr)
            || (LocationOf(p) - blockedFrom).squaredLength() > 45.f * 45.f)
            return false;
        float dx = x - blockedFrom.x, dy = y - blockedFrom.y;
        return dx * dx + dy * dy > 20.f * 20.f && std::cos(std::atan2(dy, dx) - blockedHeading) > .65f;
    }

    bool Delayed(Player* p, uint32 id) const
    {
        auto it = delays.find(id);
        return it != delays.end() && it->second.until > std::time(nullptr)
            && it->second.status == uint32(p->GetQuestStatus(id));
    }

    void PauseQuest(Player* p, uint32 id)
    {
        auto now = std::time(nullptr);
        std::erase_if(delays, [now](auto const& entry){ return entry.second.until <= now; });
        delays[id] = {uint32(p->GetQuestStatus(id)), now + 180};
    }

    void CancelShop(Player* p)
    {
        if (!vendor)
            return;
        missed = vendor;
        vendor = 0;
        rediscover = std::time(nullptr) + 180;
        retry = std::time(nullptr) + 30;
        Record(p, "defer_vendor", missed);
    }
};

inline bool Provisioning(Player* p)
{
    auto* member = Find(p);
    return member && Local<Journey>(*member).vendor;
}

// The long-range chord is only an estimate. A closer safe objective should
// outrank a shorter trip through past losses. Actual travel uses the spline.
inline float TravelCost(Player* p, G3D::Vector3 target, Neighbors const& near)
{
    auto from = LocationOf(p);
    float risk = Crossing(p, from, target);
    float here = Exposure(p, from.x, from.y, from.z);
    float cost = 165.f * std::max(0.f, risk - here);
    if (Returning(p, from, target))
        cost += 250.f;
    unsigned pressure = 0;
    for (auto* mob : near)
    {
        float buffer = Clearance(p, mob, from, target);
        if (buffer > 4.f || buffer >= Clearance(p, mob, from, from) - .25f)
            continue;
        ++pressure;
        if (mob->isElite() || mob->GetLevel() > p->GetLevel())
            cost += 135.f;
    }
    if (pressure > 1)
        cost += 105.f + 35.f * std::min(pressure, 5u);
    return cost;
}

inline bool Healthy(Player* p)
{
    return p->GetHealthPct() >= 88.f && (p->getPowerType() != POWER_MANA || !p->GetMaxPower(POWER_MANA)
        || 100u * p->GetPower(POWER_MANA) >= 42u * p->GetMaxPower(POWER_MANA));
}

inline bool SafePull(Player* p, Unit* target, Neighbors const& near)
{
    if (p->IsInCombat() || !p->getAttackers().empty() || target->GetVictim() == p)
        return true;
    auto* mob = target->ToCreature();
    if (!mob || !Healthy(p) || mob->isElite() || mob->GetLevel() > p->GetLevel() || mob->IsInCombat())
        return false;
    auto here = LocationOf(p);
    auto there = LocationOf(mob);
    if (Returning(p, here, there))
        return false;
    float memory = Exposure(p, there.x, there.y, there.z);
    if (memory > .72f && mob->GetLevel() + 1 >= p->GetLevel())
        return false;
    for (auto* other : near)
    {
        if (other == mob)
            continue;
        if (ForecastClearance(p, other, here, there) < 3.f + 6.f * memory
            && (other->IsWithinLOSInMap(mob) || other->IsWithinLOSInMap(p)))
            return false;
    }
    return true;
}
}
