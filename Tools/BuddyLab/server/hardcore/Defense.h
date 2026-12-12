#pragma once
#include "Hardcore.h"
#include "Creature.h"
#include "Survival.h"
#include <cmath>
#include "PlayerbotAI.h"
#include "UseItemAction.h"
#include "Event.h"
#include <algorithm>

namespace BuddyHardcore
{
struct Encounter
{
    uint32 hp = 0;
    uint32 attackers = 0;
    uint32 retry = 0;
    uint32 potion = 0;
    uint32 cureFrom = 0;
    bool fighting = false;
    float incoming = 0;
    float outgoing = 0;
    ObjectGuid victim;
    uint32 targetHp = 0;
    uint32 recovery = 0;

    void Observe(Player* p, uint32 elapsed)
    {
        // A decaying four-second sample. Healing does not cancel measured hits.
        float decay = std::exp(-float(elapsed) / 4000.f);
        incoming *= decay;
        outgoing *= decay;
        if (fighting && hp > p->GetHealth() && p->GetMaxHealth())
            incoming += 25.f * (hp - p->GetHealth()) / p->GetMaxHealth();
        Unit* target = p->GetVictim();
        if (!target || victim != target->GetGUID())
        {
            outgoing = 0;
            victim = target ? target->GetGUID() : ObjectGuid::Empty;
        }
        else if (targetHp > target->GetHealth())
            outgoing += .25f * (targetHp - target->GetHealth());
        targetHp = target ? target->GetHealth() : 0;
        recovery -= std::min(elapsed, recovery);
    }

    bool Losing(Player* p) const
    {
        float pressure = 0.f;
        for (Unit* enemy : p->getAttackers())
        {
            auto delta = int(enemy->GetLevel()) - int(p->GetLevel());
            pressure += std::clamp(1.f + .15f * delta, .35f, 2.f)
                * (enemy->GetHealthPct() < 15.f ? .25f : 1.f);
        }
        float finish = outgoing > 0 && targetHp ? targetHp / outgoing : 999.f;
        return NeedEscape({attackers, p->GetHealthPct(), incoming, pressure, finish});
    }

    void Recover(Player* p, PlayerbotAI* ai)
    {
        if (recovery || p->GetHealthPct() > 81.f || p->IsNonMeleeSpellCast(false))
            return;
        recovery = 1800;
        char const* heal = p->getClass() == CLASS_DRUID ? "rejuvenation" :
            p->getClass() == CLASS_PRIEST ? "renew" : nullptr;
        if (heal && ai->CanCastSpell(heal, p) && ai->CastSpell(heal, p))
        {
            recovery = 10000;
            Record(p, "heal_request");
        }
    }
};

// Sample health changes at the server tick, not at the much slower RPG cadence.
// Record opponent context separately from damage attribution.
inline void Protect(Player* p, PlayerbotAI* ai, Member& member, uint32 elapsed, bool fighting)
{
    auto& state = Local<Encounter>(member);
    state.retry -= std::min(state.retry, elapsed);
    uint32 hp = p->GetHealth();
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
    if (state.fighting && state.hp > hp)
        Record(p, "hp_drop", enemy ? enemy->GetEntry() : 0, state.hp, hp);
    if (state.fighting && !fighting)
    {
        Record(p, "combat_end", 0, state.hp, hp);
        state = Encounter{};
    }
    if (fighting)
        state.Observe(p, elapsed);
    state.fighting = fighting;
    state.attackers = count;
    state.hp = hp;
    if (!fighting || state.retry || state.potion || p->GetLastPotionId()
        || p->GetHealthPct() > (count >= 2 ? 70.f : 53.f) || p->IsNonMeleeSpellCast(false))
        return;
    state.retry = 1200;
    if (UseHealingPotion(ai).Execute(Event("healing potion")))
    {
        state.cureFrom = hp;
        Record(p, "potion_request", 0, hp, p->GetHealth());
    }
}
}
