#pragma once

// Called after protection, control and adaptive healing have had priority.
// Only spend the spare attack window on the single current opponent.
namespace B5
{
inline bool Attack(Player* p, PlayerbotAI* ai, Member& member, MassPractice const& state)
{
    auto const& a = Local<BattleMode::Assignment>(member);
    if (!Fast(a.search) || a.serial != state.serial || !a.extras.empty()
        || state.fieldRetreat || Local<Trail>(member).retreating || BPosition::Holding(p, member)
        || !p->IsAlive() || p->IsInFlight() || p->IsFalling() || p->IsInWater()
        || p->HasUnitState(UNIT_STATE_LOST_CONTROL) || !Druid::CanAct(p, Local<Druid::Tactics>(member)))
        return false;
    auto const& fight = Local<Encounter>(member);
    auto const& rotation = Local<FieldDruid::Rotation>(member);
    if (!CastFirst(a.search, p->GetHealthPct(), fight.incoming, p->getAttackers().size(),
                   !fight.Losing(p) && !rotation.heal.spell && !rotation.control.spell
                   && !Local<Druid::CasterAttempt>(member).response)) return false;
    auto* unit = *p->getAttackers().begin();
    auto* enemy = unit->ToCreature();
    if (!enemy || !state.Includes(enemy->GetGUID()) || enemy->GetVictim() != p
        || (p->GetVictim() && p->GetVictim() != enemy) || enemy->isElite()
        || enemy->GetLevel() > p->GetLevel() || Druid::HostileCast(p, enemy)
        || enemy->HasBreakableByDamageCrowdControlAura() || !DefensibleTarget(p, enemy)) return false;
    bool cat = p->GetShapeshiftForm() == FORM_CAT;
    uint32 first = cat ? FieldOffense::Claw : 5176u;
    auto* spell = Druid::Learned(p, first);
    if (!spell || !BPosition::Allowed(p, member, enemy, spell->Id)) return false;
    if (cat)
    {
        if (!p->IsWithinMeleeRange(enemy) || p->GetComboPoints(enemy) >= 4) return false;
    }
    else if (p->GetShapeshiftForm() != FORM_NONE || p->isMoving() || p->IsWithinMeleeRange(enemy)
        || p->GetPower(POWER_MANA) < FieldDruid::Mana(p, spell) + FieldDruid::Reserve(p, false)
        || (fight.victim == enemy->GetGUID() && fight.outgoing > 0.f
            && enemy->GetHealth() <= fight.outgoing * (1.f + spell->CalcCastTime(p) / 1000.f))) return false;
    if (!FieldOffense::Try(p, ai, enemy, first)) return false;
    Record(p, "b5_request", state.serial, spell->Id, state.elapsed, enemy->GetGUID().GetCounter(),
           first, nullptr, "b5");
    return true;
}
}
