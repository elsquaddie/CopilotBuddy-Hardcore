#pragma once
#include "Hardcore.h"
#include "Creature.h"
#include "Survival.h"
#include <cmath>
#include "PlayerbotAI.h"
#include "AiObjectContext.h"
#include "SpellHistory.h"
#include "SpellInfo.h"
#include "SpellMgr.h"
#include "UseItemAction.h"
#include "Event.h"
#include "Util.h"
#include <algorithm>

namespace BuddyHardcore
{
inline bool CanReleaseHealingForm(Player* p, ShapeshiftForm form)
{
    if (form == FORM_TRAVEL)
        return !p->IsInCombat() && p->getAttackers().empty();
    if (form != FORM_CAT && form != FORM_BEAR && form != FORM_DIREBEAR && form != FORM_MOONKIN)
        return false;
    if (p->getAttackers().empty())
        return true;
    if (form != FORM_CAT || p->GetSpeedRate(MOVE_RUN) >= 1.39f
        || p->HasAura(1850) || p->HasAura(9821) || p->HasAura(33357))
        return false;
    return std::none_of(p->getAttackers().begin(), p->getAttackers().end(), [p](Unit* pursuer) {
        return p->IsWithinDistInMap(pursuer, 14.f);
    });
}

inline SpellInfo const* ReadyRecoveryHeal(Player* p, PlayerbotAI* ai, char const* name)
{
    uint32 spell = ai->GetAiObjectContext()->GetValue<uint32>("spell id", name)->Get();
    auto const* info = sSpellMgr->GetSpellInfo(spell);
    if (!info || info->CalcCastTime(p) || p->HasAura(spell, p->GetGUID()) || p->HasUnitFlag(UNIT_FLAG_SILENCED)
        || p->HasUnitState(UNIT_STATE_CONTROLLED) || p->IsInFlight() || p->IsInWater())
        return nullptr;
    auto* history = p->GetSpellHistory();
    if (!history->IsReady(info) || history->HasGlobalCooldown(info))
        return nullptr;
    return int32(p->GetPower(POWER_MANA)) >= info->CalcPowerCost(p, info->GetSchoolMask()) ? info : nullptr;
}

struct Encounter
{
    uint32 hp = 0;
    uint32 maxHp = 0;
    ShapeshiftForm healthForm = FORM_NONE;
    uint32 attackers = 0;
    uint32 retry = 0;
    uint32 potion = 0;
    uint32 cureFrom = 0;
    bool fighting = false;
    bool escapeRequested = false;
    bool potionRequested = false;
    float incoming = 0;
    float outgoing = 0;
    ObjectGuid victim;
    uint32 targetHp = 0;
    uint32 recovery = 0;
    uint32 recoveryAura = 0;
    uint32 recoveryConfirm = 0;

    void Observe(Player* p, uint32 elapsed, uint32 previousHp)
    {
        // A decaying four-second sample. Healing does not cancel measured hits.
        float decay = std::exp(-float(elapsed) / 4000.f);
        incoming *= decay;
        outgoing *= decay;
        if (fighting && previousHp > p->GetHealth() && p->GetMaxHealth())
            incoming += 25.f * (previousHp - p->GetHealth()) / p->GetMaxHealth();
        Unit* target = p->GetVictim();
        // Casters can damage their only attacker without an auto-attack target.
        if (!target && p->getAttackers().size() == 1)
            target = *p->getAttackers().begin();
        if (!target || victim != target->GetGUID())
        {
            outgoing = 0;
            victim = target ? target->GetGUID() : ObjectGuid::Empty;
        }
        else if (targetHp > target->GetHealth())
            outgoing += .25f * (targetHp - target->GetHealth());
        targetHp = target ? target->GetHealth() : 0;
    }

    bool Losing(Player* p) const
    {
        float pressure = 0.f;
        bool outmatched = false;
        for (Unit* enemy : p->getAttackers())
        {
            auto delta = int(enemy->GetLevel()) - int(p->GetLevel());
            if (auto* npc = enemy->ToCreature(); npc && Outmatched(delta, npc->isElite()))
                outmatched = true;
            pressure += std::clamp(1.f + .15f * delta, .35f, 2.f)
                * (enemy->GetHealthPct() < 15.f ? .25f : 1.f);
        }
        float finish = outgoing > 0 && targetHp ? targetHp / outgoing : 999.f;
        return NeedEscape({attackers, p->GetHealthPct(), incoming, pressure, finish, outmatched});
    }

    void ObserveRecovery(Player* p, uint32 elapsed)
    {
        recovery -= std::min(elapsed, recovery);
        if (!recoveryAura)
            return;
        if (p->HasAura(recoveryAura, p->GetGUID()))
        {
            Record(p, "heal_applied", recoveryAura);
            recoveryAura = 0;
            return;
        }
        recoveryConfirm -= std::min(elapsed, recoveryConfirm);
        if (!recoveryConfirm)
            recoveryAura = 0;
    }

    bool Recover(Player* p, PlayerbotAI* ai, bool safeToReleaseForm = false)
    {
        if (recovery || p->GetHealthPct() > 81.f || p->IsNonMeleeSpellCast(false))
            return false;
        recovery = 1800;
        char const* heal = p->getClass() == CLASS_DRUID ? "rejuvenation" :
            p->getClass() == CLASS_PRIEST ? "renew" : nullptr;
        auto const* spell = heal ? ReadyRecoveryHeal(p, ai, heal) : nullptr;
        if (!spell)
            return false;
        auto form = p->GetShapeshiftForm();
        if (form != FORM_NONE && form != FORM_TREE)
        {
            if (!safeToReleaseForm || !CanReleaseHealingForm(p, form))
                return false;
            ai->RemoveShapeshift();
            if (p->GetShapeshiftForm() != FORM_NONE)
                return false;
            Record(p, "heal_form_released", spell->Id, uint32(form));
        }
        if (!ai->CanCastSpell(spell->Id, p) || !ai->CastSpell(spell->Id, p))
            return false;
        recovery = 10000;
        recoveryAura = spell->Id;
        recoveryConfirm = 2500;
        Record(p, "heal_request", spell->Id);
        ObserveRecovery(p, 0);
        return true;
    }
};

inline bool BearHealthForm(ShapeshiftForm form)
{
    return form == FORM_BEAR || form == FORM_DIREBEAR;
}

inline uint32 RebaseFormHealth(uint32 hp, uint32 beforeMax, uint32 afterMax)
{
    // Match the core percentage-stamina aura and its integer truncation.
    return hp ? std::max(1u, CalculatePct(afterMax, 100.f * hp / beforeMax)) : 0;
}

// Sample health changes at the server tick, not at the much slower RPG cadence.
// Record opponent context separately from damage attribution.
inline void Protect(Player* p, PlayerbotAI* ai, Member& member, uint32 elapsed, bool fighting,
                    bool waitForHealTick = false)
{
    auto& state = Local<Encounter>(member);
    state.potionRequested = false;
    state.ObserveRecovery(p, elapsed);
    state.retry -= std::min(state.retry, elapsed);
    uint32 hp = p->GetHealth();
    uint32 maxHp = p->GetMaxHealth();
    auto form = p->GetShapeshiftForm();
    uint32 previousHp = state.hp;
    if (state.maxHp && maxHp && state.maxHp != maxHp && state.healthForm != form
        && (BearHealthForm(state.healthForm) || BearHealthForm(form)))
    {
        previousHp = RebaseFormHealth(previousHp, state.maxHp, maxHp);
        state.cureFrom = RebaseFormHealth(state.cureFrom, state.maxHp, maxHp);
        Record(p, "hp_rebase", uint32(form), state.maxHp, maxHp);
    }
    if (state.cureFrom && p->GetLastPotionId() && hp > state.cureFrom)
    {
        state.potion = p->GetLastPotionId();
        Record(p, "potion", state.potion, state.cureFrom, hp);
        state.cureFrom = 0;
    }
    uint32 count = p->getAttackers().size();
    Unit* enemy = count ? *p->getAttackers().begin() : p->GetVictim();
    if (fighting && (!state.fighting || state.attackers != count))
        Record(p, "engaged", enemy ? enemy->GetEntry() : 0, enemy ? enemy->GetLevel() : 0, count);
    if (state.fighting && previousHp > hp)
        Record(p, "hp_drop", enemy ? enemy->GetEntry() : 0, previousHp, hp);
    if (state.fighting && !fighting)
    {
        Record(p, "combat_end", 0, previousHp, hp);
        state = Encounter{};
    }
    if (fighting)
        state.Observe(p, elapsed, previousHp);
    state.fighting = fighting;
    state.attackers = count;
    state.hp = hp;
    state.maxHp = maxHp;
    state.healthForm = form;
    if (!fighting || waitForHealTick || state.retry || state.potion || p->GetLastPotionId()
        || p->GetHealthPct() > (count >= 2 ? 70.f : 53.f) || p->IsNonMeleeSpellCast(false))
        return;
    state.retry = 1200;
    if (UseHealingPotion(ai).Execute(Event("healing potion")))
    {
        state.potionRequested = true;
        state.cureFrom = hp;
        Record(p, "potion_request", 0, hp, p->GetHealth());
    }
}
}
