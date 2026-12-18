#pragma once
#define BUDDY_CAMPAIGN
#include "AllSpellScript.h"
#include "CombatRead.h"
#include "SpellAuraEffects.h"

namespace BuddyHardcore
{
#include "LabRisk.h"
#include "FieldRotation.h"
#include "FieldOffense.h"

class CampaignSpells : public AllSpellScript
{
public:
    CampaignSpells() : AllSpellScript("BuddyCampaignSpells", {ALLSPELLHOOK_ON_CAST, ALLSPELLHOOK_ON_CAST_CANCEL}) {}

    void OnSpellCast(Spell* spell, Unit* caster, SpellInfo const* info, bool) override
    {
        DruidCasterReleased(spell, caster);
        auto* p = caster ? caster->ToPlayer() : nullptr;
        if (p && Find(p) && p->IsInCombat() && !spell->IsTriggered())
            Record(p, "campaign_cast", info->Id, uint32(p->GetShapeshiftForm()), p->GetHealth());
    }

    void OnSpellCastCancel(Spell* spell, Unit* caster, SpellInfo const*, bool bySelf) override
    {
        DruidCasterCancelled(spell, caster, bySelf);
    }
};
}
