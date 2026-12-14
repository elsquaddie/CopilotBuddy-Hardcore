#pragma once
#include "AiObjectContext.h"
#include "AttackAction.h"
#include "Defense.h"
#include "DruidTactics.h"
#include "ObjectAccessor.h"
#include "Retreat.h"
#include "Spell.h"
#include "SpellAuras.h"
#include <iterator>

namespace BuddyHardcore
{
enum class ControlStep { NormalDefense, HoldTick, FightPrimary };

namespace RootTrial
{
constexpr uint32 EntanglingRoots = 339;

struct Trial
{
    ObjectGuid primary;
    ObjectGuid secondary;
    uint32 primaryEntry = 0;
    uint32 spell = 0;
    uint32 window = 0;
    uint32 auraRemaining = 0;
    uint32 recasts = 0;
    uint32 closeout = 0;
    uint32 refreshFrom = 0;
    uint32 hotWait = 0;
    bool attempted = false;
    bool confirmed = false;
    bool restoreAoe = false;
    bool auraEnded = false;
    bool primedHeal = false;
};

struct Opportunity
{
    Unit* primary = nullptr;
    Unit* secondary = nullptr;
    SpellInfo const* spell = nullptr;
};

inline bool ActiveEnemy(Player* p, Unit* target)
{
    return target && target->IsCreature() && target->IsAlive() && p->getAttackers().contains(target)
        && p->IsValidAttackTarget(target) && p->IsWithinLOSInMap(target);
}

inline bool Attacking(Player* p, Unit* target)
{
    return ActiveEnemy(p, target) && !target->HasBreakableByDamageCrowdControlAura();
}

inline bool SafeToTry(Player* p, Member const& member)
{
    return p->getClass() == CLASS_DRUID && p->getAttackers().size() == 2 && p->GetHealthPct() >= 75.f
        && Local<Encounter>(member).incoming < 3.f && !Local<Trail>(member).retreating
        && !Local<Trial>(member).attempted && !p->isMoving() && !p->IsNonMeleeSpellCast(false)
        && !p->HasUnitState(UNIT_STATE_LOST_CONTROL) && !p->IsInWater() && !p->IsInFlight();
}

inline Unit* PrimaryTarget(Player* p, PlayerbotAI* ai)
{
    auto* primary = p->GetVictim();
    if (Attacking(p, primary))
        return primary;
    primary = ai->GetAiObjectContext()->GetValue<Unit*>("current target")->Get();
    if (Attacking(p, primary))
        return primary;
    primary = *p->getAttackers().begin();
    auto* other = *std::next(p->getAttackers().begin());
    primary = p->GetDistance(primary) <= p->GetDistance(other) ? primary : other;
    return Attacking(p, primary) ? primary : nullptr;
}

inline bool CanRootAdd(Player* p, Unit* primary, Unit* add, SpellInfo const* spell, bool refresh = false)
{
    return add != primary && ActiveEnemy(p, add) && !add->IsNonMeleeSpellCast(false)
        && (!add->HasBreakableByDamageCrowdControlAura() || (refresh && add->HasAura(spell->Id, p->GetGUID())))
        && !add->IsImmunedToSpell(spell) && (!add->HasAuraType(SPELL_AURA_MOD_ROOT)
            || (refresh && add->HasAura(spell->Id, p->GetGUID())))
        && !add->HasAuraTypeWithCaster(SPELL_AURA_PERIODIC_DAMAGE, p->GetGUID())
        && !add->HasAuraTypeWithCaster(SPELL_AURA_PERIODIC_DAMAGE_PERCENT, p->GetGUID())
        && p->IsWithinDistInMap(add, spell->GetMaxRange(false, p))
        && !p->IsWithinDistInMap(add, 12.f) && !primary->IsWithinDistInMap(add, 10.f);
}

inline Opportunity FindOpportunity(Player* p, PlayerbotAI* ai, Member const& member)
{
    if (!SafeToTry(p, member))
        return {};
    auto const* spell = Druid::Learned(p, EntanglingRoots);
    auto* primary = PrimaryTarget(p, ai);
    if (!primary || !Druid::Ready(p, spell)
        || p->GetPower(POWER_MANA) < std::max(1u, p->GetMaxPower(POWER_MANA) / 3))
        return {};
    for (auto* add : p->getAttackers())
        if (CanRootAdd(p, primary, add, spell))
            return {primary, add, spell};
    return {};
}

inline void Log(Player* p, Trial const& trial, char const* event, uint32 detail = 0)
{
    Record(p, event, trial.spell, trial.primaryEntry, detail, trial.secondary.GetCounter(), p->getAttackers().size());
}

inline bool CastingRoots(Player* p, Trial const& trial)
{
    auto const* spell = p->GetCurrentSpell(CURRENT_GENERIC_SPELL);
    return spell && spell->GetSpellInfo()->Id == trial.spell;
}

inline void Finish(Player* p, PlayerbotAI* ai, Trial& trial)
{
    if (trial.restoreAoe)
        ai->ChangeStrategy("+aoe", BOT_STATE_COMBAT);
    if (CastingRoots(p, trial))
        p->InterruptSpell(CURRENT_GENERIC_SPELL);
    bool attempted = trial.attempted && (p->IsInCombat() || !p->getAttackers().empty());
    trial = {};
    trial.attempted = attempted;
}

inline ControlStep Begin(Player* p, PlayerbotAI* ai, Trial& trial, Opportunity opportunity)
{
    trial.primary = opportunity.primary->GetGUID();
    trial.secondary = opportunity.secondary->GetGUID();
    trial.primaryEntry = opportunity.primary->GetEntry();
    trial.spell = opportunity.spell->Id;
    trial.window = std::max(0, int32(opportunity.spell->CalcCastTime(p))) + 1200;
    trial.attempted = true;
    trial.confirmed = false;
    trial.auraEnded = false;
    trial.closeout = 0;
    Log(p, trial, "trial_root_request", trial.window - 1200);
    if (p->GetShapeshiftForm() != FORM_NONE && p->GetShapeshiftForm() != FORM_TREE)
        ai->RemoveShapeshift();
    if (!ai->CanCastSpell(trial.spell, opportunity.secondary) || !ai->CastSpell(trial.spell, opportunity.secondary))
    {
        Log(p, trial, "trial_root_failed");
        Finish(p, ai, trial);
        return ControlStep::NormalDefense;
    }
    return ControlStep::HoldTick;
}

class Focus : public AttackAction
{
public:
    explicit Focus(PlayerbotAI* ai) : AttackAction(ai, "training control focus") {}
    bool On(Unit* target) { return Attack(target); }
};

constexpr uint32 Rejuvenation = 774, Moonfire = 8921, Wrath = 5176;
constexpr uint32 Maul = 6807, MangleBear = 33878, Claw = 1082, Rake = 1822, Bite = 22568;

inline bool EqualHeal(Player* p, PlayerbotAI* ai, Druid::Tactics& tactics, bool prepare)
{
    auto const* heal = Druid::Learned(p, Rejuvenation);
    auto const* root = Druid::Learned(p, EntanglingRoots);
    if (!heal || (p->GetShapeshiftForm() != FORM_NONE && p->GetShapeshiftForm() != FORM_TREE)
        || (!prepare && p->GetHealthPct() > 93.f) || !Druid::CanAct(p, tactics))
        return false;
    int32 reserve = p->GetMaxPower(POWER_MANA) / 5;
    if (root)
        reserve += root->CalcPowerCost(p, root->GetSchoolMask());
    if (int32(p->GetPower(POWER_MANA)) < heal->CalcPowerCost(p, heal->GetSchoolMask()) + reserve)
        return false;
    return Druid::Cast(p, ai, tactics, Rejuvenation, p);
}

inline bool EqualDamage(Player* p, PlayerbotAI* ai, Unit* primary, Druid::Tactics& tactics)
{
    if (!Attacking(p, primary) || !Druid::CanAct(p, tactics))
        return false;
    auto form = p->GetShapeshiftForm();
    bool feral = Druid::InBear(p) || form == FORM_CAT;
    if (feral && !p->IsWithinMeleeRange(primary))
        return false;
    if (feral && p->GetVictim() != primary)
        return Focus(ai).On(primary);
    auto hit = [&](uint32 spell) {
        if (!Druid::Cast(p, ai, tactics, spell, primary))
            return false;
        // Damage and queued Maul have no aura to wait for. The cast itself remains guarded by the core.
        tactics.pending = 0;
        return true;
    };
    if (Druid::InBear(p))
    {
        if (primary->IsNonMeleeSpellCast(false) && Druid::Cast(p, ai, tactics, Druid::Bash, primary))
            return true;
        return hit(MangleBear) || (!p->GetCurrentSpell(CURRENT_MELEE_SPELL) && hit(Maul));
    }
    if (form == FORM_CAT)
    {
        if (p->GetComboPoints(primary) >= 3 && primary->GetHealthPct() <= 35.f && hit(Bite))
            return true;
        return (primary->GetHealthPct() > 40.f && hit(Rake)) || hit(Claw);
    }
    return form == FORM_NONE
        && ((primary->GetHealthPct() > 40.f && hit(Moonfire)) || (!p->isMoving() && hit(Wrath)));
}

inline bool SplitAtSafeDistance(Player* p, Unit* primary, Unit* add)
{
    return Attacking(p, primary) && add && add->IsAlive() && p->getAttackers().contains(add)
        && !add->IsWithinMeleeRange(p) && !p->IsWithinDistInMap(add, 7.f)
        && !primary->IsWithinDistInMap(add, 10.f) && !add->IsNonMeleeSpellCast(false);
}

inline bool CloseoutPossible(Player* p, Unit* primary, Unit* add, Encounter const& state)
{
    return p->GetHealthPct() >= 72.f && state.incoming < 3.f && SplitAtSafeDistance(p, primary, add)
        && state.victim == primary->GetGUID() && state.outgoing > 0
        && float(primary->GetHealth()) <= 2.f * state.outgoing;
}

inline Opportunity RepeatOpportunity(Player* p, Unit* primary, Unit* add, Trial const& trial,
                                     Encounter const& state, bool refresh = false)
{
    if (trial.recasts || p->GetHealthPct() < 76.f || state.incoming >= 3.f || p->getAttackers().size() != 2
        || !Attacking(p, primary) || p->isMoving() || p->IsNonMeleeSpellCast(false)
        || p->HasUnitState(UNIT_STATE_LOST_CONTROL) || p->GetPower(POWER_MANA) < p->GetMaxPower(POWER_MANA) / 3)
        return {};
    auto const* spell = Druid::Learned(p, EntanglingRoots);
    return spell && CanRootAdd(p, primary, add, spell, refresh) ? Opportunity{primary, add, spell} : Opportunity{};
}

inline bool RefreshRoot(Player* p, PlayerbotAI* ai, Trial& trial, Unit* primary, Unit* add, Encounter const& state)
{
    auto opportunity = RepeatOpportunity(p, primary, add, trial, state, true);
    if (!opportunity.spell || CloseoutPossible(p, primary, add, state)
        || (Druid::InBear(p) && (p->GetHealthPct() < 85.f || state.incoming >= 2.5f)))
        return false;
    uint32 castTime = std::max(0, int32(opportunity.spell->CalcCastTime(p)));
    if (trial.auraRemaining <= castTime + 120 || trial.auraRemaining > castTime + 1600)
        return false;
    if (!Druid::Ready(p, opportunity.spell))
        return true; // Leave this short window free for the refresh GCD.
    ++trial.recasts;
    if (p->GetShapeshiftForm() != FORM_NONE && p->GetShapeshiftForm() != FORM_TREE)
        ai->RemoveShapeshift();
    Log(p, trial, "trial_root_refresh", trial.auraRemaining);
    Log(p, trial, "trial_root_request", castTime);
    if (!ai->CanCastSpell(trial.spell, add) || !ai->CastSpell(trial.spell, add))
    {
        Log(p, trial, "trial_root_failed");
        return false;
    }
    trial.refreshFrom = trial.auraRemaining;
    trial.window = castTime + 700;
    return true;
}

inline ControlStep RootsLost(Player* p, PlayerbotAI* ai, Trial& trial, Unit* primary, Unit* add,
                             Encounter& state, uint32 elapsed, bool equal)
{
    if (!trial.confirmed && trial.window && Attacking(p, add))
        return ControlStep::HoldTick;
    if (!trial.auraEnded)
    {
        Log(p, trial, !trial.confirmed ? "trial_root_failed"
            : trial.auraRemaining <= elapsed + 250 ? "trial_root_expired" : "trial_root_broken", trial.auraRemaining);
        trial.auraEnded = true;
        if (equal && trial.confirmed && CloseoutPossible(p, primary, add, state))
        {
            trial.closeout = 2000;
            Log(p, trial, "trial_root_closeout", primary->GetHealth());
        }
    }
    if (trial.closeout && CloseoutPossible(p, primary, add, state))
        return ControlStep::FightPrimary;
    if (equal)
    {
        auto opportunity = RepeatOpportunity(p, primary, add, trial, state);
        if (Druid::Ready(p, opportunity.spell))
        {
            ++trial.recasts;
            Log(p, trial, "trial_root_retry");
            return Begin(p, ai, trial, opportunity);
        }
    }
    Finish(p, ai, trial);
    return ControlStep::NormalDefense;
}

inline ControlStep Fight(Player* p, PlayerbotAI* ai, Trial& trial, Unit* primary, Unit* add,
                         Encounter& state, uint32 elapsed, bool equal)
{
    auto const* aura = add ? add->GetAura(trial.spell, p->GetGUID()) : nullptr;
    if (trial.refreshFrom)
    {
        if (aura && aura->GetDuration() > int32(trial.refreshFrom))
        {
            Log(p, trial, "trial_root_confirmed", aura->GetDuration());
            trial.refreshFrom = 0;
        }
        else if (trial.window)
            return ControlStep::HoldTick;
        else
        {
            Log(p, trial, "trial_root_failed");
            trial.refreshFrom = 0;
        }
    }
    if (!aura || !add->HasAuraType(SPELL_AURA_MOD_ROOT))
        return RootsLost(p, ai, trial, primary, add, state, elapsed, equal);
    trial.auraRemaining = std::max(0, aura->GetDuration());
    if (!trial.confirmed)
    {
        trial.confirmed = true;
        trial.window = 12000;
        if (equal)
            trial.hotWait = 250;
        if (ai->HasStrategy("aoe", BOT_STATE_COMBAT))
        {
            trial.restoreAoe = true;
            ai->ChangeStrategy("-aoe", BOT_STATE_COMBAT);
        }
        Log(p, trial, "trial_root_confirmed", trial.auraRemaining);
    }
    if (!primary || !primary->IsAlive())
        Log(p, trial, "trial_root_primary_down", trial.auraRemaining);
    else if (SplitAtSafeDistance(p, primary, add) && (equal || trial.window))
    {
        auto* cast = p->GetCurrentSpell(CURRENT_GENERIC_SPELL);
        if (cast && cast->m_targets.GetUnitTargetGUID() == trial.secondary && !cast->GetSpellInfo()->IsPositive())
            p->InterruptSpell(CURRENT_GENERIC_SPELL);
        auto* current = ai->GetAiObjectContext()->GetValue<Unit*>("current target")->Get();
        if (equal)
        {
            auto& tactics = Local<Druid::Tactics>(*Find(p));
            bool prepare = !trial.primedHeal && p->IsWithinDistInMap(primary, 12.f);
            if (RefreshRoot(p, ai, trial, primary, add, state))
                return ControlStep::HoldTick;
            if (EqualHeal(p, ai, tactics, prepare))
            {
                trial.primedHeal = true;
                return ControlStep::HoldTick;
            }
            if ((prepare && trial.hotWait) || EqualDamage(p, ai, primary, tactics))
                return ControlStep::HoldTick;
        }
        if (current == primary && (!p->GetVictim() || p->GetVictim() == primary))
            return ControlStep::FightPrimary;
        if (Focus(ai).On(primary))
            return ControlStep::HoldTick;
        Log(p, trial, "trial_root_released", trial.auraRemaining);
    }
    else
        Log(p, trial, trial.window ? "trial_root_exposed" : "trial_root_released", trial.auraRemaining);
    Finish(p, ai, trial);
    return ControlStep::NormalDefense;
}
}

inline bool CanStartControlTrial(Player* p, PlayerbotAI* ai, Member const& member)
{
    return RootTrial::FindOpportunity(p, ai, member).spell != nullptr;
}

inline void CancelControlTrial(Player* p, PlayerbotAI* ai, Member& member)
{
    auto& trial = Local<RootTrial::Trial>(member);
    if (trial.spell)
        RootTrial::Finish(p, ai, trial);
}

inline ControlStep ControlTrial(Player* p, PlayerbotAI* ai, Member& member, uint32 elapsed, bool equal = false)
{
    auto& trial = Local<RootTrial::Trial>(member);
    if (!p->IsInCombat() && p->getAttackers().empty() && !trial.spell)
        trial = {};
    if (!trial.spell)
    {
        auto opportunity = RootTrial::FindOpportunity(p, ai, member);
        return opportunity.spell ? RootTrial::Begin(p, ai, trial, opportunity) : ControlStep::NormalDefense;
    }
    auto& state = Local<Encounter>(member);
    auto health = p->GetHealthPct();
    bool pressured = equal && trial.confirmed ? 8.f * state.incoming >= health - 42.f : state.incoming > 5.f;
    bool emergency = health < 60.f || pressured
        || p->getAttackers().size() > 2 || Local<Trail>(member).retreating;
    if (emergency || (!p->IsInCombat() && p->getAttackers().empty()))
    {
        RootTrial::Log(p, trial, "trial_root_released", trial.auraRemaining);
        RootTrial::Finish(p, ai, trial);
        return ControlStep::NormalDefense;
    }
    trial.window -= std::min(trial.window, elapsed);
    trial.closeout -= std::min(trial.closeout, elapsed);
    trial.hotWait -= std::min(trial.hotWait, elapsed);
    return RootTrial::Fight(p, ai, trial, ObjectAccessor::GetUnit(*p, trial.primary),
                            ObjectAccessor::GetUnit(*p, trial.secondary), state, elapsed, equal);
}
}
