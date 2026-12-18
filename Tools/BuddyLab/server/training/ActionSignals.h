#pragma once

// Included inside BuddyHardcore after the training helpers.
namespace ActionSignals
{
inline bool CanStartSpell(Player* p, SpellInfo const* spell)
{
    return Druid::Ready(p, spell) && spell->CheckShapeshift(p->GetShapeshiftForm()) == SPELL_CAST_OK
        && (spell->PreventionType != SPELL_PREVENTION_TYPE_SILENCE || !p->HasUnitFlag(UNIT_FLAG_SILENCED))
        && (spell->PreventionType != SPELL_PREVENTION_TYPE_PACIFY || !p->HasUnitFlag(UNIT_FLAG_PACIFIED))
        && (!p->isMoving() || !(spell->InterruptFlags & SPELL_INTERRUPT_FLAG_MOVEMENT) || !spell->CalcCastTime(p))
        && (!spell->HasAttribute(SPELL_ATTR0_ONLY_OUTDOORS) || p->IsOutdoors());
}

inline bool RootTarget(Player* p, Unit* enemy, SpellInfo const* root)
{
    return !enemy->IsNonMeleeSpellCast(false) && !enemy->HasBreakableByDamageCrowdControlAura()
        && !enemy->HasAuraType(SPELL_AURA_MOD_ROOT) && !enemy->IsImmunedToSpell(root)
        && !enemy->HasAuraTypeWithCaster(SPELL_AURA_PERIODIC_DAMAGE, p->GetGUID())
        && !enemy->HasAuraTypeWithCaster(SPELL_AURA_PERIODIC_DAMAGE_PERCENT, p->GetGUID())
        && p->IsWithinDistInMap(enemy, p->GetSpellMaxRangeForTarget(enemy, root));
}

inline bool ControlTarget(Player* p, Unit* enemy, SpellInfo const* control, Spell* cast, bool bash)
{
    if (enemy->HasAuraType(SPELL_AURA_MOD_STUN) || enemy->HasBreakableByDamageCrowdControlAura()
        || enemy->IsImmunedToSpell(control))
        return false;
    bool inReach = bash ? p->IsWithinMeleeRange(enemy) && p->HasInArc(float(M_PI), enemy)
                        : p->GetExactDist(enemy->GetPosition()) <= 7.5f;
    return inReach && (!cast || cast->GetCastTimeRemaining() > int32(control->CalcCastTime(p)) + (bash ? 100 : 150));
}

inline bool HealingPotion(Player* p)
{
    // Count only the training potion ranks usable without dropping form.
    if (p->GetLastPotionId() || p->GetShapeshiftForm() != FORM_NONE)
        return false;
    auto* history = p->GetSpellHistory();
    for (auto const& supply : EliteSupplies::Catalog)
    {
        if (supply.kind != EliteSupplies::Kind::Potion)
            continue;
        auto* item = p->GetItemByEntry(supply.item);
        auto const* spell = item ? sSpellMgr->GetSpellInfo(supply.spell) : nullptr;
        if (spell && p->CanUseItem(item) == EQUIP_ERR_OK && history->IsReady(spell, supply.item)
            && p->CanExecutePendingSpellCastRequest(spell, supply.item))
            return true;
    }
    return false;
}

template<class Enemies>
std::array<double, 8> Resources(Player* p, Enemies const& units, uint32 n)
{
    auto const* heal = Druid::Learned(p, FieldDruid::Rejuvenation);
    auto const* root = Druid::Learned(p, RootTrial::EntanglingRoots);
    bool const bash = Druid::InBear(p);
    auto const* control = Druid::Learned(p, bash ? Druid::Bash : Druid::WarStomp);
    bool const canAct = !p->IsNonMeleeSpellCast(false) && !p->HasUnitState(UNIT_STATE_LOST_CONTROL) && !p->IsInFlight();
    bool const canRoot = canAct && CanStartSpell(p, root);
    // Availability approximates the native gates without invoking cast checks or inspecting other units.
    bool const canControl = canAct && (bash || p->GetShapeshiftForm() == FORM_NONE) && CanStartSpell(p, control);
    bool const canHeal = canAct && CanStartSpell(p, heal) && !p->HasAura(heal->Id, p->GetGUID());
    double const healReserve = heal ? double(p->GetPower(POWER_MANA))
        / std::max(1, heal->CalcPowerCost(p, heal->GetSchoolMask())) : 0.0;
    bool rootTarget = false, controlTarget = false;
    double hostileCasts = 0.0, rooted = 0.0;
    for (uint32 i = 0; i < n; ++i)
    {
        auto* enemy = units[i];
        auto* cast = Druid::HostileCast(p, enemy);
        hostileCasts += bool(cast);
        if (!enemy || !enemy->IsAlive() || !p->IsValidAttackTarget(enemy))
            continue;
        bool const engaged = p->getAttackers().contains(enemy) || enemy->GetVictim() == p;
        if (engaged ? enemy->HasAuraType(SPELL_AURA_MOD_ROOT)
                    : enemy->HasAuraTypeWithCaster(SPELL_AURA_MOD_ROOT, p->GetGUID()))
            ++rooted;
        if ((!engaged && !cast) || !p->IsWithinLOSInMap(enemy))
            continue;
        rootTarget |= canRoot && RootTarget(p, enemy, root);
        controlTarget |= canControl && ControlTarget(p, enemy, control, cast, bash);
    }
    return {double(canHeal), healReserve, double(rootTarget), double(controlTarget), hostileCasts,
            double(canAct && HealingPotion(p)), rooted, double(p->HasAuraType(SPELL_AURA_PERIODIC_HEAL))};
}
}
