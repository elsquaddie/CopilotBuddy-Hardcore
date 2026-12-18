#pragma once

#ifndef BUDDY_CAMPAIGN
#include "BHealingPolicy.h"
#endif

// Included by Training.h inside BuddyHardcore after the medicine helpers.
namespace FieldDruid
{
constexpr uint32 Rejuvenation = 774, Regrowth = 8936, Roots = 339;

struct Pending
{
    ObjectGuid target;
    uint32 spell = 0;
    uint32 left = 0;
};

struct Rotation
{
    Pending control;
    Pending heal;
    uint32 healRetry = 0;
#ifndef BUDDY_CAMPAIGN
    BHealing::Charge charge;
    bool procActive = false;
#endif
    bool direct = false;
    uint32 answer = 0;
    uint32 healOpportunity = 0;
    uint32 stepLeft = 0;
    ObjectGuid assessed;
    bool meleeOnly = false;
    bool releasedForPotion = false;
};

inline void Log(Player* p, char const* event, uint32 spell, Unit* target, uint32 before = 0, uint32 after = 0)
{
#ifdef BUDDY_CAMPAIGN
    Record(p, event, spell, before, after);
#else
    Record(p, event, spell, before, after, target ? target->GetGUID().GetCounter() : 0,
           p->GetPower(POWER_MANA), nullptr, "mass_field");
#endif
}

inline bool HardControl(uint32 mechanic)
{
    switch (mechanic)
    {
        case MECHANIC_CHARM:
        case MECHANIC_FEAR:
        case MECHANIC_POLYMORPH:
        case MECHANIC_SILENCE:
        case MECHANIC_SLEEP:
        case MECHANIC_STUN:
            return true;
        default:
            return false;
    }
}

inline float Danger(Unit* enemy, Spell const& cast)
{
    auto const& spell = *cast.GetSpellInfo();
    float damage = enemy->ToCreature() ? SpellOpeningDamage(enemy->ToCreature(), spell) : 0.f;
    if (HardControl(spell.Mechanic) || std::any_of(spell.GetEffects().begin(), spell.GetEffects().end(),
        [](auto const& effect) { return HardControl(effect.Mechanic); }))
        return damage + 1000.f;
    return damage;
}

inline Unit* SelectCaster(Player* p)
{
    Unit* chosen = nullptr;
    float worst = 0;
    for (auto* enemy : p->getAttackers())
    {
        auto* cast = Druid::HostileCast(p, enemy);
        if (!cast || !p->IsWithinDistInMap(enemy, 26.f) || !p->IsWithinLOSInMap(enemy))
            continue;
        float risk = Danger(enemy, *cast);
        if (risk > worst)
        {
            chosen = enemy;
            worst = risk;
        }
    }
    return chosen;
}

inline bool StompSafe(Player* p, Unit* intended)
{
    if (!Druid::Ready(p, Druid::Learned(p, Druid::WarStomp))
        || p->GetExactDist(intended->GetPosition()) > 7.5f || !p->IsWithinLOSInMap(intended))
        return false;
    for (auto* enemy : p->getAttackers())
        if (enemy != intended && enemy->HasBreakableByDamageCrowdControlAura()
            && p->GetExactDist(enemy->GetPosition()) < 8.f)
            return false;
    return Watch(p, 10.f).empty();
}

inline bool Interrupt(Player* p, PlayerbotAI* ai, Unit* caster, Spell& cast, Druid::Tactics& tactics,
                      Druid::CasterAttempt& trial, float incoming)
{
    using Druid::CasterResponse;
    auto answer = [&](uint32 first, CasterResponse kind) {
        auto const* spell = Druid::Learned(p, first);
        return spell && !caster->IsImmunedToSpell(spell) && Druid::AnswerCast(p, ai, caster, cast, tactics, trial, first, kind);
    };
    if (caster->HasAuraType(SPELL_AURA_MOD_STUN) || caster->HasBreakableByDamageCrowdControlAura())
        return false;
    if (p->IsWithinMeleeRange(caster))
    {
        if (Druid::InBear(p) && answer(Druid::Bash, CasterResponse::Stun))
            return true;
        if (p->GetShapeshiftForm() == FORM_CAT && p->GetComboPoints(caster) >= 2 && answer(Druid::Maim, CasterResponse::Stun))
            return true;
    }
    auto const* info = cast.GetSpellInfo();
    if (Druid::InBear(p) && p->GetHealthPct() >= 72.f && incoming < 4.f && p->getAttackers().size() == 1
        && info->PreventionType == SPELL_PREVENTION_TYPE_SILENCE
        && (info->InterruptFlags & SPELL_INTERRUPT_FLAG_INTERRUPT
            || (info->IsChanneled() && info->ChannelInterruptFlags & CHANNEL_INTERRUPT_FLAG_INTERRUPT))
        && answer(Druid::BearCharge, CasterResponse::Interrupt))
        return true;
    return StompSafe(p, caster) && Druid::StompCaster(p, ai, caster, cast, tactics, trial, incoming);
}

inline void ObserveAnswer(Player* p, Rotation& state, Druid::CasterAttempt const& trial)
{
    if (!state.answer || state.answer != trial.response)
        return;
    auto* enemy = ObjectAccessor::GetUnit(*p, trial.enemy);
    auto* confirmed = Druid::ConfirmCasterResponse(p, enemy, trial);
    if (!confirmed)
        return;
    if (trial.canceled)
        Log(p, "field_rotation_interrupt_confirmed", trial.response, enemy, trial.responseTo);
    if (trial.kind == Druid::CasterResponse::Stun)
    {
        Log(p, "field_rotation_control_confirmed", trial.response, enemy, trial.responseTo);
        state.healOpportunity = 4000;
    }
    state.answer = 0;
}

inline bool ObserveAura(Player* p, Pending& pending, uint32 elapsed, char const* success, char const* timeout)
{
    if (!pending.spell)
        return false;
    auto* target = pending.target == p->GetGUID() ? p : ObjectAccessor::GetUnit(*p, pending.target);
    auto const* aura = target ? target->GetAura(pending.spell, p->GetGUID()) : nullptr;
    if (aura)
    {
        Log(p, success, pending.spell, target, uint32(std::max(0, aura->GetDuration())));
        pending = {};
        return true;
    }
    pending.left -= std::min(pending.left, elapsed);
    if (!pending.left)
    {
        Log(p, timeout, pending.spell, target);
        pending = {};
    }
    return false;
}

inline uint32 StunWindow(Player* p, Unit* enemy)
{
    if (!enemy->HasAuraType(SPELL_AURA_MOD_STUN))
        return 0;
    uint32 longest = 0;
    for (auto const& [_, application] : enemy->GetAppliedAuras())
    {
        auto const* aura = application->GetBase();
        if (aura->GetCasterGUID() == p->GetGUID() && aura->GetSpellInfo()->HasAura(SPELL_AURA_MOD_STUN))
            longest = std::max(longest, uint32(std::max(0, aura->GetDuration())));
    }
    return longest;
}

inline bool RangedThreat(Creature* enemy)
{
    auto dangerous = [enemy](uint32 id) {
        auto const* spell = sSpellMgr->GetSpellInfo(id);
        return spell && !spell->IsPositive() && spell->GetMaxRange(false, enemy) > 8.f;
    };
    if (std::any_of(std::begin(enemy->m_spells), std::end(enemy->m_spells), dangerous))
        return true;
    auto script = PracticeCombatScript(enemy);
    return std::any_of(script.begin(), script.end(), [&](auto const& row) {
        return IsOpeningCast(row) && dangerous(row.action.cast.spell);
    });
}

inline bool KnownMelee(Rotation& state, Unit* enemy)
{
    if (!enemy || !enemy->ToCreature())
        return false;
    if (state.assessed != enemy->GetGUID())
    {
        state.assessed = enemy->GetGUID();
        state.meleeOnly = !RangedThreat(enemy->ToCreature());
    }
    return state.meleeOnly;
}

inline uint32 RootWindow(Player* p, Unit* enemy)
{
    auto const* root = Druid::Learned(p, Roots);
    auto const* aura = root ? enemy->GetAura(root->Id, p->GetGUID()) : nullptr;
    return aura && enemy->HasAuraType(SPELL_AURA_MOD_ROOT) && !enemy->IsWithinMeleeRange(p)
        ? uint32(std::max(0, aura->GetDuration())) : 0;
}

inline uint32 ApproachWindow(Player* p, Unit* enemy, float distance)
{
    float gap = std::max(0.f, distance - enemy->GetMeleeRange(p) - 1.5f);
    return uint32(1000.f * gap / std::max(7.f, 1.25f * enemy->GetSpeed(MOVE_RUN)));
}

inline uint32 ProtectedTime(Player* p, Rotation& state)
{
    uint32 window = 10000;
    for (auto* enemy : p->getAttackers())
    {
        auto hold = StunWindow(p, enemy);
        if (p->getAttackers().size() == 1 && KnownMelee(state, enemy) && !enemy->IsNonMeleeSpellCast(false))
            hold = std::max(hold, RootWindow(p, enemy)) + ApproachWindow(p, enemy, p->GetExactDist(enemy->GetPosition()));
        window = std::min(window, hold);
    }
    return window;
}

inline bool OwnHealAura(Player* p, uint32 first)
{
    auto const* spell = Druid::Learned(p, first);
    return spell && p->HasAura(spell->Id, p->GetGUID());
}

inline bool PendingPotion(Encounter const& encounter)
{
    return encounter.cureFrom && encounter.retry;
}

inline bool TryRoots(Player* p, PlayerbotAI* ai, Druid::Tactics& tactics, Rotation& state, uint32 protection)
{
    if (p->getAttackers().size() != 1 || p->GetHealthPct() < 68.f || p->GetHealthPct() > 84.f
        || p->isMoving() || state.control.spell || state.heal.spell)
        return false;
    auto* enemy = *p->getAttackers().begin();
    auto const* root = Druid::Learned(p, Roots);
    if (!KnownMelee(state, enemy) || enemy->IsNonMeleeSpellCast(false) || enemy->HasAuraType(SPELL_AURA_MOD_ROOT)
        || !p->IsWithinDistInMap(enemy, 27.f) || !p->IsWithinLOSInMap(enemy) || !Druid::Ready(p, root)
        || enemy->IsImmunedToSpell(root))
        return false;
    auto const* heal = Druid::Learned(p, Regrowth);
    uint32 castTime = std::max(0, int32(root->CalcCastTime(p)));
    int32 cost = root->CalcPowerCost(p, root->GetSchoolMask())
        + (heal ? heal->CalcPowerCost(p, heal->GetSchoolMask()) : 0);
    if (protection < castTime + 350 || int32(p->GetPower(POWER_MANA)) < cost)
        return false;
    auto form = p->GetShapeshiftForm();
    if (form != FORM_NONE && form != FORM_TREE)
        ai->RemoveShapeshift();
    if (!Druid::Cast(p, ai, tactics, Roots, enemy))
        return false;
    state.control = {enemy->GetGUID(), root->Id, castTime + 1100};
    Log(p, "field_rotation_control_request", root->Id, enemy, p->GetHealth(), castTime);
    return true;
}

inline bool NeedsInstantPotion(Player* p, Member& member, Encounter const& encounter, uint32 protection)
{
    auto* cast = p->GetCurrentSpell(CURRENT_GENERIC_SPELL);
    if (!cast || cast->m_targets.GetUnitTargetGUID() != p->GetGUID()
        || cast->getState() != SPELL_STATE_PREPARING || cast->GetCastTimeRemaining() <= 450
        || !cast->GetSpellInfo()->HasEffect(SPELL_EFFECT_HEAL))
        return false;
    auto left = uint32(cast->GetCastTimeRemaining());
    if (protection >= left + 400 || p->GetHealthPct() > 53.f || encounter.retry
        || encounter.potion || encounter.cureFrom || p->GetLastPotionId())
        return false;
    // Never cancel a viable heal merely because the actor takes damage.
    // Require danger before completion AND a ready, owned, faster alternative.
    if (p->GetHealthPct() - encounter.incoming * (.75f + left / 1000.f) > 22.f)
        return false;
#ifdef BUDDY_CAMPAIGN
    // The campaign uses the real inventory via Protect. Never cancel a heal
    // based on the consumable guaranteed only in a paired trial.
    return false;
#else
    auto itemId = Local<FieldMedicine::State>(member).potion;
    auto* item = itemId ? p->GetItemByEntry(itemId) : nullptr;
    if (!item || p->CanUseItem(item) != EQUIP_ERR_OK)
        return false;
    auto* info = sSpellMgr->GetSpellInfo(item->GetTemplate()->Spells[0].SpellId);
    return info && p->GetSpellHistory()->IsReady(info, itemId)
        && !p->GetSpellHistory()->HasGlobalCooldown(info);
#endif
}

inline bool WaitForCastGap(Player* p, SpellInfo const* spell, uint32 window, uint32 margin)
{
    if (!spell || !p->GetSpellHistory()->IsReady(spell)
        || int32(p->GetPower(POWER_MANA)) < spell->CalcPowerCost(p, spell->GetSchoolMask()))
        return false;
    uint32 gcd = p->GetSpellHistory()->GetRemainingGlobalCooldown(spell);
    return gcd && gcd <= 650 && window >= gcd + spell->CalcCastTime(p) + margin;
}

inline bool ReserveInterrupt(Player* p, Unit* enemy, Spell& cast)
{
    auto form = p->GetShapeshiftForm();
    uint32 spell = 0;
    if (Druid::InBear(p) && p->IsWithinMeleeRange(enemy))
        spell = Druid::Bash;
    else if (form == FORM_CAT && p->IsWithinMeleeRange(enemy) && p->GetComboPoints(enemy) >= 2)
        spell = Druid::Maim;
    else if ((form == FORM_NONE || (form == FORM_CAT && p->GetHealthPct() >= 78.f))
        && p->GetExactDist(enemy->GetPosition()) <= 7.5f && p->IsWithinLOSInMap(enemy))
        spell = Druid::WarStomp;
    auto const* info = spell ? Druid::Learned(p, spell) : nullptr;
    return info && !enemy->IsImmunedToSpell(info)
        && WaitForCastGap(p, info, uint32(cast.GetCastTimeRemaining()), 250);
}

inline bool OpenHealDistance(Player* p, Rotation& state, Member& member)
{
    if (state.stepLeft || !state.healOpportunity || p->getAttackers().size() != 1 || p->isMoving()
        || p->GetHealthPct() < 67.f || p->GetHealthPct() > 83.f)
        return false;
    auto* enemy = *p->getAttackers().begin();
    auto const* spell = Druid::Learned(p, Roots);
    auto const* heal = Druid::Learned(p, Regrowth);
    uint32 stun = StunWindow(p, enemy);
    if (!spell || !heal || stun < 850 || !KnownMelee(state, enemy) || enemy->IsImmunedToSpell(spell))
        return false;
    auto start = LocationOf(p);
    auto away = start - LocationOf(enemy);
    float direct = std::hypot(away.x, away.y);
    if (direct < .2f)
        return false;
    auto nearby = Watch(p, 50.f);
    Route best;
    float heading = std::atan2(away.y, away.x);
    for (float offset : {0.f, -.45f, .45f})
    {
        float x = start.x + 9.f * std::cos(heading + offset);
        float y = start.y + 9.f * std::sin(heading + offset);
        float z = p->GetMap()->GetHeight(x, y, start.z + 4.f, true, 8.f);
        if (std::isfinite(z) && std::abs(z - start.z) <= 3.f)
            Consider(p, nearby, best, Position(x, y, z), false, -4.f * std::abs(offset));
    }
    if (!best.usable)
        return false;
    float pathLength = 0;
    for (size_t i = 1; i < best.points.size(); ++i)
        pathLength += (best.points[i] - best.points[i-1]).length();
    uint32 travel = uint32(1000.f * pathLength / std::max(1.f, p->GetSpeed(MOVE_RUN)));
    uint32 ready = std::max(travel, p->GetSpellHistory()->GetRemainingGlobalCooldown(spell));
    uint32 gain = stun + ApproachWindow(p, enemy, best.end.GetExactDist(enemy->GetPosition()));
    if (gain < ready + spell->CalcCastTime(p) + 400)
        return false;
    state.stepLeft = travel + 300;
    Local<Trail>(member).moving = state.stepLeft;
    p->GetMotionMaster()->MoveSplinePath(&best.points);
    Log(p, "field_rotation_heal_step", spell->Id, enemy, travel, gain - ready);
    return true;
}

#ifndef BUDDY_CAMPAIGN
#include "BHealing.h"
#endif

inline bool StartHeal(Player* p, PlayerbotAI* ai, Druid::Tactics& tactics, Rotation& state, uint32 first, uint32 protection)
{
    auto const* spell = Druid::Learned(p, first);
    if (!Druid::Ready(p, spell) || p->HasAura(spell->Id, p->GetGUID()))
        return false;
    auto form = p->GetShapeshiftForm();
    bool release = form != FORM_NONE && form != FORM_TREE;
    auto castTime = uint32(std::max(0, int32(spell->CalcCastTime(p))));
    uint32 margin = castTime ? 550 : 250;
    if ((castTime || release) && (protection < castTime + margin || p->isMoving()))
        return false;
    if (release)
    {
        ai->RemoveShapeshift();
        if (p->GetShapeshiftForm() != FORM_NONE)
            return false;
    }
    if (!Druid::Cast(p, ai, tactics, first, p))
        return false;
    state.heal = {p->GetGUID(), spell->Id, castTime + 1400};
    Log(p, "field_rotation_heal_request", spell->Id, p, p->GetHealth(), castTime);
    return true;
}

inline bool PrepareHeal(Player* p, PlayerbotAI* ai, Druid::Tactics& tactics, Rotation& state, float incoming)
{
    if (state.healOpportunity || state.control.spell || p->getAttackers().size() != 1 || p->GetHealthPct() < 58.f
        || p->GetHealthPct() > 78.f || incoming >= 3.5f)
        return false;
    auto* enemy = *p->getAttackers().begin();
    if (!enemy->IsAlive() || !p->IsValidAttackTarget(enemy) || enemy->HasBreakableByDamageCrowdControlAura()
        || enemy->HasAuraType(SPELL_AURA_MOD_STUN) || !p->IsWithinLOSInMap(enemy))
        return false;
    auto form = p->GetShapeshiftForm();
    uint32 first = Druid::InBear(p) && p->IsWithinMeleeRange(enemy) ? Druid::Bash
        : form == FORM_CAT && p->IsWithinMeleeRange(enemy) && p->GetComboPoints(enemy) >= 2 ? Druid::Maim
        : form == FORM_NONE && !p->isMoving() && StompSafe(p, enemy) ? Druid::WarStomp : 0;
    auto const* spell = first ? Druid::Learned(p, first) : nullptr;
    if (!Druid::Ready(p, spell) || enemy->IsImmunedToSpell(spell))
        return false;
    auto* target = first == Druid::WarStomp ? p : enemy;
    if (!Druid::Cast(p, ai, tactics, first, target, enemy))
        return false;
    state.control = {enemy->GetGUID(), spell->Id, uint32(spell->CalcCastTime(p)) + 1300};
    Log(p, "field_rotation_control_request", spell->Id, enemy, p->GetHealth());
    return true;
}
}

inline void ResetFieldRotation(Member& member)
{
    Local<FieldDruid::Rotation>(member) = {};
}

inline bool FieldRotation(Player* p, PlayerbotAI* ai, Member& member, uint32 elapsed)
{
    if (p->getClass() != CLASS_DRUID)
        return false;
    using namespace FieldDruid;
    auto& state = Local<Rotation>(member);
    state.healRetry -= std::min(state.healRetry, elapsed);
#ifdef BUDDY_CAMPAIGN
    constexpr bool adaptive = false;
#else
    bool adaptive = BattleMode::Healing(member);
#endif
    auto& encounter = Local<Encounter>(member);
    auto& tactics = Local<Druid::Tactics>(member);
    auto& trial = Local<Druid::CasterAttempt>(member);
    state.healOpportunity -= std::min(elapsed, state.healOpportunity);
    state.stepLeft -= std::min(elapsed, state.stepLeft);
    ObserveAnswer(p, state, trial);
    if (ObserveAura(p, state.control, elapsed, "field_rotation_control_confirmed", "field_rotation_control_unconfirmed"))
        state.healOpportunity = 4000;
    ObserveAura(p, state.heal, elapsed, "field_rotation_heal_confirmed", "field_rotation_heal_unconfirmed");
#ifndef BUDDY_CAMPAIGN
    if (adaptive && !state.heal.spell) state.charge = {};
    if (BattleMode::Enabled())
    {
        bool active = p->HasAura(69369);
        if (active && !state.procActive) Log(p, "b2_proc_active", 69369, p, p->GetHealth(), p->GetComboPoints());
        state.procActive = active;
    }
#endif
    auto* caster = trial.response ? ObjectAccessor::GetUnit(*p, trial.enemy) : SelectCaster(p);
    DruidCasterObserve(p, caster, elapsed);
    if (!trial.response)
        state.answer = 0;
    auto const& trail = Local<Trail>(member);
    if (p->getAttackers().empty())
        return false;
    // A failed route is not an active escape. Defend during backoff, then
    // give the existing route planner its next attempt without chasing a mob.
    if (trail.retreating && (!trail.escapeFailures || !trail.retry || p->isMoving() || p->IsFalling()))
    {
#ifndef BUDDY_CAMPAIGN
        // Never cancel motion or leave a protected form for a travelling heal.
        if (adaptive && p->isMoving() && !p->IsFalling() && p->GetHealthPct() <= 72.f &&
            (p->GetShapeshiftForm() == FORM_NONE || p->GetShapeshiftForm() == FORM_TREE) &&
            !state.control.spell && !PendingPotion(encounter) && Druid::CanAct(p, tactics))
            return AdaptiveHeal(p, ai, state, encounter.incoming, 0);
#endif
        return false;
    }
    if (PrepareCombatForm(p, ai))
        return true;
    if (PendingPotion(encounter))
        return true;
    uint32 protection = ProtectedTime(p, state);
    if (auto* stock = p->GetCurrentSpell(CURRENT_GENERIC_SPELL); stock && stock->GetSpellInfo()->Id != state.heal.spell
        && !state.releasedForPotion && NeedsInstantPotion(p, member, encounter, protection))
    {
        state.releasedForPotion = true;
        Log(p, "field_rotation_heal_aborted", stock->GetSpellInfo()->Id, p, uint32(stock->GetCastTimeRemaining()), protection);
        p->InterruptSpell(CURRENT_GENERIC_SPELL);
        return true;
    }
    if (!adaptive && p->GetHealthPct() < 44.f)
        return false;
    if (state.heal.spell || state.control.spell || trial.response)
        if (auto* own = p->GetCurrentSpell(CURRENT_GENERIC_SPELL))
            if (own->getState() == SPELL_STATE_PREPARING
                && (own->GetSpellInfo()->Id == state.heal.spell || own->GetSpellInfo()->Id == state.control.spell
                    || own->GetSpellInfo()->Id == trial.response))
                return true;
    if (!Druid::CanAct(p, tactics))
        return false;
    if (auto* cast = Druid::HostileCast(p, caster); cast && !trial.response && cast == trial.observed
        && Interrupt(p, ai, caster, *cast, tactics, trial, encounter.incoming))
    {
        state.answer = trial.response;
        Log(p, "field_rotation_answer_request", trial.response, caster, trial.responseTo);
        return true;
    }
    if (state.stepLeft && p->isMoving())
    {
        float heading = 0;
        if (!ThreatAhead(p, true, heading))
            return true;
        state.stepLeft = 0;
        Halt(p);
        return true;
    }
    bool severe = p->GetHealthPct() < 57.f && 5.f * encounter.incoming >= p->GetHealthPct() - 34.f;
#ifdef BUDDY_CAMPAIGN
    bool recentlyHerbal = p->GetAuraOfRankedSpell(55428, p->GetGUID()) != nullptr;
#else
    bool recentlyHerbal = FieldMedicine::RecentHerbalHeal(p, member);
#endif
    bool hot = OwnHealAura(p, Rejuvenation) || OwnHealAura(p, Regrowth);
    auto* hostile = Druid::HostileCast(p, caster);
    if (hostile && !trial.response && p->GetHealthPct() > 62.f && ReserveInterrupt(p, caster, *hostile))
        return true;
#ifndef BUDDY_CAMPAIGN
    if (adaptive)
    {
        if (state.heal.spell || state.control.spell) return false;
        if ((!recentlyHerbal || severe) && AdaptiveHeal(p, ai, state, encounter.incoming, protection))
            return true;
        if (p->GetHealthPct() >= 64.f && p->GetHealthPct() <= 77.f && !hot &&
            (TryRoots(p, ai, tactics, state, protection) || (!trail.retreating && OpenHealDistance(p, state, member))))
            return true;
        return !hot && (!recentlyHerbal || severe) && PrepareHeal(p, ai, tactics, state, encounter.incoming);
    }
#endif
    if (!state.heal.spell && (!recentlyHerbal || severe) && p->GetHealthPct() <= (state.healOpportunity ? 86.f : 79.f))
    {
        auto const* regrowth = Druid::Learned(p, Regrowth);
        bool needsDirectHeal = !hot || (p->GetHealthPct() <= 67.f && encounter.incoming >= 2.2f);
        if (p->GetHealthPct() <= 77.f && needsDirectHeal
            && (StartHeal(p, ai, tactics, state, Regrowth, protection)
                || (state.healOpportunity && WaitForCastGap(p, regrowth, protection, 550))))
            return true;
        if (needsDirectHeal && p->GetHealthPct() >= 64.f && (TryRoots(p, ai, tactics, state, protection)
            || (!trail.retreating && OpenHealDistance(p, state, member))))
            return true;
        if (!hot && (StartHeal(p, ai, tactics, state, Rejuvenation, protection)
            || (state.healOpportunity && WaitForCastGap(p, Druid::Learned(p, Rejuvenation), protection, 250))))
            return true;
    }
    return !hot && (!recentlyHerbal || severe) && PrepareHeal(p, ai, tactics, state, encounter.incoming);
}
