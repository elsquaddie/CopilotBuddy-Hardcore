#pragma once
#include "Defense.h"
#include "Field.h"
#include "MoveSpline.h"
#include "MotionMaster.h"
#include "NewRpgInfo.h"
#include "Spell.h"
#include <deque>
#include <limits>

namespace BuddyHardcore
{
struct Trail
{
    std::deque<Position> path;
    uint32 map = 0;
    uint32 moving = 0;
    uint32 hold = 0;
    uint32 plannedAdds = 0;
    uint32 retry = 0;
    uint32 ignored = 0;
    int flank = 0;
    uint32 check = 0;
    uint32 previous = 0;
    uint32 detours = 0;
    uint32 detourWindow = 0;
    Position firstDetour;
    uint32 recovery = 0;
    bool retreating = false;
    bool bypass = false;
    G3D::Vector3 rejoin{0, 0, 0};
    Position last;
    G3D::Vector3 origin{0, 0, 0};
    float heading = 0;

    void Update(Player* p, uint32 elapsed)
    {
        retry -= std::min(elapsed, retry);
        detourWindow -= std::min(elapsed, detourWindow);
        if (!detourWindow)
            flank = detours = 0;
        moving -= std::min(elapsed, moving);
        hold -= std::min(elapsed, hold);
        check -= std::min(elapsed, check);
        recovery -= std::min(elapsed, recovery);
        if (map != p->GetMapId())
        {
            path.clear();
            map = p->GetMapId();
            bypass = false;
            moving = hold = plannedAdds = 0;
            retreating = false;
        }
    }

    void Remember(Player* p)
    {
        if (!path.empty() && p->GetDistance(path.back()) > 40.f)
            path.clear();
        if (path.empty() || p->GetDistance(path.back()) >= 4.f)
        {
            path.push_back(p->GetPosition());
            if (path.size() > 26)
                path.pop_front();
        }
    }

    void Defer(Player* p, PlayerbotAI* ai, bool danger = true)
    {
        auto* task = std::get_if<NewRpgInfo::DoQuest>(&ai->rpgInfo.data);
        ignored = task ? task->questId : 0;
        auto& trip = Local<Journey>(*Find(p));
        if (ignored)
            trip.PauseQuest(p, ignored);
        trip.CancelShop(p);
        // Return the choice to the risk-aware planner. An unconditional
        // random walk here can run straight into the freshly observed pack.
        ai->rpgInfo.ChangeToIdle();
        Record(p, danger ? "defer_danger" : "defer_stalled", ignored);
        detours = 0;
    }
};

inline void Halt(Player* p)
{
    p->GetMotionMaster()->Clear();
    p->StopMoving();
}

struct Route
{
    Position end;
    float score = -std::numeric_limits<float>::infinity();
    unsigned adds = 0;
    bool usable = false;
};

// Count each creature once. Moving directly away from a threat already
// inside the buffer should not look like entering a fresh pack.
inline unsigned Additional(Player* p, Neighbors const& near, Movement::PointsArray const& points)
{
    unsigned adds = 0;
    for (auto* mob : near)
    {
        float start = Clearance(p, mob, points.front(), points.front());
        float limit = std::min(start - .4f, 2.5f);
        for (size_t i = 1; i < points.size(); ++i)
            if (ForecastClearance(p, mob, points[i-1], points[i]) < limit)
            {
                ++adds;
                break;
            }
    }
    return adds;
}

inline void Consider(Player* p, Neighbors const& near, Route& best, Position end, bool escape, float bonus)
{
    float d = p->GetDistance(end);
    if (d < 8.f || d > 38.f)
        return;
    PathGenerator route(p);
    if (!route.CalculatePath(end.GetPositionX(), end.GetPositionY(), end.GetPositionZ(), false)
        || route.GetPathType() != PATHFIND_NORMAL || route.getPathLength() > 1.5f * d + 3.f)
        return;
    auto const& points = route.GetPath();
    if (points.size() < 2 || end.GetExactDist(points.back().x, points.back().y, points.back().z) > 2.f)
        return;
    float danger = 0;
    for (size_t i = 1; i < points.size(); ++i)
    {
        auto const& point = points[i];
        if (std::abs(point.z - points[i-1].z) > 4.f || (!escape && Returning(p, points[i-1], point)))
            return;
        danger = std::max(danger, Crossing(p, points[i-1], point));
    }
    uint32 adds = Additional(p, near, points);
    if (!escape && adds)
        return;
    float score = bonus + d - 35.f * danger;
    // A moving pursuer can remain in melee range after a long run. Prefer
    // gaining ground away from its home over circling or doubling back.
    // Spawned creatures only, since a pet or summon may have a moving owner.
    float leastGain = std::numeric_limits<float>::infinity();
    for (Unit* enemy : p->getAttackers())
    {
        score += std::clamp(enemy->GetDistance(end) - enemy->GetDistance(p), -18.f, 13.f);
        if (auto* mob = enemy->ToCreature(); escape && mob && mob->GetSpawnId())
        {
            auto const& home = mob->GetHomePosition();
            float here = std::hypot(p->GetPositionX() - home.GetPositionX(), p->GetPositionY() - home.GetPositionY());
            float there = std::hypot(end.GetPositionX() - home.GetPositionX(), end.GetPositionY() - home.GetPositionY());
            leastGain = std::min(leastGain, there - here);
        }
    }
    if (std::isfinite(leastGain))
        score += 1.4f * std::clamp(leastGain, -30.f, 30.f);
    for (Creature* c : near)
        if (c->GetDistance(end) < c->GetAggroRange(p) + 1.f)
            score -= 18.f;
    if (escape)
    {
        auto& t = Local<Trail>(*Find(p));
        if (t.retreating)
        {
            auto start = LocationOf(p) - t.origin;
            float from = std::hypot(start.x, start.y);
            float to = std::hypot(end.GetPositionX() - t.origin.x, end.GetPositionY() - t.origin.y);
            if (from > 6.f && to < from - 2.f)
                score -= 160.f;
            score += 22.f * std::cos(p->GetAngle(&end) - t.heading);
        }
        score -= 115.f * adds;
    }
    if (!best.usable || score > best.score)
        best = {end, score, adds, true};
}

inline bool Redirect(Player* p, Trail& t, bool escape, float heading)
{
    auto near = Watch(p, 77.f);
    Route best;
    if (escape)
    {
        unsigned samples = 0;
        for (auto it = t.path.rbegin(); it != t.path.rend() && samples < 5; ++it)
            if (p->GetDistance(*it) >= 12.f && p->GetDistance(*it) <= 36.f)
            {
                Consider(p, near, best, *it, true, 7.f);
                ++samples;
            }
    }

    // Try alternatives even when the old trail runs through respawned mobs.
    // Reject any candidate unsupported by the local navigation mesh.
    for (float radius : {30.f, 15.f})
    {
        for (int i : {0, 1, -1, 2, -2, 3, -3, 4})
        {
            float angle = heading + i * .78539816f;
            float x = p->GetPositionX() + radius * std::cos(angle);
            float y = p->GetPositionY() + radius * std::sin(angle);
            float z = p->GetMap()->GetHeight(x, y, p->GetPositionZ() + 6.f, true, 15.f);
            if (!std::isfinite(z) || std::abs(z - p->GetPositionZ()) > 8.f
                || p->GetMap()->HasEnoughWater(p, x, y, z))
                continue;
            float alignment = (escape ? 6.f : 17.f) * std::cos(angle - heading);
            if (!escape && t.flank * i < 0)
                alignment -= 18.f;
            Consider(p, near, best, Position(x, y, z), escape, alignment);
        }
        if (best.usable && !best.adds)
            break;
    }
    if (!best.usable)
        return false;

    if (escape)
    {
        if (!t.retreating)
            t.origin = LocationOf(p);
        p->AttackStop();
        t.retreating = true;
        t.plannedAdds = best.adds;
        t.path.clear();
    }
    t.heading = std::atan2(best.end.GetPositionY() - p->GetPositionY(), best.end.GetPositionX() - p->GetPositionX());
    if (!escape && std::abs(std::sin(t.heading - heading)) > .4f)
        t.flank = std::sin(t.heading - heading) > 0 ? 1 : -1;
    t.last = p->GetPosition();
    t.moving = 7200;
    t.check = 350;
    p->GetMotionMaster()->MovePoint(0, best.end, FORCED_MOVEMENT_NONE, 0.f, true, false);
    Record(p, escape ? "withdraw" : "avoid_pack", best.adds, p->getAttackers().size(), uint32(p->GetDistance(best.end)));
    return true;
}

// Follow the remaining control points rather than extrapolating a straight
// line through a turn. Limit work to the next few seconds of travel.
inline Movement::PointsArray Preview(Player* p, float distance)
{
    Movement::PointsArray points;
    auto const& spline = *p->movespline;
    auto const& path = spline._Spline();
    points.push_back(LocationOf(p));
    for (int i = spline._currentSplineIdx() + 1; i <= path.last() && points.size() < 40; ++i)
    {
        auto next = path.getPoint(i);
        auto delta = next - points.back();
        float length = std::sqrt(delta.dot(delta));
        if (length < .05f)
            continue;
        if (length >= distance)
        {
            points.push_back(points.back() + delta * (distance / length));
            break;
        }
        points.push_back(next);
        distance -= length;
    }
    return points;
}

inline bool ThreatAhead(Player* p, bool strict, float& heading)
{
    if (!p->isMoving() || !p->movespline || !p->movespline->Initialized()
        || p->movespline->Finalized() || p->movespline->onTransport)
        return false;
    auto points = Preview(p, strict ? 13.f : 31.f);
    if (points.size() < 2)
        return false;
    auto from = points.front();
    auto step = points.back() - from;
    heading = std::atan2(step.y, step.x);
    // Normal travel can enter a steep descent before a hostile below
    // the ridge comes into line of sight. Check the next ground samples.
    for (size_t i = 1; i < points.size(); ++i)
    {
        auto edge = points[i] - points[i-1];
        if (-edge.z > std::max(1.5f, 1.15f * std::hypot(edge.x, edge.y)))
        {
            Record(p, "unsafe_descent");
            return true;
        }
    }
    float memory = 0;
    for (size_t i = 1; i < points.size(); ++i)
    {
        if (!strict && Returning(p, points[i-1], points[i]))
            return true;
        memory = std::max(memory, Crossing(p, points[i-1], points[i]));
    }
    unsigned approaching = 0;
    for (auto* mob : Watch(p, 75.f))
    {
        float current = Clearance(p, mob, from, from);
        float margin = current;
        for (size_t i = 1; i < points.size(); ++i)
            margin = std::min(margin, ForecastClearance(p, mob, points[i-1], points[i]));
        if (margin > 3.f + 5.f * memory || margin >= current - .25f || !p->IsWithinLOSInMap(mob))
            continue;
        if (++approaching >= 2 || strict || !Healthy(p) || memory > .35f
            || mob->isElite() || mob->GetLevel() > p->GetLevel())
            return true;
    }
    return false;
}

// Require both a safe entrance and a way back onto the original route.
// The core copies the joined path into its movement generator. A new threat
// invalidates the path even after it has been committed.
inline bool AppendLeg(Player* p, Movement::PointsArray& plan, G3D::Vector3 end)
{
    auto start = plan.back();
    PathGenerator leg(p);
    // The core's optional steering check compares a smooth step with the
    // far corner of a polygon. Apply its short-climb rule on the final
    // adjacent ground samples, not the elevation gain of the whole hill.
    if (!leg.CalculatePath(start.x, start.y, start.z, end.x, end.y, end.z, false)
        || leg.GetPathType() != PATHFIND_NORMAL)
        return false;
    auto const& points = leg.GetPath();
    if (points.size() < 2 || (points.back() - end).squaredLength() > 4.f
        || (points.front() - start).squaredLength() > 4.f)
        return false;
    for (size_t i = 1; i < points.size(); ++i)
    {
        auto const& v = points[i];
        auto const& prev = plan.back();
        if ((v - prev).squaredLength() < .0025f)
            continue;
        if (std::abs(v.z - prev.z) > 4.f
            || !leg.IsWalkableClimb(prev.x, prev.y, prev.z, v.x, v.y, v.z)
            || p->GetMap()->HasEnoughWater(p, v.x, v.y, v.z) || Returning(p, prev, v))
            return false;
        plan.push_back(v);
    }
    return true;
}

inline bool Bypass(Player* p, Trail& t, G3D::Vector3 goal)
{
    auto from = LocationOf(p);
    auto delta = goal - from;
    float distance = std::hypot(delta.x, delta.y);
    if (distance < 32.f || distance > 96.f)
    {
        Record(p, "short_preview", uint32(distance));
        return false;
    }
    unsigned walkable = 0;
    auto near = Watch(p, 110.f);
    Movement::PointsArray best;
    float limit = distance * 2.2f + 24.f;
    int side = 0;
    for (float offset : {24.f, 36.f, 48.f})
    {
        for (int sign : {1, -1})
        {
            auto bend = from + delta * .5f;
            bend.x -= sign * delta.y * offset / distance;
            bend.y += sign * delta.x * offset / distance;
            float z = p->GetMap()->GetHeight(bend.x, bend.y, bend.z + 12.f, true, 26.f);
            if (!std::isfinite(z) || std::abs(z - bend.z) > 12.f)
                continue;
            bend.z = z;
            Movement::PointsArray plan{from};
            if (!AppendLeg(p, plan, bend) || !AppendLeg(p, plan, goal))
                continue;
            ++walkable;
            if (Additional(p, near, plan))
                continue;
            float cost = sign * t.flank < 0 ? 12.f : 0.f;
            float peak = 0;
            for (size_t i = 1; i < plan.size(); ++i)
            {
                cost += std::sqrt((plan[i] - plan[i-1]).squaredLength());
                peak = std::max(peak, Crossing(p, plan[i-1], plan[i]));
            }
            cost += 30.f * peak;
            if (cost < limit)
            {
                limit = cost;
                best = std::move(plan);
                side = sign;
            }
        }
    }
    if (best.empty())
    {
        Record(p, "no_bypass", uint32(distance), 6, walkable);
        return false;
    }
    t.flank = side;
    t.rejoin = best.back();
    t.bypass = true;
    t.moving = 38000;
    t.check = 250;
    p->GetMotionMaster()->MoveSplinePath(&best);
    Record(p, "bypass_start", uint32(best.size()), 0, uint32(distance));
    return true;
}

inline void FinishBypass(Player* p, Trail& t, bool interrupted)
{
    if (!t.bypass)
        return;
    float remaining = std::sqrt((LocationOf(p) - t.rejoin).squaredLength());
    bool arrived = !interrupted && remaining <= 3.f;
    Record(p, arrived ? "bypass_rejoined" : "bypass_interrupted", 0, 0, uint32(remaining));
    if (arrived)
        t.detours = 0;
    t.bypass = false;
    t.moving = 0;
}

// A failed objective may be followed by a patrol using exactly the same
// approach. Move off the lip along recently visited, still navigable ground.
inline void LeaveApproach(Player* p, PlayerbotAI* ai, Trail& t, float heading)
{
    Halt(p);
    auto& slot = *Find(p);
    Local<Journey>(slot).RememberBlock(p, heading);
    auto blocked = LocationOf(p);
    blocked.x += 10.f * std::cos(heading);
    blocked.y += 10.f * std::sin(heading);
    Local<RecentFight>(slot) = {blocked, p->GetMapId(), std::time(nullptr) + 120};
    t.Defer(p, ai);
    t.moving = t.retry = t.check = 0;
    auto near = Watch(p, 80.f);
    for (auto const& pos : t.path)
    {
        auto distance = p->GetExactDist(pos);
        if (distance < 12.f || distance > 35.f)
            continue;
        Movement::PointsArray plan{LocationOf(p)};
        if (!AppendLeg(p, plan, {pos.GetPositionX(), pos.GetPositionY(), pos.GetPositionZ()})
            || plan.size() < 2 || Additional(p, near, plan))
            continue;
        t.moving = 12000;
        t.check = 200;
        p->GetMotionMaster()->MoveSplinePath(&plan);
        Record(p, "backtrack", 0, uint32(plan.size()), uint32(distance));
        return;
    }
    // Face away from the blocked approach. If no safe egress exists,
    // yield to combat as usual but suppress random movement for a moment.
    if (!Redirect(p, t, false, heading + 3.14159265f))
    {
        t.hold = 1800;
        Record(p, "hold_ground");
    }
}

inline bool HandleTravel(Player* p, PlayerbotAI* ai, Trail& t)
{
    if (t.retreating)
    {
        t.retreating = false;
        t.moving = 0;
        t.Defer(p, ai);
        t.recovery = 12000;
        if (auto* slot = Find(p))
            Local<RecentFight>(*slot) = {t.origin, p->GetMapId(), std::time(nullptr) + 90};
        Record(p, "escaped", t.ignored);
    }
    if (t.recovery && p->GetHealthPct() < 80.f && Watch(p, 24.f).empty())
    {
        if (p->isMoving())
            Halt(p);
        return false; // allow normal recovery spells and food
    }
    if (t.hold)
        return true;
    t.Remember(p);
    if (t.moving && p->isMoving())
    {
        if (t.check)
            return true;
        float angle = 0;
        if (!ThreatAhead(p, true, angle))
        {
            t.check = 300;
            return true;
        }
        FinishBypass(p, t, true);
        LeaveApproach(p, ai, t, angle);
        return true;
    }
    FinishBypass(p, t, false);
    t.moving = 0;
    if (t.check || t.retry)
        return false;
    t.check = 250;
    float heading = 0;
    if (!ThreatAhead(p, false, heading))
        return false;
    auto join = Preview(p, 84.f).back();
    Halt(p);
    t.detourWindow = 18000;
    if (Bypass(p, t, join))
        return true;
    if (!t.detours)
        t.firstDetour = p->GetPosition();
    if ((t.detours && p->GetExactDist(t.firstDetour) < 14.f) || ++t.detours >= 3)
    {
        LeaveApproach(p, ai, t, heading);
        return true;
    }
    if (!Redirect(p, t, false, heading))
        LeaveApproach(p, ai, t, heading);
    return true;
}

inline bool TravelSafety(Player* p, PlayerbotAI* ai, Member& member, uint32 elapsed, bool fighting)
{
    auto& t = Local<Trail>(member);
    t.Update(p, elapsed);
    if (p->IsInFlight() || !p->IsInWorld() || p->IsBeingTeleported() || p->IsInWater())
    {
        FinishBypass(p, t, true);
        t.path.clear();
        t.moving = t.previous = 0;
        t.retreating = false;
        return false;
    }
    if (!fighting)
    {
        t.previous = 0;
        return HandleTravel(p, ai, t);
    }
    FinishBypass(p, t, true);
    auto& state = Local<Encounter>(member);
    uint32 count = state.attackers;
    bool more = count > t.previous;
    if (more && !t.previous && p->isMoving() && !t.retreating)
    {
        Halt(p);
        t.moving = t.retry = 0;
        Record(p, "stop_on_aggro", 0, count);
    }
    t.previous = count;
    if (!t.retreating && !state.Losing(p))
        return false;
    t.hold = 0;
    if (t.moving && t.retreating && p->isMoving())
    {
        if (t.check)
            return true;
        t.check = 550;
        float angle = 0;
        bool clear = !ThreatAhead(p, true, angle);
        bool progressed = p->GetExactDist(t.last) >= .6f;
        t.last = p->GetPosition();
        // Do not alternate sides every few steps merely because the least
        // dangerous route still entails an already anticipated contact.
        if (!clear && t.plannedAdds && p->movespline && p->movespline->Initialized()
            && !p->movespline->Finalized())
            clear = Additional(p, Watch(p, 65.f), Preview(p, 13.f)) <= t.plannedAdds;
        if (clear && progressed)
        {
            state.Recover(p, ai);
            return true;
        }
    }
    if (t.retry && !more && !t.moving)
        return false;
    // Allow a heal to finish, but stop casting an offensive spell before escape.
    if (auto* spell = p->GetCurrentSpell(CURRENT_GENERIC_SPELL))
    {
        if (spell->GetSpellInfo()->IsPositive())
            return false;
        p->InterruptSpell(CURRENT_GENERIC_SPELL, false);
    }
    if (!t.retreating)
        Record(p, "escape_decision", count, uint32(state.incoming * 10), uint32(p->GetHealthPct()));
    t.retry = 750;
    t.moving = 0;
    float heading = t.heading;
    if (!t.retreating && count)
        heading = (*p->getAttackers().begin())->GetAngle(p);
    if (Redirect(p, t, true, heading))
        return true;
    Record(p, "no_escape_path", count);
    return false; // never suppress normal combat when the mesh has no exit
}
}
