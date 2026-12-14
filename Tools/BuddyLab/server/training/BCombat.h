#pragma once
#include "BPressure.h"
#include "BExit.h"

namespace BCombat
{
// A travelling druid can outrun melee and still be hit by a caster.
// Release once for a ready, stocked potion. Protect owns the actual use.
inline void Rescue(Player* p, PlayerbotAI* ai, Member& member, MassPractice const& state)
{
    auto& a = Local<BattleMode::Assignment>(member);
    auto& fight = Local<Encounter>(member);
    if (!(a.arm & 2u) || a.serial != state.serial || a.releasedForItem || !state.fieldWithdrawal
        || p->GetShapeshiftForm() != FORM_TRAVEL || p->GetHealthPct() > 53.f
        || p->IsNonMeleeSpellCast(false) || p->HasUnitState(UNIT_STATE_LOST_CONTROL)
        || fight.potion || p->GetLastPotionId()) return;
    auto* supply = EliteSupplies::Choose(p, EliteSupplies::Kind::Potion);
    if (!supply || !p->GetItemCount(supply->item)) return;
    auto* spell = sSpellMgr->GetSpellInfo(supply->spell);
    if (!spell || !p->GetSpellHistory()->IsReady(spell, supply->item)) return;
    bool ranged = false;
    unsigned inReach = 0;
    for (auto* enemy : p->getAttackers())
    {
        ranged |= Druid::HostileCast(p, enemy) || (enemy->ToCreature() && FieldDruid::RangedThreat(enemy->ToCreature()));
        if (a.search && enemy->IsAlive() && enemy->GetVictim() == p && enemy->IsWithinMeleeRange(p)) ++inReach;
    }
    bool melee = B5::RescueMelee(a.search, p->GetHealthPct(), fight.incoming, inReach);
    if (!melee && (!ranged || p->GetHealthPct() - 2.f * fight.incoming > 42.f)) return;
    if (melee && !ranged)
        Record(p, "b5_melee_rescue", state.serial, inReach, state.elapsed,
               p->GetGUID().GetCounter(), p->GetHealth(), nullptr, "b5");
    a.releasedForItem = true;
    Record(p, "b2_travel_potion", state.serial, supply->item, state.elapsed,
           p->GetGUID().GetCounter(), p->GetHealth(), nullptr, "b");
    ai->RemoveShapeshift();
    if (p->GetShapeshiftForm() == FORM_NONE) fight.retry = 0;
}

inline bool Extra(Player* p, Member& member, MassPractice const& state, Unit* enemy)
{
    if (!BattleMode::Enabled() || !enemy->ToCreature()) return false;
    if (Local<BattleMode::Assignment>(member).extras.insert(enemy->GetGUID().GetRawValue()).second)
        Record(p, "b_extra", state.serial, enemy->GetEntry(), state.elapsed, enemy->GetGUID().GetCounter(),
               uint32(p->getAttackers().size()), nullptr, "b");
    return true;
}

// During the GCD a cast may be temporarily unavailable. A checked range,
// reserve and legal form transition still provide a real next action.
inline bool RangedOption(Player* p, Creature* enemy)
{
    auto* spell = Druid::Learned(p, 5176);
    return spell && DefensibleTarget(p, enemy) && !enemy->IsImmunedToSpell(spell)
        && p->GetSpellHistory()->IsReady(spell)
        && p->GetPower(POWER_MANA) >= FieldDruid::Mana(p, spell) + FieldDruid::Reserve(p, false)
        && p->IsWithinDistInMap(enemy, p->GetSpellMaxRangeForTarget(enemy, spell));
}

inline BPressure::Action Assess(Player* p, Member& member, MassPractice const& state, Creature* focus)
{
    auto const& a = Local<BattleMode::Assignment>(member);
    auto const& fight = Local<Encounter>(member);
    if (state.fieldRetreat || Local<Trail>(member).retreating || !focus ||
        (!GuardedFight::CanEngage(p, focus) && !RangedOption(p, focus)) || p->HasUnitState(UNIT_STATE_LOST_CONTROL)
        || p->IsFalling() || p->IsInWater() || p->GetTransport())
        return BPressure::Withdraw;
    bool reserve = false;
    if (auto const* spell = Druid::Learned(p, FieldDruid::Rejuvenation))
        reserve = p->GetSpellHistory()->IsReady(spell) && FieldDruid::Mana(p, spell)
            + FieldDruid::ReturnCost(p) <= p->GetPower(POWER_MANA);
    BPressure::Facts f{p->GetHealthPct(), fight.incoming, 999.f, 0, state.elapsed,
                       a.variant, false, reserve, false, false};
    if (fight.victim == focus->GetGUID() && fight.outgoing > 0)
        f.seconds = focus->GetHealth() / fight.outgoing;
    for (auto* unit : p->getAttackers())
    {
        auto* npc = unit->ToCreature();
        if (!npc || !state.Includes(unit->GetGUID())) { f.extra = true; break; }
        auto* cast = Druid::HostileCast(p, npc);
        if (cast)
        {
            // Charge the unreduced spell before declaring a finish safe.
            // A pending interrupt cannot be counted as a success.
            float danger = FieldDruid::Danger(npc, *cast);
            if (danger >= 1000.f) return BPressure::Withdraw;
            f.hp -= std::max(5.f, 100.f * danger / std::max(1u, p->GetMaxHealth()));
        }
        auto const& h = Local<BPosition::Hold>(member);
        bool asleep = h.serial == state.serial && h.protectedId == npc->GetGUID()
            && h.remaining >= 2500 && npc->HasAura(h.spell, p->GetGUID())
            && npc->HasBreakableByDamageCrowdControlAura() && !npc->HasAuraType(SPELL_AURA_MOD_ROOT);
        if (npc != focus && !cast && (asleep || FieldDruid::StunWindow(p, npc) >= 2500
            || (FieldDruid::RootWindow(p, npc) >= 2500 && !FieldDruid::RangedThreat(npc))))
        {
            f.isolated = true;
            continue;
        }
        ++f.threats;
        f.heavy |= npc->isElite() || npc->GetLevel() > p->GetLevel() + 1;
    }
    return BPressure::Choose(f);
}

// The stock playerbot may select an area spell. While protecting an aura,
// consume the tick and explicitly dispatch only checked single-target actions.
inline bool FocusAction(Player* p, PlayerbotAI* ai, Member& member, Creature* enemy, bool protect)
{
    if (!enemy || !BPosition::Allowed(p, member, enemy, 0)) return protect;
    if (BeginDefenseAttack(p, ai, enemy)) return true;
    auto& tactics = Local<Druid::Tactics>(member);
    if (!Druid::CanAct(p, tactics)) return protect;
    if (protect && p->GetHealthPct() < 68.f && (Druid::Defend(p, ai, tactics, false)
        || Druid::Control(p, ai, tactics, enemy))) return true;
    auto form = p->GetShapeshiftForm();
    uint32 first = form == FORM_CAT ? FieldOffense::Claw : Druid::InBear(p) ? FieldOffense::FaerieFire
        : FieldOffense::Moonfire;
    auto const* spell = Druid::Learned(p, first);
    if (spell && BPosition::Allowed(p, member, enemy, spell->Id) && FieldOffense::Try(p, ai, enemy, first))
        return true;
    if (protect && RangedOption(p, enemy) && p->GetHealthPct() >= 65 && !p->isMoving())
    {
        auto* wrath = Druid::Learned(p, 5176);
        auto const& hold = Local<BPosition::Hold>(member);
        if (hold.remaining <= uint32(std::max(0, int32(wrath->CalcCastTime(p)))) + 800u) return true;
        if (form != FORM_NONE)
        {
            if (!p->IsWithinMeleeRange(enemy)) ai->RemoveShapeshift();
            return true;
        }
        if (BPosition::Allowed(p, member, enemy, wrath->Id)) FieldOffense::Try(p, ai, enemy, 5176);
    }
    return protect;
}

// A value means this tick was decided here, including delegation to normal
// single combat. An empty result keeps the usual retreat and recovery lane.
inline std::optional<bool> Tick(Player* p, PlayerbotAI* ai, Member& member, MassPractice const& state, uint32 elapsed)
{
    auto& a = Local<BattleMode::Assignment>(member);
    if (!(a.arm & 1u) || a.serial != state.serial) return {};
    bool held = BPosition::Holding(p, member);
    auto* enemy = BPosition::Focus(p, member, state);
    auto& fight = Local<Encounter>(member);
    if (!held && (!a.variant || !fight.Losing(p))) return {};
    auto choice = Assess(p, member, state, enemy);
    if (a.decision != choice)
    {
        a.decision = choice;
        Record(p, "b3_choice", state.serial, choice, state.elapsed,
               enemy ? enemy->GetGUID().GetCounter() : MassGuid(state), a.variant, nullptr, "b");
    }
    if (choice == BPressure::Withdraw && (fight.Losing(p) || !held || state.fieldRetreat
        || Local<Trail>(member).retreating)) return {};
    Local<Trail>(member).Update(p, elapsed);
    DruidTacticsUpdate(p, ai, member, elapsed, true);
    if (!held && choice != BPressure::Finish && DruidCombat(p, ai, fight.incoming)) return true;
    return FocusAction(p, ai, member, enemy, held);
}
}
