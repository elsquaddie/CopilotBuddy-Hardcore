#pragma once
#include "PairedOpening.h"
#include "BPosition.h"
#include "BPositionNatural.h"

// Training overlay only. No changes to spell, attack or movement mechanics.
namespace PairedTrial
{
inline bool Begin(Player* p, PlayerbotAI*, Member& member, MassPractice const& state,
                  std::array<TempSummon*, 3> const& units, uint32 initial, std::vector<Position> const& staged)
{
    if (!Enabled())
        return false;
    auto& trial = Local<Opening>(member);
    trial = {};
    trial.serial = state.serial;
    trial.count = initial;
    trial.plan = Allocate(p, member, state);
    trial.tryRoot = BattleMode::Enabled() ? BattleMode::Positioning(member, state) && initial >= 2
                                         : trial.plan == Split || trial.plan == SplitHot;
    Event(p, state, trial, "a3_assignment", trial.plan, state.arm);
    if (trial.plan == Legacy || trial.plan == Standard || trial.plan == Split)
        return false;
    // Retain the same rolled creatures in their verified staging area
    // until the preparation is over. No active combat is repositioned.
    trial.staged = true;
    for (uint32 i = 0; i < initial; ++i)
    {
        units[i]->SetHomePosition(staged[i]);
        auto at = staged[i];
        units[i]->NearTeleportTo(at);
    }
    return true;
}

inline bool Release(Player* p, PlayerbotAI* ai, Member& member, MassPractice& state, Opening& trial)
{
    trial.staged = false;
    std::array<Creature*, 3> units{};
    for (uint32 i = 0; i < trial.count; ++i)
    {
        auto const guid = state.opponents[i].guid;
        auto* npc = units[i] = p->GetMap()->GetCreature(guid);
        if (!npc || !npc->IsAlive() || npc->IsInCombat() || npc->GetHealth() != npc->GetMaxHealth())
        {
            Event(p, state, trial, "a3_staging_failed", i);
            InterruptMass(p, member, state, npc ? MassInterrupt::OtherVictim : MassInterrupt::MissingNPC, guid);
            return true;
        }
    }
    for (uint32 i = 0; i < trial.count; ++i)
    {
        units[i]->SetHomePosition(state.positions[i]);
        units[i]->NearTeleportTo(state.positions[i]);
        if (units[i]->GetExactDist(state.positions[i]) > .05f || !p->IsWithinLOSInMap(units[i]))
        {
            Event(p, state, trial, "a3_geometry_changed", i);
            InterruptMass(p, member, state, MassInterrupt::AddUnavailable, units[i]->GetGUID());
            return true;
        }
    }
    Event(p, state, trial, "a3_contact_request", trial.plan, p->GetPower(POWER_MANA));
    if (BPosition::NaturalPull(p, ai, member, state)) return true;
    for (uint32 i = 0; i < trial.count; ++i)
        units[i]->AI()->AttackStart(p);
    BPosition::Pull(p, ai, member, state, units[0]);
    return true;
}

inline bool Tick(Player* p, PlayerbotAI* ai, Member& member, MassPractice& state, uint32 elapsed)
{
    if (!Enabled())
        return false;
    auto& trial = Local<Opening>(member);
    if (trial.serial != state.serial)
        return false;
    ObserveHots(p, state, trial);
    if (!trial.staged)
        return false;
    trial.prep += elapsed;
    if (p->IsInCombat() || !p->getAttackers().empty() || p->isMoving() || !p->IsAlive())
    {
        trial.staged = false;
        Event(p, state, trial, "a3_prep_interrupted", trial.plan);
        if (!p->getAttackers().empty())
            InterruptMass(p, member, state, MassInterrupt::HeroAttacker, {}, *p->getAttackers().begin());
        else
            EndMass(p, member, state, p->IsAlive() ? MassOutcome::Interrupted : MassOutcome::Death);
        return true;
    }
    if (trial.prep >= 8000)
        Event(p, state, trial, "a3_prep_timeout", trial.pending);
    else if (Prepare(p, ai, state, trial))
        return true;
    return Release(p, ai, member, state, trial);
}

inline bool StepOutside(Player* p, Unit* enemy, Member& member, uint32 window)
{
    if (window < 1750 || p->isMoving() || p->IsNonMeleeSpellCast(false))
        return false;
    auto nearby = Watch(p, 50.f);
    auto start = LocationOf(p);
    auto away = start - LocationOf(enemy);
    Route best;
    for (float turn : {0.f, -.65f, .65f})
    {
        auto angle = std::atan2(away.y, away.x) + turn;
        Movement::PointsArray path{start};
        PathGenerator probe(p);
        for (int n = 0; n < 5; ++n)
        {
            auto next = path.back() + G3D::Vector3(2.f * std::cos(angle), 2.f * std::sin(angle), 0.f);
            if (!GroundEdge(p, probe, path.back(), next) || !ClearEdge(p, nearby, path.back(), next, false))
                break;
            path.push_back(next);
        }
        if (path.size() != 6 || Additional(p, nearby, path))
            continue;
        auto end = path.back();
        Consider(p, nearby, best, Position(end.x, end.y, end.z), false, -std::abs(turn));
    }
    if (!best.usable || best.adds || best.end.GetExactDist(enemy->GetPosition()) <= enemy->GetMeleeRange(p) + 1.f)
        return false;
    Local<Trail>(member).moving = 1900;
    p->GetMotionMaster()->MoveSplinePath(&best.points);
    return true;
}

inline bool OpenSplit(Player* p, PlayerbotAI* ai, Member& member, MassPractice const& state, Opening& trial)
{
    auto* spell = Druid::Learned(p, FieldDruid::Roots);
    if (spell && p->GetSpellHistory()->HasGlobalCooldown(spell) && state.elapsed < 1800)
        return true;
    trial.tryRoot = false;
    uint32 i = state.opponents[1].model.kind == 2 ? 0 : 1;
    auto* add = p->GetMap()->GetCreature(state.opponents[i].guid);
    auto* focus = p->GetMap()->GetCreature(state.opponents[1-i].guid);
    if (!add || !focus || !focus->IsAlive() || !Druid::Ready(p, spell) || add->GetVictim() != p
        || trial.count != 2 || !p->IsWithinLOSInMap(add) || add->IsImmunedToSpell(spell)
        || add->HasAuraType(SPELL_AURA_MOD_ROOT) || add->HasAuraType(SPELL_AURA_PERIODIC_DAMAGE)
        || add->HasAuraType(SPELL_AURA_PERIODIC_DAMAGE_PERCENT) || FieldDruid::RangedThreat(add))
    {
        Event(p, state, trial, "a3_split_unavailable", spell ? spell->Id : 0);
        return false;
    }
    if (p->isMoving())
        p->StopMoving();
    if (p->GetVictim() == add)
        p->AttackStop();
    auto& active = Local<RootTrial::Trial>(member);
    Event(p, state, trial, "a3_root_request", spell->Id, unsigned(spell->GetRank()), add->GetGUID().GetCounter());
    if (RootTrial::Begin(p, ai, active, {focus, add, spell}) != ControlStep::HoldTick)
    {
        Event(p, state, trial, "a3_root_refused", spell->Id);
        return false;
    }
    trial.rooted = i + 1;
    trial.rootSpell = spell->Id;
    trial.delay = active.window;
    return true;
}

inline bool ObserveSplit(Player* p, Member& member, MassPractice const& state, Opening& trial, uint32 elapsed)
{
    auto i = trial.rooted - 1;
    auto guid = state.opponents[i].guid;
    auto* add = p->GetMap()->GetCreature(guid);
    auto* aura = add ? add->GetAura(trial.rootSpell, p->GetGUID()) : nullptr;
    if (!aura)
    {
        trial.delay -= std::min(trial.delay, elapsed);
        if (trial.delay && !trial.lastRoot)
            return true;
        auto* result = !trial.lastRoot ? "a3_root_unconfirmed"
            : trial.lastRoot > elapsed + 250 ? "a3_root_early_end" : "a3_root_expired";
        Event(p, state, trial, result, trial.rootSpell, trial.lastRoot, guid.GetCounter());
        trial.rooted = 0;
        return false;
    }
    if (!trial.lastRoot)
        Event(p, state, trial, "a3_root_confirmed", trial.rootSpell, aura->GetDuration(), guid.GetCounter());
    trial.lastRoot = uint32(std::max(0, aura->GetDuration()));
    auto distance = uint32(100.f * p->GetExactDist(add));
    if (!trial.dot && (add->HasAuraType(SPELL_AURA_PERIODIC_DAMAGE) || add->HasAuraType(SPELL_AURA_PERIODIC_DAMAGE_PERCENT)))
    {
        trial.dot = true;
        Event(p, state, trial, "a3_root_dot", trial.rootSpell, distance, guid.GetCounter());
    }
    if (add->IsWithinMeleeRange(p))
    {
        if (!trial.inReach)
            Event(p, state, trial, "a3_root_in_reach", trial.rootSpell, distance, guid.GetCounter());
        trial.inReach = true;
        if (!trial.moved && StepOutside(p, add, member, trial.lastRoot))
        {
            trial.moved = true;
            Event(p, state, trial, "a3_step_sent", trial.rootSpell, distance, guid.GetCounter());
            return true;
        }
        return trial.moved && p->isMoving();
    }
    if (!trial.outside || trial.inReach)
        Event(p, state, trial, trial.inReach ? "a3_left_reach" : "a3_already_outside",
              trial.rootSpell, distance, guid.GetCounter());
    trial.inReach = false;
    trial.outside = true;
    auto* focus = p->GetVictim();
    if (!trial.safeAttack && focus && focus->GetGUID() == state.opponents[1-i].guid && focus->IsAlive())
    {
        trial.safeAttack = true;
        Event(p, state, trial, "a3_focus_outside", trial.rootSpell, distance, focus->GetGUID().GetCounter());
    }
    return false;
}

inline bool Control(Player* p, PlayerbotAI* ai, Member& member, MassPractice const& state, uint32 elapsed)
{
    if (BattleMode::Enabled())
        return BattleMode::Positioning(member, state) && BPosition::Control(p, ai, member, state, elapsed);
    if (!Enabled())
        return false;
    auto& trial = Local<Opening>(member);
    if (trial.serial != state.serial || (!trial.tryRoot && !trial.rooted))
        return false;
    if (p->GetHealthPct() < 60.f || Local<Trail>(member).retreating || p->getAttackers().size() > 2)
    {
        Event(p, state, trial, "a3_defense_priority", trial.rootSpell);
        trial.tryRoot = false;
        trial.rooted = 0;
        return false;
    }
    // Delay the experimental opening only. Re-read target and spell at release;
    // never enqueue a stale command or delay the protection above.
    if (trial.tryRoot && Challenge() && !trial.delayMeasured)
    {
        if (state.elapsed < 400)
            return true;
        trial.delayMeasured = true;
        Event(p, state, trial, "a3_delayed_recheck", state.elapsed);
    }
    return trial.tryRoot ? OpenSplit(p, ai, member, state, trial) : ObserveSplit(p, member, state, trial, elapsed);
}
}
