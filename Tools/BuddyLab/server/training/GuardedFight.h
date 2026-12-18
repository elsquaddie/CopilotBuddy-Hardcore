#pragma once

// Laboratory override for the active-control arm. Never reverse an escape.
namespace GuardedFight
{
struct Window
{
    uint32 serial = 0;
    uint32 last = 0;
};

inline bool CanEngage(Player* p, Unit* enemy)
{
    if (!DefensibleTarget(p, enemy))
        return false;
    if (p->IsWithinMeleeRange(enemy))
        return p->GetShapeshiftForm() != FORM_TRAVEL && p->GetShapeshiftForm() != FORM_AQUA;
    if (auto* cast = p->GetCurrentSpell(CURRENT_GENERIC_SPELL))
        if (!cast->GetSpellInfo()->IsPositive() && cast->m_targets.GetUnitTarget() == enemy)
            return true;
    return ReadyCombatSpell(p, enemy, Druid::Learned(p, 5176))
        || ReadyCombatSpell(p, enemy, Druid::Learned(p, 8921));
}

inline uint32 Opportunity(Player* p, Encounter const& fight, uint32 elapsed)
{
    auto count = p->getAttackers().size();
    float hp = p->GetHealthPct();
    if (!count || count > 2 || hp < 62.f || p->HasUnitState(UNIT_STATE_LOST_CONTROL)
        || p->IsFalling() || p->IsInWater() || p->IsInFlight() || p->GetTransport())
        return 0;
    bool contained = false;
    bool executable = false;
    for (auto* npc : p->getAttackers())
    {
        if (npc->GetLevel() > p->GetLevel() || !npc->ToCreature() || npc->ToCreature()->isElite()
            || Druid::HostileCast(p, npc))
            return 0;
        if (npc != p->GetVictim() && p->GetExactDist(npc) >= 12.f
            && npc->HasAuraType(SPELL_AURA_MOD_ROOT) && !npc->IsNonMeleeSpellCast(false))
            contained = true;
        executable |= CanEngage(p, npc);
    }
    if (!executable)
        return 0;
    // Initial pressure alone used to end a two-enemy engagement before even
    // one useful sample. Limit the observation window to one global cooldown.
    if (count == 2 && elapsed <= 1500 && hp >= 92.f && fight.incoming < 2.f
        && p->GetPower(POWER_MANA) * 2 >= p->GetMaxPower(POWER_MANA))
        return 1;
    if (contained && hp >= 76.f && elapsed <= 6500 && fight.incoming < 3.f)
        return 2;
    if (!fight.victim || !fight.targetHp || fight.outgoing <= 0 || !p->GetVictim()
        || p->GetVictim()->GetGUID() != fight.victim || p->GetVictim()->GetHealthPct() > 30.f
        || !CanEngage(p, p->GetVictim()))
        return 0;
    float finish = fight.targetHp / fight.outgoing;
    float reserve = hp - (finish + 4.f) * std::max(2.f, fight.incoming);
    return finish <= 3.5f && reserve >= 38.f ? 3u : 0u;
}

inline bool Continue(Player* p, Member& member, uint32 elapsed, uint32 serial)
{
    auto const& fight = Local<Encounter>(member);
    auto const& trail = Local<Trail>(member);
    if (trail.retreating || fight.escapeRequested || !fight.Losing(p))
        return false;
    auto& window = Local<Window>(member);
    if (window.serial != serial)
        window = {serial, 0};
    uint32 choice = Opportunity(p, fight, elapsed);
    if (choice != window.last)
    {
        Record(p, "field_fight_window", serial, choice, elapsed, fight.victim.GetCounter(),
               uint32(fight.incoming * 100.f), nullptr, "mass");
        window.last = choice;
    }
    return choice != 0;
}
}
