#pragma once
#include "Field.h"
#include "Hardcore.h"
#include "MotionMaster.h"
#include "ObjectAccessor.h"
#include "PlayerbotAI.h"
#include "Spell.h"
#include "SpellAuras.h"
#include "SpellHistory.h"
#include "SpellInfo.h"
#include "SpellMgr.h"
#include <algorithm>
#include <array>

namespace BuddyHardcore
{
namespace Druid
{
// Wrath spell-chain roots. Resolve learned ranks through the world spell table.
constexpr uint32 Bash = 5211, Maim = 22570, WarStomp = 20549;
constexpr uint32 Dash = 1850, Cat = 768, Travel = 783, Bear = 5487, DireBear = 9634;
constexpr uint32 Barkskin = 22812, Instincts = 61336, Regeneration = 22842;
constexpr uint32 Grasp = 16689;

struct GraspObservation
{
    uint32 aura = 0;
    uint32 root = 0;
    uint32 charges = 0;
    bool applied = false;
    std::array<ObjectGuid, 6> observed;
};

struct Tactics
{
    uint32 pending = 0;
    uint32 until = 0;
    ObjectGuid affected;
    char const* restore = nullptr;
    bool bearStrategy = false;
    GraspObservation grasp;
    uint32 graspCheck = 0;
};

inline bool InBear(Player* p)
{
    return p->GetShapeshiftForm() == FORM_BEAR || p->GetShapeshiftForm() == FORM_DIREBEAR;
}

inline SpellInfo const* Learned(Player* p, uint32 first)
{
    uint32 rank = 0;
    for (uint32 id = first; id; id = sSpellMgr->GetNextSpellInChain(id))
        if (p->HasSpell(id))
            rank = id;
    return rank ? sSpellMgr->GetSpellInfo(rank) : nullptr;
}

inline bool Ready(Player* p, SpellInfo const* spell)
{
    if (!spell)
        return false;
    auto* history = p->GetSpellHistory();
    return history->IsReady(spell) && !history->HasGlobalCooldown(spell)
        && int32(p->GetPower(Powers(spell->PowerType))) >= spell->CalcPowerCost(p, spell->GetSchoolMask());
}

inline bool Cast(Player* p, PlayerbotAI* ai, Tactics& state, uint32 first, Unit* target, Unit* effect = nullptr)
{
    auto const* spell = Learned(p, first);
    if (!Ready(p, spell) || target->HasAura(spell->Id, p->GetGUID())
        || !ai->CanCastSpell(spell->Id, target) || !ai->CastSpell(spell->Id, target))
        return false;
    state.pending = spell->Id;
    state.until = 1800;
    state.affected = (effect ? effect : target)->GetGUID();
    Record(p, "druid_cast", spell->Id, target->GetEntry(), uint32(p->GetShapeshiftForm()));
    return true;
}

inline bool CanAct(Player* p, Tactics const& state)
{
    return !state.pending && !p->IsNonMeleeSpellCast(false) && !p->HasUnitState(UNIT_STATE_CONTROLLED);
}

inline SpellInfo const* TriggeredRoot(SpellInfo const& grasp)
{
    for (auto const& effect : grasp.GetEffects())
    {
        if (!effect.IsAura(SPELL_AURA_PROC_TRIGGER_SPELL))
            continue;
        auto const* root = sSpellMgr->GetSpellInfo(effect.TriggerSpell);
        if (root && root->HasAura(SPELL_AURA_MOD_ROOT))
            return root;
    }
    return nullptr;
}

inline bool NearGraspPursuer(Player* p, SpellInfo const& root)
{
    unsigned checked = 0;
    for (auto* enemy : p->getAttackers())
    {
        if (++checked > 6)
            break;
        if (enemy->IsAlive() && enemy->GetVictim() == p && p->IsWithinDistInMap(enemy, 13.f)
            && !enemy->IsNonMeleeSpellCast(false) && !enemy->HasAuraType(SPELL_AURA_MOD_ROOT)
            && !enemy->HasAuraType(SPELL_AURA_MOD_STUN) && !enemy->IsImmunedToSpell(&root))
            return true;
    }
    return false;
}

inline void ObserveGraspRoots(Player* p, GraspObservation& grasp, uint32 charges)
{
    unsigned checked = 0;
    for (auto* enemy : p->getAttackers())
    {
        if (++checked > grasp.observed.size())
            break;
        if (!enemy->HasAura(grasp.root, p->GetGUID()) || !enemy->HasAuraType(SPELL_AURA_MOD_ROOT)
            || std::find(grasp.observed.begin(), grasp.observed.end(), enemy->GetGUID()) != grasp.observed.end())
            continue;
        auto slot = std::find(grasp.observed.begin(), grasp.observed.end(), ObjectGuid::Empty);
        if (slot == grasp.observed.end())
            return;
        *slot = enemy->GetGUID();
        Record(p, "grasp_root", grasp.root, enemy->GetEntry(), charges);
    }
}

inline void ObserveGrasp(Player* p, Tactics& state)
{
    auto& grasp = state.grasp;
    if (!grasp.aura)
        return;
    auto const* aura = p->GetAura(grasp.aura, p->GetGUID());
    auto charges = aura ? aura->GetCharges() : 0;
    if (aura && !grasp.applied)
    {
        grasp.applied = true;
        Record(p, "grasp_applied", grasp.aura, charges, grasp.root);
        ObserveGraspRoots(p, grasp, charges);
    }
    else if (grasp.applied && grasp.charges != charges)
    {
        Record(p, "grasp_charges", grasp.aura, grasp.charges, charges);
        ObserveGraspRoots(p, grasp, charges);
    }
    grasp.charges = charges;
    if (!aura && (grasp.applied || state.pending != grasp.aura))
        grasp = {};
}

inline void TrackGrasp(Tactics& state, SpellInfo const& grasp, SpellInfo const& root)
{
    state.grasp = {};
    state.grasp.aura = grasp.Id;
    state.grasp.root = root.Id;
}

inline void FindActiveGrasp(Player* p, Tactics& state, uint32 elapsed)
{
    state.graspCheck -= std::min(elapsed, state.graspCheck);
    if (state.grasp.aura || state.graspCheck)
        return;
    state.graspCheck = 250;
    auto const* grasp = Learned(p, Grasp);
    if (!grasp || !p->HasAura(grasp->Id, p->GetGUID()))
        return;
    if (auto const* root = TriggeredRoot(*grasp))
        TrackGrasp(state, *grasp, *root);
}

inline Unit* Contact(Player* p, bool castingOnly)
{
    for (auto* attacker : p->getAttackers())
        if (attacker->IsAlive() && p->IsValidAttackTarget(attacker) && p->IsWithinMeleeRange(attacker)
            && p->HasInArc(float(M_PI), attacker) && !attacker->HasAuraType(SPELL_AURA_MOD_STUN)
            && !attacker->HasBreakableByDamageCrowdControlAura()
            && (!castingOnly || attacker->IsNonMeleeSpellCast(false)))
            return attacker;
    return nullptr;
}

inline bool Control(Player* p, PlayerbotAI* ai, Tactics& state, Unit* enemy)
{
    if (!enemy)
        return false;
    if (InBear(p))
        return Cast(p, ai, state, Bash, enemy);
    return p->GetShapeshiftForm() == FORM_CAT && p->GetComboPoints(enemy) >= 2
        && Cast(p, ai, state, Maim, enemy);
}

inline bool Defend(Player* p, PlayerbotAI* ai, Tactics& state, bool critical)
{
    if (Cast(p, ai, state, Barkskin, p))
        return true;
    if (critical && (InBear(p) || p->GetShapeshiftForm() == FORM_CAT) && Cast(p, ai, state, Instincts, p))
        return true;
    return InBear(p) && p->GetHealthPct() <= 56.f && p->GetPower(POWER_RAGE) >= 100
        && Cast(p, ai, state, Regeneration, p);
}

inline bool ProtectiveForm(Player* p, PlayerbotAI* ai, Tactics& state)
{
    if (InBear(p) || p->GetShapeshiftForm() == FORM_TREE || p->HasAuraType(SPELL_AURA_MOD_STUN))
        return false;
    char const* previous = ai->HasStrategy("cat", BOT_STATE_COMBAT) ? "cat"
        : ai->HasStrategy("balance", BOT_STATE_COMBAT) ? "balance" : nullptr;
    if (!previous || !(Cast(p, ai, state, DireBear, p) || Cast(p, ai, state, Bear, p)))
        return false;
    state.restore = previous;
    return true;
}

inline bool Speed(Player* p, PlayerbotAI* ai, Tactics& state)
{
    auto form = p->GetShapeshiftForm();
    if (form == FORM_CAT && Cast(p, ai, state, Dash, p))
        return true;
    // Travel Form grants 40% run speed in Wrath. Preserve faster active effects.
    if (p->GetSpeedRate(MOVE_RUN) >= 1.39f || form == FORM_TRAVEL)
        return false;
    if (p->IsOutdoors() && Cast(p, ai, state, Travel, p))
        return true;
    auto const* dash = Learned(p, Dash);
    return form != FORM_CAT && dash && p->GetSpellHistory()->IsReady(dash) && Cast(p, ai, state, Cat, p);
}
}

inline void DruidTacticsUpdate(Player* p, PlayerbotAI* ai, Member& member, uint32 elapsed, bool fighting)
{
    if (p->getClass() != CLASS_DRUID)
        return;
    auto& state = Local<Druid::Tactics>(member);
    if (fighting)
        Druid::FindActiveGrasp(p, state, elapsed);
    Druid::ObserveGrasp(p, state);
    if (state.pending)
    {
        Unit* affected = state.affected == p->GetGUID() ? p : ObjectAccessor::GetUnit(*p, state.affected);
        if (affected && affected->HasAura(state.pending, p->GetGUID()))
        {
            Record(p, "druid_aura", state.pending, affected->GetEntry(), uint32(p->GetShapeshiftForm()));
            if (state.restore && !state.bearStrategy && Druid::InBear(p) && fighting)
            {
                ai->ChangeStrategy(std::string("-") + state.restore + ",+bear", BOT_STATE_COMBAT);
                state.bearStrategy = true;
            }
            state.pending = 0;
        }
        state.until -= std::min(elapsed, state.until);
        if (!state.until)
            state.pending = 0;
    }
    if (state.restore && (!fighting || (!state.pending && !Druid::InBear(p))
        || (p->GetHealthPct() >= 78.f && p->getAttackers().size() <= 1)))
    {
        if (state.bearStrategy)
            ai->ChangeStrategy(std::string("-bear,+") + state.restore, BOT_STATE_COMBAT);
        state.restore = nullptr;
        state.bearStrategy = false;
    }
}

inline bool DruidCombat(Player* p, PlayerbotAI* ai, float incoming)
{
    if (p->getClass() != CLASS_DRUID || p->getAttackers().empty())
        return false;
    auto& state = Local<Druid::Tactics>(*Find(p));
    if (!Druid::CanAct(p, state))
        return false;
    auto health = p->GetHealthPct();
    auto count = p->getAttackers().size();
    bool pressured = health < 68.f && (incoming >= 1.8f || count >= 2);
    auto* enemy = Druid::Contact(p, !pressured);
    if (pressured && Druid::Defend(p, ai, state, health < 42.f))
        return true;
    if (Druid::Control(p, ai, state, enemy))
        return true;
    if (enemy && p->GetShapeshiftForm() == FORM_NONE && !p->isMoving()
        && (count >= 2 || enemy->IsNonMeleeSpellCast(false)) && Druid::Cast(p, ai, state, Druid::WarStomp, p, enemy))
        return true;
    return pressured && enemy && enemy->GetHealthPct() > 20.f && Druid::ProtectiveForm(p, ai, state);
}

inline bool DruidWithdrawal(Player* p, PlayerbotAI* ai)
{
    if (p->getClass() != CLASS_DRUID || p->getAttackers().empty())
        return false;
    auto& state = Local<Druid::Tactics>(*Find(p));
    if (!Druid::CanAct(p, state))
        return false;
    return Druid::Speed(p, ai, state)
        || Druid::Control(p, ai, state, Druid::Contact(p, false))
        || (p->GetHealthPct() < 68.f && Druid::Defend(p, ai, state, p->GetHealthPct() < 42.f));
}

inline void DruidGraspWithdrawal(Player* p, PlayerbotAI* ai)
{
    if (p->getClass() != CLASS_DRUID || p->getAttackers().empty())
        return;
    auto& state = Local<Druid::Tactics>(*Find(p));
    if (state.grasp.aura || !Druid::CanAct(p, state))
        return;
    auto const* grasp = Druid::Learned(p, Druid::Grasp);
    auto const* root = grasp ? Druid::TriggeredRoot(*grasp) : nullptr;
    if (!root)
        return;
    if (p->HasAura(grasp->Id, p->GetGUID()) || (Druid::NearGraspPursuer(p, *root)
        && Druid::Cast(p, ai, state, Druid::Grasp, p)))
    {
        Druid::TrackGrasp(state, *grasp, *root);
        Druid::ObserveGrasp(p, state);
    }
}

namespace Druid
{
constexpr uint32 BearCharge = 16979, CatCharge = 49376;

enum class CasterResponse { Stun, Interrupt, Approach, Mitigation };

struct CasterAttempt
{
    Spell const* observed = nullptr;
    ObjectGuid enemy;
    uint32 enemySpell = 0;
    uint32 response = 0;
    uint32 responseTo = 0;
    uint32 timeout = 0;
    uint32 stompBlocked = 0;
    CasterResponse kind = CasterResponse::Stun;
    SpellSchoolMask school = SPELL_SCHOOL_MASK_NONE;
    bool canceled = false;
};

inline Spell* HostileCast(Player* p, Unit* enemy)
{
    if (!enemy || !enemy->IsAlive() || !p->IsValidAttackTarget(enemy))
        return nullptr;
    for (auto slot : {CURRENT_GENERIC_SPELL, CURRENT_CHANNELED_SPELL})
    {
        auto* cast = enemy->GetCurrentSpell(slot);
        if (cast && !cast->GetSpellInfo()->IsPositive() && cast->m_targets.GetUnitTargetGUID() == p->GetGUID()
            && (cast->getState() == SPELL_STATE_PREPARING || cast->getState() == SPELL_STATE_CASTING)
            && cast->GetCastTimeRemaining() > 0)
            return cast;
    }
    return nullptr;
}

inline CasterAttempt* FindCast(Spell* spell, Unit* enemy, Player*& target)
{
    auto* unit = spell ? spell->m_targets.GetUnitTarget() : nullptr;
    target = unit ? unit->ToPlayer() : nullptr;
    auto* member = target ? Find(target) : nullptr;
    if (!enemy || !member)
        return nullptr;
    auto& trial = Local<CasterAttempt>(*member);
    return trial.observed == spell && trial.enemy == enemy->GetGUID() ? &trial : nullptr;
}

inline char const* ConfirmCasterResponse(Player* p, Unit* enemy, CasterAttempt const& trial)
{
    if (trial.kind == CasterResponse::Mitigation)
        return p->HasAura(trial.response, p->GetGUID()) ? "caster_cover_applied" : nullptr;
    if (!enemy)
        return nullptr;
    if (trial.kind == CasterResponse::Approach)
        return p->IsWithinMeleeRange(enemy) ? "caster_approach_confirmed" : nullptr;
    if (trial.kind == CasterResponse::Interrupt)
        return trial.canceled && enemy->GetSpellHistory()->IsSchoolLocked(trial.school)
            ? "caster_interrupt_confirmed" : nullptr;
    if (enemy->HasAura(trial.response, p->GetGUID()) && enemy->HasAuraType(SPELL_AURA_MOD_STUN))
        return trial.canceled ? "caster_interrupt_confirmed" : "caster_stun_applied";
    return nullptr;
}

inline bool ClearChargePath(Player* p, Unit* enemy)
{
    if (!p->IsWithinDistInMap(enemy, 25.f) || p->IsWithinMeleeRange(enemy) || !p->IsWithinLOSInMap(enemy)
        || std::abs(p->GetPositionZ() - enemy->GetPositionZ()) > 3.f)
        return false;
    auto start = LocationOf(p);
    auto finish = LocationOf(enemy);
    for (auto* other : Watch(p, 50.f))
        if (other != enemy && ForecastClearance(p, other, start, finish) < 7.f)
            return false;
    return true;
}

inline bool AnswerCast(Player* p, PlayerbotAI* ai, Unit* enemy, Spell& cast, Tactics& tactics,
                       CasterAttempt& trial, uint32 first, CasterResponse kind)
{
    auto const* response = Learned(p, first);
    if (!Ready(p, response))
        return false;
    auto remaining = cast.GetCastTimeRemaining();
    if (remaining <= int32(response->CalcCastTime(p)) + 100)
        return false;
    if ((kind == CasterResponse::Interrupt || kind == CasterResponse::Approach) && !ClearChargePath(p, enemy))
        return false;
    trial.response = response->Id;
    trial.responseTo = cast.GetSpellInfo()->Id;
    trial.timeout = int32(response->CalcCastTime(p)) + 1400;
    trial.kind = kind;
    trial.school = cast.GetSpellInfo()->GetSchoolMask();
    trial.canceled = false;
    Unit* target = first == WarStomp || kind == CasterResponse::Mitigation ? p : enemy;
    Unit* effect = kind == CasterResponse::Stun ? enemy : nullptr;
    if (!Cast(p, ai, tactics, first, target, effect))
    {
        trial.response = 0;
        return false;
    }
    Record(p, "caster_response", trial.response, trial.responseTo, uint32(remaining));
    // Charge success is verified by school lock/position, never a self aura.
    if (kind == CasterResponse::Interrupt || kind == CasterResponse::Approach)
        tactics.pending = 0;
    return true;
}

enum class StompBlock : uint32 { WrongForm = 1, Unsafe, OutOfRange, TooLate, Unavailable, Immune, Rejected };

inline bool ReportStompBlock(Player* p, Unit* enemy, CasterAttempt& trial, StompBlock reason)
{
    auto code = uint32(reason);
    auto bit = 1u << code;
    if (!(trial.stompBlocked & bit))
    {
        trial.stompBlocked |= bit;
        Record(p, "caster_stomp_blocked", trial.enemySpell, enemy->GetEntry(), code);
    }
    return false;
}

inline bool StompCaster(Player* p, PlayerbotAI* ai, Unit* enemy, Spell& cast, Tactics& tactics,
                        CasterAttempt& trial, float incoming)
{
    auto block = [&](StompBlock reason) { return ReportStompBlock(p, enemy, trial, reason); };
    auto form = p->GetShapeshiftForm();
    if (form != FORM_NONE && form != FORM_CAT)
        return block(StompBlock::WrongForm);
    if ((form == FORM_CAT && (p->GetHealthPct() < 78.f || incoming >= 3.f))
        || p->HasUnitState(UNIT_STATE_LOST_CONTROL))
        return block(StompBlock::Unsafe);
    auto const* stomp = Learned(p, WarStomp);
    if (!Ready(p, stomp))
        return block(StompBlock::Unavailable);
    if (p->GetExactDist(enemy->GetPosition()) > 7.5f || !p->IsWithinLOSInMap(enemy))
        return block(StompBlock::OutOfRange);
    if (enemy->IsImmunedToSpell(stomp))
        return block(StompBlock::Immune);
    if (cast.GetCastTimeRemaining() <= int32(stomp->CalcCastTime(p)) + (form == FORM_CAT ? 250 : 150))
        return block(StompBlock::TooLate);
    if (p->isMoving())
    {
        p->GetMotionMaster()->Clear();
        p->StopMoving();
    }
    if (form == FORM_CAT)
    {
        ai->RemoveShapeshift();
        if (p->GetShapeshiftForm() != FORM_NONE)
            return block(StompBlock::Rejected);
        Record(p, "caster_form_released", WarStomp, trial.enemySpell, uint32(form));
    }
    return AnswerCast(p, ai, enemy, cast, tactics, trial, WarStomp, CasterResponse::Stun)
        || block(StompBlock::Rejected);
}
}

inline void DruidCasterCancelled(Spell* spell, Unit* caster, bool bySelf)
{
    Player* p = nullptr;
    if (auto* trial = Druid::FindCast(spell, caster, p))
    {
        Record(p, "caster_hostile_cancel", trial->enemySpell, caster->GetEntry(), bySelf);
        if (!bySelf && trial->response && trial->responseTo == trial->enemySpell)
            trial->canceled = true;
        trial->observed = nullptr;
    }
}

inline void DruidCasterReleased(Spell* spell, Unit* caster)
{
    Player* p = nullptr;
    if (auto* trial = Druid::FindCast(spell, caster, p))
    {
        bool channel = spell->GetSpellInfo()->IsChanneled();
        Record(p, "caster_hostile_release", trial->enemySpell, caster->GetEntry(), channel);
        if (!channel)
            trial->observed = nullptr;
    }
}

inline void DruidCasterObserve(Player* p, Unit* caster, uint32 elapsed)
{
    auto* member = p->getClass() == CLASS_DRUID ? Find(p) : nullptr;
    if (!member)
        return;
    auto& trial = Local<Druid::CasterAttempt>(*member);
    if (trial.response)
    {
        auto* enemy = ObjectAccessor::GetUnit(*p, trial.enemy);
        trial.timeout -= std::min(elapsed, trial.timeout);
        if (auto* event = Druid::ConfirmCasterResponse(p, enemy, trial))
        {
            Record(p, event, trial.response, trial.responseTo, enemy ? enemy->GetEntry() : 0);
            trial.response = 0;
        }
        else if (!trial.timeout)
        {
            Record(p, "caster_response_unconfirmed", trial.response, trial.responseTo, enemy ? enemy->GetEntry() : 0);
            trial.response = 0;
        }
    }
    auto* spell = Druid::HostileCast(p, caster);
    if (spell == trial.observed)
        return;
    trial.observed = spell;
    if (!spell)
        return;
    trial.enemy = caster->GetGUID();
    trial.enemySpell = spell->GetSpellInfo()->Id;
    trial.stompBlocked = 0;
    Record(p, "caster_hostile_cast", trial.enemySpell, caster->GetEntry(), uint32(spell->GetCastTimeRemaining()));
}

inline bool DruidCasterExercise(Player* p, PlayerbotAI* ai, Unit* caster, float incoming, uint32)
{
    if (p->getClass() != CLASS_DRUID || !caster || p->getAttackers().size() != 1
        || !p->getAttackers().count(caster) || p->GetHealthPct() < 68.f || incoming >= 4.f
        || caster->HasBreakableByDamageCrowdControlAura() || caster->HasAuraType(SPELL_AURA_MOD_STUN))
        return false;
    auto& trial = Local<Druid::CasterAttempt>(*Find(p));
    auto& tactics = Local<Druid::Tactics>(*Find(p));
    auto const* own = p->GetCurrentSpell(CURRENT_GENERIC_SPELL);
    if (trial.response == Druid::WarStomp && own && own->GetSpellInfo()->Id == Druid::WarStomp
        && own->getState() == SPELL_STATE_PREPARING)
        return true;
    auto* cast = Druid::HostileCast(p, caster);
    if (!cast || cast != trial.observed || trial.response || !Druid::CanAct(p, tactics))
        return false;
    using Druid::CasterResponse;
    auto answer = [&](uint32 spell, CasterResponse kind) {
        return Druid::AnswerCast(p, ai, caster, *cast, tactics, trial, spell, kind);
    };
    auto form = p->GetShapeshiftForm();
    if (p->IsWithinMeleeRange(caster))
    {
        if (Druid::InBear(p) && answer(Druid::Bash, CasterResponse::Stun))
            return true;
        if (form == FORM_CAT && p->GetComboPoints(caster) >= 2 && answer(Druid::Maim, CasterResponse::Stun))
            return true;
    }
    if (Druid::StompCaster(p, ai, caster, *cast, tactics, trial, incoming))
        return true;
    if (!p->IsWithinMeleeRange(caster) && Druid::InBear(p)
        && cast->GetSpellInfo()->PreventionType == SPELL_PREVENTION_TYPE_SILENCE
        && answer(Druid::BearCharge, CasterResponse::Interrupt))
        return true;
    if (!p->IsWithinMeleeRange(caster) && form == FORM_CAT && cast->GetCastTimeRemaining() >= 800
        && p->GetHealthPct() >= 82.f && answer(Druid::CatCharge, CasterResponse::Approach))
        return true;
    return p->GetHealthPct() < 82.f && answer(Druid::Barkskin, CasterResponse::Mitigation);
}
}
