#pragma once

// If the usual route doubles back, search connected ground with the net
// progress requirement applied at selection time. Keep the original safety
// checks and retry budget for movements that cannot be improved.
inline void TrainingExit(Player* p, Trail& trail, Neighbors const& near, Route& best, float& proposed)
{
    if (!BattleMode::Enabled()) return;
    auto* m = Find(p);
    if (!m) return;
    auto const& state = Local<MassPractice>(*m);
    auto& a = Local<BattleMode::Assignment>(*m);
    if (!state.active || a.serial != state.serial || !BPressure::ExitArm(a.arm)
        || !BPressure::NeedsExit(trail.farthestExit, proposed, best.adds, trail.recycledLegs, state.elapsed < a.nextExitSearch))
        return;

    // The unrestricted ground search may already have consumed retryGround
    // in this very call. Rate limit this constrained search independently.
    a.nextExitSearch = state.elapsed + 2000;
    auto delta = LocationOf(p) - trail.origin;
    auto allowed = [&](G3D::Vector3 const& point) {
        if ((point - trail.origin).length() < trail.farthestExit + 2.f) return false;
        Position goal(point.x, point.y, point.z);
        for (auto* enemy : p->getAttackers())
            if (enemy->GetDistance(goal) < enemy->GetDistance(p)) return false;
        return true;
    };
    Movement::PointsArray path;
    if (!FindGroundExit(p, near, std::atan2(delta.y, delta.x), 0.f, path, &trail, allowed))
    {
        Record(p, "escape_b_none", state.serial, uint32(trail.farthestExit), uint32(proposed));
        return;
    }
    auto end = path.back();
    float cost = WithdrawalCost(trail, path);
    best = {Position(end.x, end.y, end.z), 0, 0, true, std::move(path), cost};
    proposed = (end - trail.origin).length();
    Record(p, "escape_b_alternative", state.serial, uint32(trail.farthestExit), uint32(proposed));
}
