#pragma once
#include <algorithm>
#include <cmath>

namespace BuddyHardcore
{
// The encounter uses percentages of maximum health and seconds. Keep this
// independent of server objects so a logged decision can be replayed offline.
struct Danger
{
    unsigned attackers;
    float health;
    float damagePerSecond;
    float pressure;
    float finishTime;
    bool outmatched = false;
};

inline bool Outmatched(int delta, bool elite)
{
    return delta >= 3 || (elite && delta >= -1);
}

inline bool SafeFinish(float health, float damagePerSecond, float finishTime)
{
    return finishTime <= 1.8f && health >= 35.f
        && health > (finishTime + 3.f) * std::max(.1f, damagePerSecond);
}

inline bool NeedEscape(Danger d)
{
    if (!d.attackers)
        return false;
    float remaining = d.health / std::max(.1f, d.damagePerSecond);
    if (d.attackers >= 3)
        return true;
    if (SafeFinish(d.health, d.damagePerSecond, d.finishTime))
        return false;
    // A full-health start gives no evidence of low incoming DPS. Leave
    // before the first heavy hit unless a safe finish was actually measured.
    if (d.outmatched && d.finishTime + 4.f > std::min(9.f, remaining))
        return true;
    if (d.attackers == 2)
        return d.pressure >= 1.35f || d.health < 88.f || remaining < 14.f;
    // Allow enough time to break pursuit against a stronger opponent.
    // Keep fighting when measured damage shows we can finish comfortably.
    if (d.pressure >= 1.1f && d.health <= 84.f && d.finishTime + 4.f > std::min(18.f, remaining))
        return true;
    if (d.health <= 75.f && remaining < 19.f && d.finishTime + 4.f > remaining)
        return true;
    return (d.health <= 40.f && d.pressure >= .75f)
        || (d.health <= 70.f && remaining < 9.f && d.finishTime + 2.f > remaining);
}

struct Hazard
{
    unsigned owner, map;
    float x, y, z;
    unsigned level, peak;

    // A strategic estimate along one segment, including a different floor
    // on ramps. An already exposed character must still be able to leave.
    float Along(unsigned area, float ax, float ay, float az, float bx, float by, float bz, unsigned hero) const
    {
        if (area != map || hero > level + 4)
            return 0;
        float dx = bx - ax, dy = by - ay;
        float u = std::clamp(((x - ax) * dx + (y - ay) * dy) / std::max(.01f, dx * dx + dy * dy), 0.f, 1.f);
        return std::max(Cost(area, bx, by, bz, hero), Cost(area, ax + u * dx, ay + u * dy, az + u * (bz - az), hero));
    }

    float Cost(unsigned area, float px, float py, float pz, unsigned hero) const
    {
        if (map != area || std::abs(pz - z) > 9 || hero > level + 4)
            return 0;
        float dist = std::hypot(px - x, py - y);
        float radius = std::min(50.f, 26.f + 4.f * peak);
        return std::max(0.f, 1.f - dist / radius) *
            std::clamp((float(level) + 5.f - hero) / 5.f, .2f, 1.f);
    }
};
}
