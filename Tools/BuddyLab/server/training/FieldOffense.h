#pragma once

// Included within BuddyHardcore after MassPractice. The stock arm is unchanged.
namespace FieldOffense
{
constexpr uint32 FaerieFire = 16857, Rip = 1079, Rake = 1822, Claw = 1082, Moonfire = 8921;

inline int32 ManaCost(Player* p, SpellInfo const* spell)
{
    return spell ? std::max<int32>(0, spell->CalcPowerCost(p, spell->GetSchoolMask())) : 0;
}

inline bool Try(Player* p, PlayerbotAI* ai, Unit* enemy, uint32 first)
{
    auto const* spell = Druid::Learned(p, first);
    if (!ReadyCombatSpell(p, enemy, spell)
        || enemy->HasAura(spell->Id, p->GetGUID()))
        return false;
    if (first == Moonfire)
    {
        auto* heal = Druid::Learned(p, FieldDruid::Rejuvenation);
        auto* root = Druid::Learned(p, FieldDruid::Roots);
        if (!heal || int32(p->GetPower(POWER_MANA)) < ManaCost(p, spell) + ManaCost(p, heal) + ManaCost(p, root))
            return false;
    }
    uint32 points = p->GetComboPoints(enemy);
    if (!ai->CanCastSpell(spell->Id, enemy) || !ai->CastSpell(spell->Id, enemy))
        return false;
    FieldDruid::Log(p, "field_priority_request", spell->Id, enemy, first, points);
    return true;
}

inline bool Solo(Player* p, PlayerbotAI* ai, Member& member)
{
    if (Local<Trail>(member).retreating
        || p->getClass() != CLASS_DRUID || !p->IsAlive() || p->GetHealthPct() < 70.f
        || p->getAttackers().size() != 1 || p->HasUnitState(UNIT_STATE_LOST_CONTROL)
        || !Druid::CanAct(p, Local<Druid::Tactics>(member)))
        return false;
    auto const& rotation = Local<FieldDruid::Rotation>(member);
    if (rotation.heal.spell || rotation.control.spell || Local<Druid::CasterAttempt>(member).response)
        return false;
    auto* enemy = *p->getAttackers().begin();
    auto const& fight = Local<Encounter>(member);
    if (!enemy->IsAlive() || !enemy->ToCreature() || enemy->GetVictim() != p
        || (p->GetVictim() && p->GetVictim() != enemy)
        || enemy->HasBreakableByDamageCrowdControlAura() || Druid::HostileCast(p, enemy)
        || fight.Losing(p) || p->GetHealthPct() - 2.f * fight.incoming < 60.f)
        return false;

    // The damage estimate is in absolute HP/s and belongs to one victim only.
    bool measured = fight.victim == enemy->GetGUID() && fight.outgoing > 0.f;
    auto lasts = [&](float seconds) {
        return measured ? enemy->GetHealth() > seconds * fight.outgoing : enemy->GetHealthPct() > 75.f;
    };
    if (p->GetShapeshiftForm() == FORM_NONE)
        return lasts(9.f) && Try(p, ai, enemy, Moonfire);
    bool cat = p->GetShapeshiftForm() == FORM_CAT;
    if (!cat && !Druid::InBear(p))
        return false;
    if (cat && p->IsWithinMeleeRange(enemy))
    {
        if (p->GetComboPoints(enemy) >= 4 && measured && lasts(12.f) && Try(p, ai, enemy, Rip))
            return true;
        if (lasts(6.f) && Try(p, ai, enemy, Rake))
            return true;
        if (!lasts(6.f) || enemy->GetHealthPct() <= 20.f)
            return Try(p, ai, enemy, Claw);
    }
    // Keep rage for Bash. Never auto-target an unengaged mob or queue a cleave.
    return lasts(6.f) && Try(p, ai, enemy, FaerieFire);
}
#ifndef BUDDY_CAMPAIGN
inline bool Tick(Player* p, PlayerbotAI* ai, Member& member, MassPractice const& state)
{
    if (!MassFieldTreatment(state.series) || p->getAttackers().size() != 1
        || !state.Includes((*p->getAttackers().begin())->GetGUID()))
        return false;
    if (state.arm == 3 && !Local<Trail>(member).retreating)
        return PrepareCombatForm(p, ai) || Solo(p, ai, member)
            || BeginDefenseAttack(p, ai, *p->getAttackers().begin());
    return !state.fieldRetreat && Solo(p, ai, member);
}
#endif
}
