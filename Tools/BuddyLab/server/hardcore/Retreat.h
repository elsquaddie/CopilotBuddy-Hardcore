#pragma once
#include "Defense.h"
#include "DruidTactics.h"
#include "Field.h"
#include <functional>
#include "MoveSpline.h"
#include "MotionMaster.h"
#include "NewRpgInfo.h"
#include "Spell.h"
#include <algorithm>
#include <deque>
#include <limits>
#include <optional>
#include <span>
#include <vector>

namespace BuddyHardcore
{
struct Trail
{
    std::deque<Position> path;
    uint32 map = 0;
    uint32 moving = 0;
    uint32 hold = 0;
    std::vector<ObjectGuid> plannedContacts;
    std::vector<ObjectGuid> pursuers;
    Position destination;
    std::optional<Position> corridor;
    uint32 gainCheck = 0;
    float clearance = 0;
    float distanceFromOrigin = 0;
    uint32 retry = 0;
    uint32 retryGround = 0;
    uint32 escapeFailures = 0;
    float farthestExit = 0.f;
    uint32 recycledLegs = 0;
    Position escapeProbe;
    uint32 ignored = 0;
    int flank = 0;
    uint32 check = 0;
    uint32 previous = 0;
    uint32 detours = 0;
    uint32 detourWindow = 0;
    Position firstDetour;
    uint32 recovery = 0;
    bool retreating = false;
    std::deque<G3D::Vector3> withdrawalStarts;
    bool bypass = false;
    G3D::Vector3 rejoin{0, 0, 0};
    Position last;
    G3D::Vector3 origin{0, 0, 0};
    float heading = 0;

    void Update(Player* p, uint32 elapsed)
    {
        retry -= std::min(elapsed, retry);
        retryGround -= std::min(elapsed, retryGround);
        detourWindow -= std::min(elapsed, detourWindow);
        if (!detourWindow)
            flank = detours = 0;
        moving -= std::min(elapsed, moving);
        hold -= std::min(elapsed, hold);
        check -= std::min(elapsed, check);
        gainCheck -= std::min(elapsed, gainCheck);
        recovery -= std::min(elapsed, recovery);
        if (map != p->GetMapId())
        {
            path.clear();
            map = p->GetMapId();
            bypass = false;
            moving = hold = 0;
            plannedContacts.clear();
            pursuers.clear();
            corridor.reset();
            retreating = false;
            withdrawalStarts.clear();
            escapeFailures = 0;
        }
    }

    void RememberWithdrawal(G3D::Vector3 start)
    {
        if (!withdrawalStarts.empty() && (start - withdrawalStarts.back()).squaredLength() < 9.f)
            return;
        withdrawalStarts.push_back(start);
        if (withdrawalStarts.size() > 12)
            withdrawalStarts.pop_front();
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

    void ReserveCorridor(Player* p)
    {
        corridor.reset();
        for (auto it = path.rbegin(); it != path.rend(); ++it)
        {
            float distance = p->GetDistance(*it);
            if (distance >= 12.f && distance <= 30.f)
            {
                corridor = *it;
                return;
            }
        }
    }

    void Defer(Player* p, PlayerbotAI* ai, bool danger = true)
    {
        auto* task = std::get_if<NewRpgInfo::DoQuest>(&ai->rpgInfo.data);
        ignored = task ? task->questId : 0;
        auto& trip = Local<Journey>(*Find(p));
        if (ignored)
            trip.PauseQuest(p, ignored);
        trip.CancelShop(p, danger ? Journey::ShopFailure::Danger : Journey::ShopFailure::Route);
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
    Movement::PointsArray points;
    float retrace = 0;
};

inline float WithdrawalCost(Trail const& trail, std::span<G3D::Vector3 const> points)
{
    if (!trail.retreating || points.size() < 2)
        return 0.f;
    auto const& start = points.front();
    auto const& end = points.back();
    float progress = (end.x - start.x) * std::cos(trail.heading) + (end.y - start.y) * std::sin(trail.heading);
    float cost = 2.5f * std::max(0.f, -progress);
    // Test the traversed corridor, including crossings between recorded samples.
    for (size_t i = 1; i < trail.withdrawalStarts.size(); ++i)
    {
        auto mid = (trail.withdrawalStarts[i-1] + trail.withdrawalStarts[i]) * .5f;
        if ((mid - start).squaredLength() < 25.f)
            continue;
        for (size_t j = 1; j < points.size(); ++j)
            if (SegmentDistance(mid, points[j-1], points[j]) < 5.f)
            {
                cost += 16.f;
                break;
            }
    }
    for (auto const& previous : trail.withdrawalStarts)
        if ((end - previous).squaredLength() < 36.f)
        {
            cost += 30.f;
            break;
        }
    return cost;
}

inline float Buffer(Player* p, Creature* mob)
{
    if (Outmatched(int(mob->GetLevel()) - p->GetLevel(), mob->isElite()))
        return 13.f;
    return mob->isElite() || mob->GetLevel() > p->GetLevel() ? 8.f : 3.5f;
}

inline float PursuitClearance(Player* p)
{
    float closest = 100.f;
    for (auto* enemy : p->getAttackers())
        if (enemy->IsAlive())
            closest = std::min(closest, p->GetDistance(enemy));
    return closest;
}

// Count each creature once. Moving directly away from a threat already
// inside the buffer should not look like entering a fresh pack.
inline bool ContactsRoute(Player* p, Creature* mob, Movement::PointsArray const& points)
{
    float start = Clearance(p, mob, points.front(), points.front());
    float limit = std::min(start - .4f, Buffer(p, mob));
    for (size_t i = 1; i < points.size(); ++i)
        if (ForecastClearance(p, mob, points[i-1], points[i]) < limit)
            return true;
    return false;
}

inline unsigned Additional(Player* p, Neighbors const& near, Movement::PointsArray const& points)
{
    unsigned adds = 0;
    for (auto* mob : near)
        adds += ContactsRoute(p, mob, points);
    return adds;
}

inline bool UnsafeDownhill(G3D::Vector3 const& from, G3D::Vector3 const& to)
{
    auto step = to - from;
    return -step.z > std::max(1.5f, 1.15f * std::hypot(step.x, step.y));
}

// IsWalkableClimb is a single-footing check. A mesh edge may span many
// footings. Only subdivide when actual ground supports each smaller step.
inline bool Footing(Player* p, PathGenerator& route, Movement::PointsArray& path, G3D::Vector3 end)
{
    auto start = path.back();
    auto delta = end - start;
    float run = std::hypot(delta.x, delta.y);
    if (std::abs(delta.z) > std::max(1.5f, run * 1.10f) || run > 40.f)
        return false;
    unsigned steps = std::max(1u, unsigned(std::ceil(run / .85f)));
    for (unsigned i = 1; i <= steps; ++i)
    {
        auto sample = start + delta * (float(i) / steps);
        float floor = p->GetMap()->GetHeight(sample.x, sample.y, sample.z + 1.5f, true, 3.f);
        if (!std::isfinite(floor) || std::abs(floor - sample.z) > .85f)
            return false;
        sample.z = floor;
        auto prev = path.back();
        if (UnsafeDownhill(prev, sample) || !route.IsWalkableClimb(prev.x, prev.y, prev.z, sample.x, sample.y, sample.z)
            || p->GetMap()->HasEnoughWater(p, sample.x, sample.y, sample.z))
            return false;
        path.push_back(sample);
    }
    return true;
}

inline void Consider(Player* p, Neighbors const& near, Route& best, Position end, bool escape, float bonus)
{
    float d = p->GetDistance(end);
    if (d < (escape ? 7.f : 4.f) || d > 38.f)
        return;
    PathGenerator route(p);
    if (!route.CalculatePath(end.GetPositionX(), end.GetPositionY(), end.GetPositionZ(), false)
        || route.GetPathType() != PATHFIND_NORMAL || route.getPathLength() > 1.5f * d + 3.f)
        return;
    auto const& mesh = route.GetPath();
    if (mesh.size() < 2 || end.GetExactDist(mesh.back().x, mesh.back().y, mesh.back().z) > 2.f
        || (mesh.front() - LocationOf(p)).squaredLength() > 4.f)
        return;
    Movement::PointsArray points{LocationOf(p)};
    float danger = 0;
    for (size_t i = 1; i < mesh.size(); ++i)
    {
        auto point = mesh[i];
        auto prev = points.back();
        if (UnsafeDownhill(prev, point) || (!escape && Returning(p, prev, point))
            || p->GetMap()->HasEnoughWater(p, point.x, point.y, point.z))
            return;
        if (route.IsWalkableClimb(prev.x, prev.y, prev.z, point.x, point.y, point.z))
            points.push_back(point);
        else if (!Footing(p, route, points, point))
            return;
        danger = std::max(danger, Crossing(p, prev, point));
    }
    uint32 adds = Additional(p, near, points);
    if (!escape && (adds || danger > std::max(.5f, Exposure(p, points.front().x, points.front().y, points.front().z) + .04f)))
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
    float retrace = 0;
    if (escape)
    {
        auto& t = Local<Trail>(*Find(p));
        if (t.retreating)
        {
            retrace = WithdrawalCost(t, points);
            auto start = LocationOf(p) - t.origin;
            float from = std::hypot(start.x, start.y);
            float to = std::hypot(end.GetPositionX() - t.origin.x, end.GetPositionY() - t.origin.y);
            if (from > 6.f && to < from - 2.f)
                score -= 400.f;
            score += 2.f * std::clamp(to - from, -30.f, 30.f);
            score += 22.f * std::cos(p->GetAngle(&end) - t.heading);
            score -= retrace;
        }
    }
    if (!best.usable || adds < best.adds || (adds == best.adds && score > best.score))
        best = {end, score, adds, true, points, retrace};
}

// A complete mesh path to a distant goal may run off the side of a
// ridge. Search connected ground near the player, one footing at a time.
// Reject unsupported floors, jumps, water, walls and new contacts.
inline bool GroundEdge(Player* p, PathGenerator& probe, G3D::Vector3 from, G3D::Vector3& to)
{
    Map* map = p->GetMap();
    auto step = (to - from) * .25f;
    for (int i = 0; i < 4; ++i)
    {
        auto next = from + step;
        next.z = map->GetHeight(p->GetPhaseMask(), next.x, next.y, from.z + 1.1f, true, 2.4f);
        if (!std::isfinite(next.z) || std::abs(next.z - from.z) > (next.z < from.z ? 1.14f : .98f) * std::hypot(step.x, step.y)
            || !probe.IsWalkableClimb(from.x, from.y, from.z, next.x, next.y, next.z)
            || map->HasEnoughWater(p, next.x, next.y, next.z))
            return false;
        for (float h : {.45f, p->GetCollisionHeight() * .85f})
            if (!map->isInLineOfSight(from.x, from.y, from.z + h, next.x, next.y, next.z + h,
                                      p->GetPhaseMask(), LINEOFSIGHT_ALL_CHECKS, VMAP::ModelIgnoreFlags::Nothing))
                return false;
        from = next;
    }
    to = from;
    return true;
}

inline bool ClearEdge(Player* p, Neighbors const& near, G3D::Vector3 a, G3D::Vector3 b, bool escaping)
{
    if (!escaping && (Returning(p, a, b) || Crossing(p, a, b) > std::max(.5f, Exposure(p, a.x, a.y, a.z) + .01f)))
        return false;
    for (auto* mob : near)
        if (ForecastClearance(p, mob, a, b) < std::min(Clearance(p, mob, a, a) - .1f, Buffer(p, mob)))
            return false;
    return true;
}

inline bool FindGroundExit(Player* p, Neighbors const& near, float heading, float climb,
                           Movement::PointsArray& result, Trail const* withdrawal = nullptr,
                           std::function<bool(G3D::Vector3 const&)> const& allowed = {})
{
    struct Node { G3D::Vector3 pos; int x, y, parent, depth; };
    constexpr int radius = 12, width = 2 * radius + 1;
    std::array<bool, width * width> visited{};
    std::vector<Node> queue;
    auto start = LocationOf(p);
    queue.push_back({start, 0, 0, -1, 0});
    visited[width * radius + radius] = true;
    PathGenerator probe(p);
    int best = 0;
    // In a cul-de-sac the only walkable exit can point away from the town.
    // Keep the retreat's positive-gain requirement during combat.
    float score = withdrawal ? 0.f : -std::numeric_limits<float>::infinity();
    for (size_t index = 0; index < queue.size(); ++index)
    {
        Node node = queue[index];
        if (node.depth >= radius || (withdrawal && node.depth >= 9))
            continue;
        for (int i = -1; i <= 1; ++i)
        for (int j = -1; j <= 1; ++j)
        {
            int x = node.x + i, y = node.y + j;
            auto& known = visited[(x + radius) * width + y + radius];
            if (known)
                continue;
            auto end = node.pos + G3D::Vector3(2.f * i, 2.f * j, 0);
            if (!GroundEdge(p, probe, node.pos, end) || !ClearEdge(p, near, node.pos, end, withdrawal != nullptr))
                continue;
            known = true;
            queue.push_back({end, x, y, int(index), node.depth + 1});
            float gain = 2.f * (x * std::cos(heading) + y * std::sin(heading));
            float distance = std::hypot(end.x - start.x, end.y - start.y);
            float value = gain + 2.4f * climb * (end.z - start.z) + .35f * distance - .55f * node.depth;
            if (withdrawal)
                value -= WithdrawalCost(*withdrawal, std::array{start, end});
            if (distance >= 6.f && value > score && (!allowed || allowed(end)))
            {
                score = value;
                best = int(queue.size()) - 1;
            }
        }
    }
    if (!best)
        return false;
    Movement::PointsArray path;
    for (int n = best; n >= 0; n = queue[n].parent)
        path.push_back(queue[n].pos);
    std::reverse(path.begin(), path.end());
    if (Additional(p, near, path))
        return false;
    result = std::move(path);
    return true;
}

inline bool FindShortWithdrawal(Player* p, Neighbors const& near, Trail const& t, float heading, Route& best)
{
    auto start = LocationOf(p);
    PathGenerator probe(p);
    for (int i = 0; i < 12; ++i)
    {
        float angle = heading + i * .52359878f;
        G3D::Vector3 step(std::cos(angle), std::sin(angle), 0);
        Movement::PointsArray path{start};
        for (int n = 1; n <= 6; ++n)
        {
            auto from = path.back();
            auto end = from + step;
            if (!GroundEdge(p, probe, from, end) || !ClearEdge(p, near, from, end, true))
                break;
            path.push_back(end);
            if (n < 3 || Additional(p, near, path))
                continue;
            float gain = 0;
            Position goal(end.x, end.y, end.z);
            for (auto* enemy : p->getAttackers())
                gain += enemy->GetDistance(goal) - enemy->GetDistance(p);
            float retrace = WithdrawalCost(t, path);
            if (gain > .5f && (!best.usable || gain - retrace > best.score))
                best = {goal, gain - retrace, 0, true, path, retrace};
        }
    }
    return best.usable;
}

inline bool Redirect(Player* p, Trail& t, bool escape, float heading)
{
    if (escape && !t.retreating)
        t.withdrawalStarts.clear();
    auto near = Watch(p, 77.f);
    Route best;
    if (escape)
    {
        if (t.corridor)
            Consider(p, near, best, *t.corridor, true, 11.f);
        unsigned samples = 0;
        for (auto it = t.path.rbegin(); it != t.path.rend() && samples < 5; ++it)
            if (p->GetDistance(*it) >= 12.f && p->GetDistance(*it) <= 36.f)
            {
                if (t.corridor && it->GetExactDist(*t.corridor) < 1.f)
                    continue;
                Consider(p, near, best, *it, true, 7.f);
                ++samples;
            }
    }

    // Try alternatives even when the old trail runs through respawned mobs.
    // Reject any candidate unsupported by the local navigation mesh.
    for (float radius : {30.f, 15.f, 10.f})
    {
        if (!escape && radius == 10.f)
            break;
        int half = escape ? 8 : 4;
        for (int i = 1 - half; i <= half; ++i)
        {
            float angle = heading + i * (3.14159265f / half);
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
        if (best.usable && !best.adds && best.retrace < 16.f)
            break;
    }
    if (escape && (!best.usable || best.adds || best.retrace >= 16.f) && !t.retryGround)
    {
        t.retryGround = 2000;
        Movement::PointsArray open;
        if (FindGroundExit(p, near, heading, 0.f, open, &t))
        {
            auto end = open.back();
            float retrace = WithdrawalCost(t, open);
            if (!best.usable || best.adds || retrace < best.retrace)
            {
                best = {Position(end.x, end.y, end.z), 0, 0, true, std::move(open), retrace};
                Record(p, "escape_surface", uint32(best.points.size()));
            }
        }
    }
    if (escape && (!best.usable || best.adds || best.retrace >= 16.f))
    {
        Route shortRoute;
        if (FindShortWithdrawal(p, near, t, heading, shortRoute)
            && (!best.usable || best.adds || shortRoute.retrace < best.retrace))
        {
            best = std::move(shortRoute);
            Record(p, "escape_short_path", uint32(best.points.size()));
        }
    }
    if (!best.usable)
        return false;

    if (escape)
    {
        // A short spline can finish before the 1.7 s separation check. Compare
        // completed legs with the whole escape, including changes of pursuer.
        if (!t.retreating)
        {
            t.farthestExit = 0.f;
            t.recycledLegs = 0;
        }
        else
        {
            float reached = (LocationOf(p) - t.origin).length();
            t.farthestExit = std::max(t.farthestExit, reached);
            float proposed = best.end.GetExactDist(t.origin.x, t.origin.y, t.origin.z);
            if (proposed >= t.farthestExit + 2.f && !best.adds)
                t.recycledLegs = 0;
            else if (++t.recycledLegs >= 3)
            {
                Record(p, "escape_no_net_gain", t.recycledLegs, uint32(reached), uint32(proposed));
                return false;
            }
        }
        if (best.adds && p->getAttackers().size() > 1 && p->GetHealthPct() > 40.f)
            return false;
        // A manageable pursuer is preferable to recruiting fresh attackers.
        // Keep the emergency route available if standing becomes untenable.
        if (best.adds && p->getAttackers().size() == 1 && p->GetHealthPct() > 40.f)
        {
            auto* enemy = (*p->getAttackers().begin())->ToCreature();
            auto const& encounter = Local<Encounter>(*Find(p));
            bool canStand = enemy && !enemy->isElite() && enemy->GetLevel() <= p->GetLevel()
                && p->GetHealthPct() > 9.f * encounter.incoming;
            if (canStand || (!t.retreating && best.adds >= 2))
                return false;
        }
        // Only abandon an offensive cast once an exit has been selected.
        // Repeated failed searches must leave time to finish a spell.
        if (auto* spell = p->GetCurrentSpell(CURRENT_GENERIC_SPELL))
        {
            if (spell->GetSpellInfo()->IsPositive())
                return false;
            p->InterruptSpell(CURRENT_GENERIC_SPELL, false);
        }
        if (!t.retreating)
            t.origin = LocationOf(p);
        t.RememberWithdrawal(LocationOf(p));
        p->AttackStop();
        t.retreating = true;
        t.destination = best.end;
        t.pursuers.clear();
        for (auto* enemy : p->getAttackers())
            t.pursuers.push_back(enemy->GetGUID());
        t.gainCheck = 1700;
        t.clearance = PursuitClearance(p);
        t.distanceFromOrigin = (LocationOf(p) - t.origin).length();
        t.plannedContacts.clear();
        if (best.adds)
            for (Creature* mob : near)
                if (ContactsRoute(p, mob, best.points))
                    t.plannedContacts.push_back(mob->GetGUID());
        t.path.clear();
        t.corridor.reset();
    }
    t.heading = std::atan2(best.end.GetPositionY() - p->GetPositionY(), best.end.GetPositionX() - p->GetPositionX());
    if (!escape && std::abs(std::sin(t.heading - heading)) > .4f)
        t.flank = std::sin(t.heading - heading) > 0 ? 1 : -1;
    t.last = p->GetPosition();
    t.moving = 7200;
    t.check = 350;
    // Follow the exact path assessed above, including its approach to the end.
    p->GetMotionMaster()->MoveSplinePath(&best.points);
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

inline bool ThreatAhead(Player* p, bool strict, float& heading, Trail const* retreat = nullptr, bool* descent = nullptr)
{
    if (!p->isMoving() || !p->movespline || !p->movespline->Initialized()
        || p->movespline->Finalized() || p->movespline->onTransport)
        return false;
    // A fast retreat covers more ground between checks than a normal run.
    float lookahead = retreat ? std::clamp(2.5f * p->movespline->Velocity(), 13.f, 31.f) : 13.f;
    auto points = Preview(p, strict ? lookahead : 31.f);
    if (points.size() < 2)
        return false;
    auto from = points.front();
    auto step = points.back() - from;
    heading = std::atan2(step.y, step.x);
    // Normal travel can enter a steep descent before a hostile below
    // the ridge comes into line of sight. Check the next ground samples.
    for (size_t i = 1; i < points.size(); ++i)
    {
        if (UnsafeDownhill(points[i-1], points[i]))
        {
            if (descent)
                *descent = true;
            Record(p, "unsafe_descent");
            return true;
        }
    }
    if (retreat)
    {
        for (auto* mob : Watch(p, 75.f))
            if (std::find(retreat->plannedContacts.begin(), retreat->plannedContacts.end(), mob->GetGUID()) == retreat->plannedContacts.end()
                && (ContactsRoute(p, mob, points)
                    || (mob->GetDistance(retreat->destination) < mob->GetAggroRange(p) + 1.f
                        && mob->GetDistance(retreat->destination) < mob->GetDistance(p) - .4f)))
                return true;
        return false;
    }
    float memory = 0;
    for (size_t i = 1; i < points.size(); ++i)
    {
        if (!strict && Returning(p, points[i-1], points[i]))
            return true;
        memory = std::max(memory, Crossing(p, points[i-1], points[i]));
    }
    // Block a fresh entry into a previous lethal pull before sight lines
    // open up. Never block a trapped character from leaving it.
    if (!strict && memory > .64f && memory > Exposure(p, from.x, from.y, from.z) + .04f)
        return true;
    unsigned approaching = 0;
    for (auto* mob : Watch(p, 75.f))
    {
        float current = Clearance(p, mob, from, from);
        float margin = current;
        for (size_t i = 1; i < points.size(); ++i)
            margin = std::min(margin, ForecastClearance(p, mob, points[i-1], points[i]));
        // Current line of sight can hide the next group behind a ridge.
        if (margin > Buffer(p, mob) + 5.f * memory || margin >= current - .25f)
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
        if (UnsafeDownhill(prev, v) || p->GetMap()->HasEnoughWater(p, v.x, v.y, v.z) || Returning(p, prev, v))
            return false;
        if (leg.IsWalkableClimb(prev.x, prev.y, prev.z, v.x, v.y, v.z))
            plan.push_back(v);
        else if (!Footing(p, leg, plan, v))
            return false;
    }
    return true;
}

inline bool Bypass(Player* p, Trail& t, G3D::Vector3 goal, bool descent)
{
    auto from = LocationOf(p);
    auto delta = goal - from;
    float distance = std::hypot(delta.x, delta.y);
    if (distance < (descent ? 8.f : 32.f) || distance > 96.f)
    {
        Record(p, "short_preview", uint32(distance));
        return false;
    }
    unsigned walkable = 0;
    auto near = Watch(p, descent ? 155.f : 110.f);
    Movement::PointsArray best;
    float limit = distance * 2.2f + 24.f;
    int side = 0;
    auto offsets = std::array{24.f, 36.f, 48.f, 64.f, 80.f};
    unsigned count = descent ? unsigned(offsets.size()) : 3u;
    for (unsigned i = 0; i < count; ++i)
    {
        float offset = offsets[i];
        // Wider turns may first need to stay on the current ledge.
        bool wide = i >= 3;
        if (wide && !best.empty())
            break;
        if (wide)
            limit = std::min(220.f, std::max(limit, distance * 2.f + 125.f));
        for (int sign : {1, -1})
        {
            auto bend = wide ? from : from + delta * .5f;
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
            if (peak > .64f && peak > Exposure(p, from.x, from.y, from.z) + .04f)
                continue;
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
        Record(p, "no_bypass", uint32(distance), 2 * count, walkable);
        return false;
    }
    t.flank = side;
    t.rejoin = best.back();
    t.bypass = true;
    t.moving = 38000;
    t.check = 250;
    p->GetMotionMaster()->MoveSplinePath(&best);
    Record(p, descent ? "descent_bypass_start" : "bypass_start", uint32(best.size()), 0, uint32(distance));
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
inline void LeaveApproach(Player* p, PlayerbotAI* ai, Trail& t, float heading, bool descent = false)
{
    Halt(p);
    auto& slot = *Find(p);
    Local<Journey>(slot).RememberBlock(p, heading, descent);
    // The rejected heading already belongs to Journey. Marking a fictitious
    // fight ten yards ahead overwrote the real pull and renewed the avoidance
    // zone on every new attempt, even if only the exit led that way.
    t.Defer(p, ai, !descent);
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

// A patrol can reach a stopped bot after it has finished a valid bypass.
// Only relocate on a verified path that increases separation without adds.
inline bool LeavePatrol(Player* p, Trail& t)
{
    if (p->isMoving() || p->IsNonMeleeSpellCast(false) || p->GetLootGUID() || p->GetTransport())
        return false;
    auto at = LocationOf(p);
    auto near = Watch(p, 70.f);
    Creature* threat = nullptr;
    float closest = 6.f;
    for (auto* mob : near)
    {
        if (!Outmatched(int(mob->GetLevel()) - p->GetLevel(), mob->isElite()))
            continue;
        auto to = PatrolLead(mob, LocationOf(mob), 3.f, 20.f);
        float margin = SegmentDistance(at, LocationOf(mob), to) - mob->GetAggroRange(p);
        if (margin < closest && p->IsWithinLOSInMap(mob))
        {
            threat = mob;
            closest = margin;
        }
    }
    if (!threat)
        return false;
    Route best;
    float away = threat->GetAngle(p);
    for (float radius : {20.f, 12.f})
    {
        for (int i : {0, 1, -1, 2, -2})
        {
            float angle = away + .55f * i;
            float x = at.x + radius * std::cos(angle), y = at.y + radius * std::sin(angle);
            float z = p->GetMap()->GetHeight(x, y, at.z + 5.f, true, 12.f);
            if (std::isfinite(z) && std::abs(z - at.z) < 6.f)
                Consider(p, near, best, Position(x, y, z), false, 10.f * std::cos(angle - away));
        }
        if (best.usable)
            break;
    }
    if (!best.usable)
        return false;
    t.moving = 5500;
    t.check = 250;
    p->GetMotionMaster()->MoveSplinePath(&best.points);
    Record(p, "patrol_clearance", threat->GetEntry(), threat->GetLevel(), uint32(p->GetDistance(best.end)));
    return true;
}

inline bool HandleTravel(Player* p, PlayerbotAI* ai, Trail& t, bool observeEscape = false)
{
    if (t.retreating)
    {
        t.retreating = false;
        t.moving = 0;
        t.Defer(p, ai);
        t.recovery = 12000;
        if (auto* slot = Find(p))
            Local<RecentFight>(*slot) = {t.origin, p->GetMapId(), std::time(nullptr) + 90};
        Record(p, observeEscape ? "withdraw_left_combat" : "escaped", t.ignored);
    }
    if (t.recovery && p->GetHealthPct() < 80.f)
    {
        if (auto* slot = Find(p))
            Local<Encounter>(*slot).Recover(p, ai, true);
        if (Watch(p, 24.f).empty())
        {
            if (p->isMoving())
                Halt(p);
            return false; // allow normal recovery spells and food
        }
    }
    if (t.hold)
        return true;
    t.Remember(p);
    if (t.moving && p->isMoving())
    {
        if (t.check)
            return true;
        float angle = 0;
        bool descent = false;
        if (!ThreatAhead(p, true, angle, nullptr, &descent))
        {
            t.check = 300;
            return true;
        }
        FinishBypass(p, t, true);
        LeaveApproach(p, ai, t, angle, descent);
        return true;
    }
    FinishBypass(p, t, false);
    t.moving = 0;
    if (t.check || t.retry)
        return false;
    t.check = 250;
    float heading = 0;
    if (!p->isMoving())
    {
        t.check = 650;
        return LeavePatrol(p, t);
    }
    bool descent = false;
    if (!ThreatAhead(p, false, heading, nullptr, &descent))
    {
        t.ReserveCorridor(p);
        return false;
    }
    auto join = Preview(p, 84.f).back();
    Halt(p);
    t.detourWindow = 18000;
    if (Bypass(p, t, join, descent))
        return true;
    if (!t.detours)
        t.firstDetour = p->GetPosition();
    if (descent || (t.detours && p->GetExactDist(t.firstDetour) < 14.f) || ++t.detours >= 3)
    {
        LeaveApproach(p, ai, t, heading, descent);
        return true;
    }
    if (!Redirect(p, t, false, heading))
        LeaveApproach(p, ai, t, heading);
    return true;
}

inline bool PrepareCombatForm(Player* p, PlayerbotAI* ai)
{
    auto form = p->GetShapeshiftForm();
    if (p->getClass() != CLASS_DRUID || (form != FORM_TRAVEL && form != FORM_AQUA)
        || p->getAttackers().empty() || p->IsFalling() || p->IsInWater() || p->IsInFlight() || p->GetTransport()
        || p->IsNonMeleeSpellCast(false) || p->HasUnitState(UNIT_STATE_LOST_CONTROL))
        return false;
    ai->RemoveShapeshift();
    if (p->GetShapeshiftForm() != FORM_NONE)
        return false;
    Record(p, "combat_form_released", uint32(form), p->GetHealth(), p->GetPower(POWER_MANA));
    ai->SetNextCheckDelay(0);
    return true;
}

inline bool DefensibleTarget(Player* p, Unit* enemy)
{
    return enemy && enemy->IsAlive() && enemy->GetVictim() == p && p->IsValidAttackTarget(enemy)
        && !enemy->HasBreakableByDamageCrowdControlAura() && p->IsWithinLOSInMap(enemy);
}

inline bool ReadyCombatSpell(Player* p, Unit* enemy, SpellInfo const* spell)
{
    return Druid::Ready(p, spell) && spell->CheckShapeshift(p->GetShapeshiftForm()) == SPELL_CAST_OK
        && p->IsWithinDistInMap(enemy, p->GetSpellMaxRangeForTarget(enemy, spell))
        && p->IsWithinLOSInMap(enemy) && !enemy->IsImmunedToSpell(spell);
}

inline bool BeginDefenseAttack(Player* p, PlayerbotAI* ai, Unit* enemy)
{
    if (p->HasUnitState(UNIT_STATE_LOST_CONTROL) || p->IsNonMeleeSpellCast(false)
        || !DefensibleTarget(p, enemy) || !p->IsWithinMeleeRange(enemy)
        || (p->GetVictim() == enemy && p->HasUnitState(UNIT_STATE_MELEE_ATTACKING)))
        return false;
    p->SetFacingToObject(enemy);
    if (!p->Attack(enemy, true) || p->GetVictim() != enemy || !p->HasUnitState(UNIT_STATE_MELEE_ATTACKING))
        return false;
    ai->SetNextCheckDelay(0);
    Record(p, "defend_in_place", enemy->GetEntry(), enemy->GetHealth());
    return true;
}

inline bool DefendWithoutPath(Player* p, PlayerbotAI* ai, Encounter& state, bool engaged)
{
    if (p->IsInWorld() && engaged && PrepareCombatForm(p, ai))
        return true;
    if (state.Recover(p, ai) || (engaged && DruidCombat(p, ai, state.incoming)))
        return true;
    if (!engaged || p->HasUnitState(UNIT_STATE_LOST_CONTROL))
        return false;
    if (p->IsNonMeleeSpellCast(false))
        return true;
    Unit* enemy = p->GetVictim();
    if (!DefensibleTarget(p, enemy))
    {
        enemy = nullptr;
        for (auto* attacker : p->getAttackers())
            if (DefensibleTarget(p, attacker) && (!enemy || p->GetDistance(attacker) < p->GetDistance(enemy)))
                enemy = attacker;
    }
    if (!enemy || BeginDefenseAttack(p, ai, enemy))
        return enemy != nullptr;
    uint32 first = p->getClass() == CLASS_MAGE ? 2136 : p->getClass() == CLASS_DRUID ? 8921 : 0;
    auto const* spell = first ? Druid::Learned(p, first) : nullptr;
    if (enemy->HasAuraType(SPELL_AURA_MOD_ROOT) || !ReadyCombatSpell(p, enemy, spell)
        || enemy->HasAura(spell->Id, p->GetGUID()) || !ai->CanCastSpell(spell->Id, enemy)
        || !ai->CastSpell(spell->Id, enemy))
        return false;
    Record(p, "trapped_instant_request", spell->Id, enemy->GetEntry(), enemy->GetHealth());
    return true;
}

inline bool CompleteFightInstead(Player* p, PlayerbotAI* ai, Encounter const& state)
{
    if (p->getAttackers().size() != 1 || !state.targetHp || state.outgoing <= 0.f
        || !SafeFinish(p->GetHealthPct(), state.incoming, state.targetHp / state.outgoing))
        return false;
    auto* enemy = *p->getAttackers().begin();
    if (enemy->GetGUID() != state.victim || !DefensibleTarget(p, enemy) || !p->IsWithinMeleeRange(enemy))
        return false;
    return (p->GetVictim() == enemy && p->HasUnitState(UNIT_STATE_MELEE_ATTACKING))
        || BeginDefenseAttack(p, ai, enemy);
}

inline bool NewPursuer(Player* p, Trail const& t)
{
    return std::any_of(p->getAttackers().begin(), p->getAttackers().end(), [&](Unit* enemy) {
        return std::find(t.pursuers.begin(), t.pursuers.end(), enemy->GetGUID()) == t.pursuers.end();
    });
}

inline bool LosingSeparation(Player* p, Trail& t)
{
    if (t.gainCheck)
        return false;
    float clearance = PursuitClearance(p);
    float distance = (LocationOf(p) - t.origin).length();
    // A melee pursuer that matches running speed can still be led off its
    // leash. Continue while the route increases distance from the contact.
    bool gained = clearance >= t.clearance + 1.f
        || (clearance >= t.clearance - 1.f && distance >= t.distanceFromOrigin + 3.f);
    t.clearance = clearance;
    t.distanceFromOrigin = distance;
    t.gainCheck = 1700;
    return !gained;
}

inline bool TravelSafety(Player* p, PlayerbotAI* ai, Member& member, uint32 elapsed, bool fighting,
                         bool observeEscape = false, bool verifyMotion = false)
{
    auto& t = Local<Trail>(member);
    t.Update(p, elapsed);
    bool engaged = p->IsInCombat() || !p->getAttackers().empty();
    DruidTacticsUpdate(p, ai, member, elapsed, engaged);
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
        t.escapeFailures = 0;
        t.recycledLegs = 0;
        return HandleTravel(p, ai, t, observeEscape);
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
        return engaged && (PrepareCombatForm(p, ai) || DruidCombat(p, ai, state.incoming));
    t.hold = 0;
    bool unsafeSpline = false;
    bool newPursuer = (t.retreating || t.escapeFailures) && (more || NewPursuer(p, t));
    // A spline can advance while the movement flag is clear. Re-evaluate at
    // the normal corridor check, or immediately when a new threat appears.
    if (verifyMotion && t.moving && t.retreating && !p->isMoving() && !newPursuer && t.check
        && (p->GetExactDist(t.last) > .05f || (p->movespline && p->movespline->Initialized()
            && !p->movespline->Finalized() && !p->movespline->onTransport)))
        return true;
    if (t.moving && t.retreating && p->isMoving())
    {
        if (t.check && !newPursuer)
            return true;
        t.check = 550;
        float angle = 0;
        unsafeSpline = newPursuer || LosingSeparation(p, t) || ThreatAhead(p, true, angle, &t);
        bool progressed = p->GetExactDist(t.last) >= .6f;
        t.last = p->GetPosition();
        if (progressed)
            t.RememberWithdrawal(LocationOf(p));
        if (!unsafeSpline)
        {
            if (!DruidWithdrawal(p, ai) && !state.Recover(p, ai, true))
                DruidGraspWithdrawal(p, ai);
            return true;
        }
    }
    if (t.escapeFailures && (more || newPursuer || p->GetExactDist(t.escapeProbe) > 3.f))
    {
        t.escapeFailures = 0;
        t.retry = 0;
    }
    auto* current = p->GetCurrentSpell(CURRENT_GENERIC_SPELL);
    if (unsafeSpline)
    {
        Halt(p);
        t.moving = 0;
        Record(p, "withdraw_halted", count);
    }
    if (t.retreating && CompleteFightInstead(p, ai, state))
    {
        t.retreating = false;
        t.moving = t.retry = t.escapeFailures = 0;
        Record(p, "withdraw_finish_confirmed", count, state.targetHp);
        return true;
    }
    if (t.escapeFailures && t.retry && !more && !newPursuer && !unsafeSpline)
        return DefendWithoutPath(p, ai, state, engaged);
    if (current && current->GetSpellInfo()->IsPositive())
        return true;
    if (!state.escapeRequested)
    {
        Record(p, "escape_decision", count, uint32(state.incoming * 10), uint32(p->GetHealthPct()));
        state.escapeRequested = true;
    }
    t.moving = 0;
    float heading = t.heading;
    if ((!t.retreating || newPursuer) && count && !p->getAttackers().empty())
        heading = (*p->getAttackers().begin())->GetAngle(p);
    if (Redirect(p, t, true, heading))
    {
        t.escapeFailures = 0;
        t.retry = 0;
        DruidWithdrawal(p, ai);
        return true;
    }
    uint32 casting = current ? current->GetSpellInfo()->Id : 0;
    if (t.retreating && p->isMoving())
        Halt(p);
    t.pursuers.clear();
    for (auto* enemy : p->getAttackers())
        t.pursuers.push_back(enemy->GetGUID());
    t.escapeProbe = p->GetPosition();
    t.escapeFailures = std::min(t.escapeFailures + 1, 4u);
    t.retry = 750u << (t.escapeFailures - 1);
    Record(p, "no_escape_path", count, casting, state.targetHp);
    Record(p, "escape_retry", count, t.escapeFailures, t.retry);
    return DefendWithoutPath(p, ai, state, engaged);
}
}
