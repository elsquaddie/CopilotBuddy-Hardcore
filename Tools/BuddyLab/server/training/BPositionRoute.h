#pragma once

inline bool RouteTo(Player* p, Member& member, MassPractice const& state, Hold& h, Creature* add, Creature* focus)
{
    auto near = Watch(p, 60.f);
    near.remove_if([&](Creature* npc) { return state.Includes(npc->GetGUID()); });
    auto start = LocationOf(p), away = start - LocationOf(add);
    float speed = std::max(1.f, p->GetSpeed(MOVE_RUN));
    float radius = add->GetMeleeRange(p) + speed * .35f + .5f;
    float heading = std::atan2(away.y, away.x);
    bool caster = bool(Druid::HostileCast(p, focus));
    Route best;
    for (float turn : {0.f, .78f, -.78f, 1.5f, -1.5f})
    {
        Movement::PointsArray path{start};
        PathGenerator mesh(p);
        for (uint32 n = 1; n <= 6; ++n)
        {
            auto point = path.back() + G3D::Vector3(2.f * std::cos(heading + turn), 2.f * std::sin(heading + turn), 0.f);
            if (!GroundEdge(p, mesh, path.back(), point) || !ClearEdge(p, near, path.back(), point, false))
                break;
            auto previous = path.back();
            if (!GroundEdge(p, mesh, point, previous)) break;
            path.push_back(point);
            if ((point - LocationOf(add)).length() <= radius || (point - LocationOf(focus)).length() > 27.f
                || Additional(p, near, path)) continue;
            bool cover = !focus->IsWithinLOS(point.x, point.y, point.z + p->GetCollisionHeight());
            if (!UsefulMove(h.unsafe, caster, cover)) continue;
            float score = (cover ? 15.f : 0.f) - 2.f * n;
            Consider(p, near, best, Position(point.x, point.y, point.z), false, score);
            if (!caster || cover) break;
        }
    }
    if (!best.usable || best.adds || best.end.GetExactDist(add->GetPosition()) <= radius) return false;
    // Consider may choose a mesh route other than the sampled ray.
    auto actual = best.points.back();
    if ((actual - LocationOf(add)).length() <= radius || (actual - LocationOf(focus)).length() > 27.f)
        return false;
    float length = 0;
    for (size_t i=1; i<best.points.size(); ++i)
    {
        auto a = best.points[i-1], b = best.points[i];
        if (!ClearEdge(p, near, a, b, false) || UnsafeDownhill(b, a)) return false;
        if (h.outside && (b - LocationOf(add)).length() < radius) return false;
        length += (b-a).length();
    }
    auto travel = uint32(length / speed * 1000.f) + 350;
    if (travel >= h.remaining) return false;
    h.cover = !focus->IsWithinLOS(actual.x, actual.y, actual.z + p->GetCollisionHeight());
    if (!UsefulMove(h.unsafe, caster, h.cover)) return false;
    h.hidden = h.pulled = false;
    h.anchor = focus->GetPosition();
    h.focus = focus->GetGUID();
    h.arrived = state.elapsed + travel;
    ++h.steps;
    Local<Trail>(member).moving = travel;
    p->GetMotionMaster()->MoveSplinePath(&best.points);
    Log(p, state, h.cover ? "b1_cover_sent" : "b1_step_sent", h, travel);
    return true;
}

inline bool PositionFor(Player* p, Member& member, MassPractice const& state, Hold& h,
                        Creature* add, Creature* focus, bool danger)
{
    if (p->GetVictim() == add) p->AttackStop();
    float distance = p->GetExactDist(add);
    bool asleep = !add->HasAuraType(SPELL_AURA_MOD_ROOT) && add->HasBreakableByDamageCrowdControlAura();
    bool clear = !add->IsWithinMeleeRange(p) && Separated(distance, add->GetMeleeRange(p), p->GetSpeed(MOVE_RUN), .25f);
    h.unsafe = (!clear && !asleep) || h.remaining < 600;
    if (clear != h.outside)
    {
        Log(p, state, clear ? "b1_outside" : "b1_exposed", h, uint32(distance * 100));
        h.outside = clear;
    }
    if (focus->GetGUID() != h.focus) h.cover = h.hidden = false;
    if (h.cover && !h.hidden && !p->IsWithinLOSInMap(focus))
    {
        h.hidden = true;
        Log(p, state, "b1_cover_reached", h, focus->GetGUID().GetCounter());
    }
    if (h.hidden && !h.pulled && focus->GetExactDist(h.anchor) >= 2.f && p->IsWithinLOSInMap(focus))
    {
        h.pulled = true;
        Log(p, state, "b1_cover_follow", h, focus->GetGUID().GetCounter());
    }
    if (danger || h.remaining <= 750) return false;
    if (state.elapsed < h.arrived && p->isMoving()) return true;
    // A caster must have a chance to follow the player into the new line
    // before ordinary range checks treat lost LOS as an unusable target.
    if (h.hidden && !h.pulled && !h.unsafe && !p->IsWithinLOSInMap(focus)
        && WaitForCover(state.elapsed - std::min(state.elapsed, h.arrived), h.remaining,
                        p->GetHealthPct(), Local<Encounter>(member).incoming))
        return true;
    if (!h.unsafe && (!Druid::HostileCast(p, focus) || h.steps)) return false;
    if (state.elapsed < h.retry || h.steps >= 2 || p->IsNonMeleeSpellCast(false)) return false;
    h.retry = state.elapsed + 950;
    if (RouteTo(p, member, state, h, add, focus)) return true;
    Log(p, state, h.unsafe ? "b1_no_route" : "b1_no_cover", h, uint32(distance * 100));
    return false;
}