#pragma once
// Included inside BuddyHardcore after Training.h. No resource or spell mutation.
class BHealingCosts final : public AllSpellScript
{
public:
    BHealingCosts() : AllSpellScript("BuddyTrainingHealingCosts",
        {ALLSPELLHOOK_ON_CAST, ALLSPELLHOOK_ON_CAST_CANCEL}) {}

    void OnSpellCast(Spell* spell, Unit* caster, SpellInfo const* info, bool) override
    {
        Observe(spell, caster, info, false);
    }

    void OnSpellCastCancel(Spell* spell, Unit* caster, SpellInfo const* info, bool) override
    {
        Observe(spell, caster, info, true);
    }
private:
    static void Observe(Spell* spell, Unit* caster, SpellInfo const* info, bool cancelled)
    {
        auto* p = caster ? caster->ToPlayer() : nullptr;
        if (!p || !info || !spell || spell->IsTriggered() || !BattleMode::Enabled()) return;
        auto* member = Find(p);
        if (!member) return;
        auto& state = Local<MassPractice>(*member);
        auto& trial = Local<PairedTrial::Opening>(*member);
        if (!state.active || trial.serial != state.serial ||
            spell->m_targets.GetUnitTargetGUID() != p->GetGUID()) return;
        auto first = sSpellMgr->GetFirstSpellInChain(info->Id);
        if (first != BHealing::Touch && first != BHealing::Hot && first != BHealing::Regrowth) return;
        auto& rotation = Local<FieldDruid::Rotation>(*member);
        auto& charge = rotation.charge;
        if (cancelled)
        {
            charge.Cancel(info->Id);
            if (rotation.heal.spell == info->Id)
            {
                rotation.heal = {};
                rotation.direct = false;
                rotation.healRetry = 300;
            }
            PairedTrial::Event(p, state, trial, "b2_cancelled", info->Id);
            return;
        }
        // OnSpellCast follows TakePower. Record actual power cost and balance separately.
        auto spent = uint32(std::max<int32>(0, spell->GetPowerCost()));
        PairedTrial::Event(p, state, trial, "b2_cast_cost", info->Id, spent);
        PairedTrial::Event(p, state, trial, "b2_mana_after", info->Id, p->GetPower(POWER_MANA));
        if (!charge.Matches(info->Id, trial.staged)) return;
        bool matched = BHealing::Debit(charge.before, p->GetPower(POWER_MANA), spent);
        PairedTrial::Event(p, state, trial, matched ? "b2_debit_match" : "b2_debit_unresolved", info->Id, charge.before);
        charge.Cancel(info->Id);
    }
};
