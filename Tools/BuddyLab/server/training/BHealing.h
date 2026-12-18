#pragma once
// Included inside FieldDruid, only for the training world.
inline uint32 Mana(Player* p, SpellInfo const* spell)
{
    return spell ? uint32(std::max<int32>(0, spell->CalcPowerCost(p, spell->GetSchoolMask()))) : 0;
}

inline uint32 ReturnCost(Player* p)
{
    uint32 form = Druid::InBear(p) ? Druid::Bear :
        p->GetShapeshiftForm() == FORM_CAT ? Druid::Cat :
        p->GetShapeshiftForm() == FORM_TRAVEL ? Druid::Travel : 0;
    return form ? Mana(p, Druid::Learned(p, form)) : 0;
}

inline uint32 Reserve(Player* p, bool multiple)
{
    return Mana(p, Druid::Learned(p, BHealing::Touch)) + ReturnCost(p)
        + (multiple ? Mana(p, Druid::Learned(p, Roots)) : 0u);
}

inline bool AdaptiveHeal(Player* p, PlayerbotAI* ai, Rotation& state, float loss, uint32 protection)
{
    if (state.heal.spell || state.healRetry || p->GetHealthPct() > 82.f) return false;
    auto hp = p->GetHealthPct();
    bool multiple = p->getAttackers().size() > 1;
    if (B5::Active() && !multiple && hp > 72.f && hp - 3.f * loss > 70.f)
        if (auto* owner = Find(p); owner && B5::Conserve(Local<BattleMode::Assignment>(*owner).search)
            && !p->HasAura(69369))
            return false;
    bool exposed = false;
    for (auto* enemy : p->getAttackers())
        exposed |= Druid::HostileCast(p, enemy) != nullptr;
    auto* proc = p->GetAura(69369);
    bool instant = proc && proc->GetDuration() > 500;
    bool crisis = hp <= 53.f || hp - 3.f * loss <= 40.f;
    uint32 reserve = crisis ? 0 : Reserve(p, multiple);
    bool release = p->GetShapeshiftForm() != FORM_NONE && p->GetShapeshiftForm() != FORM_TREE;
    auto viable = [&](uint32 first) -> SpellInfo const* {
        // Highest usable learned rank, not a level-derived ability or an assumed proc.
        SpellInfo const* best = nullptr;
        for (auto id = first; id; id = sSpellMgr->GetNextSpellInChain(id))
        {
            auto* spell = sSpellMgr->GetSpellInfo(id);
            if (!p->HasSpell(id) || !Druid::Ready(p, spell)
                || Mana(p, spell) + reserve > p->GetPower(POWER_MANA)) continue;
            uint32 ms = spell->CalcCastTime(p);
            if (first != BHealing::Hot && !ms && proc && !instant) continue;
            if (release && hp - loss * (.65f + ms / 1000.f) < 23.f) continue;
            if (BHealing::Safe(hp, loss, ms, protection, p->isMoving(), exposed))
                best = spell;
        }
        return best;
    };
    auto* touch = viable(BHealing::Touch);
    auto* regrow = viable(Regrowth);
    auto* rejuvenate = viable(Rejuvenation);
    auto choice = BHealing::Choose(hp, loss, p->GetAuraOfRankedSpell(Rejuvenation, p->GetGUID()),
        p->GetAuraOfRankedSpell(Regrowth, p->GetGUID()), touch, regrow, rejuvenate,
        instant && touch && !touch->CalcCastTime(p));
    if (choice == BHealing::None) return false;
    auto* spell = choice == BHealing::Touch ? touch : choice == BHealing::Regrowth ? regrow : rejuvenate;
    if (!spell) return false;
    if (release)
    {
        Log(p, "b2_release_form", spell->Id, p, uint32(p->GetShapeshiftForm()), ReturnCost(p));
        ai->RemoveShapeshift();
        state.healRetry = 150;
        return true; // Re-evaluate spell, cost, pressure and proc after the change.
    }
    uint32 cast = spell->CalcCastTime(p);
    Log(p, "b2_heal_plan", spell->Id, p, Mana(p, spell), reserve);
    if (proc) Log(p, "b2_proc_seen", spell->Id, p, uint32(std::max(0, proc->GetDuration())), cast);
    state.charge = {spell->Id, uint32(p->GetPower(POWER_MANA)), false};
    state.heal = {p->GetGUID(), spell->Id, cast + 1400};
    state.direct = choice == BHealing::Touch;
    if (spell->CheckShapeshift(p->GetShapeshiftForm()) != SPELL_CAST_OK ||
        !ai->CanCastSpell(spell->Id, p) || !ai->CastSpell(spell->Id, p))
    {
        Log(p, "b2_heal_refused", spell->Id, p);
        state.heal = {};
        state.charge.Cancel(spell->Id);
        state.direct = false;
        state.healRetry = 300;
        return false;
    }
    Log(p, "b2_heal_request", spell->Id, p, p->GetHealth(), cast);
    return true;
}
