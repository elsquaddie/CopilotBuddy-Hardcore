#pragma once
#include "ObjectMgr.h"
#include "Retreat.h"
#include "SmartScriptMgr.h"
#include "SpellInfo.h"
#include "SpellMgr.h"

namespace BuddyHardcore
{
inline SmartAIEventList PracticeCombatScript(Creature const* enemy)
{
    if (enemy->GetCreatureTemplate()->AIName != "SmartAI")
        return {};
    auto script = sSmartScriptMgr->GetScript(-int32(enemy->GetSpawnId()), SMART_SCRIPT_TYPE_CREATURE);
    return script.empty() ? sSmartScriptMgr->GetScript(int32(enemy->GetEntry()), SMART_SCRIPT_TYPE_CREATURE) : script;
}

inline bool IsOpeningCast(SmartScriptHolder const& row)
{
    if (row.action.type != SMART_ACTION_CAST || row.event.event_phase_mask)
        return false;
    switch (row.event.type)
    {
        case SMART_EVENT_UPDATE_IC:
        case SMART_EVENT_UPDATE:
        case SMART_EVENT_AGGRO:
        case SMART_EVENT_RANGE:
            break;
        default:
            return false;
    }
    switch (row.target.type)
    {
        case SMART_TARGET_VICTIM:
        case SMART_TARGET_HOSTILE_RANDOM:
        case SMART_TARGET_HOSTILE_LAST_AGGRO:
        case SMART_TARGET_CLOSEST_ENEMY:
        case SMART_TARGET_THREAT_LIST:
            return true;
        case SMART_TARGET_ACTION_INVOKER:
            return row.event.type == SMART_EVENT_AGGRO;
        default:
            return false;
    }
}

inline float CreatureSpellScale(Creature const* enemy, SpellInfo const& spell, SpellEffectInfo const& effect)
{
    if (effect.RealPointsPerLevel || !spell.SpellLevel || enemy->GetLevel() == spell.SpellLevel
        || !spell.HasAttribute(SPELL_ATTR0_SCALES_WITH_CREATURE_LEVEL))
        return 1.f;
    auto const* triggered = sSpellMgr->GetSpellInfo(effect.TriggerSpell);
    if (triggered && triggered->HasAttribute(SPELL_ATTR0_SCALES_WITH_CREATURE_LEVEL))
        return 1.f;
    auto const* actual = sObjectMgr->GetCreatureBaseStats(enemy->GetLevel(), enemy->getClass());
    auto const* nominal = sObjectMgr->GetCreatureBaseStats(spell.SpellLevel, enemy->getClass());
    auto expansion = enemy->GetCreatureTemplate()->expansion;
    if (!actual || !nominal || nominal->BaseDamage[expansion] <= 0.f)
        return 1.f;
    return actual->BaseDamage[expansion] / nominal->BaseDamage[expansion];
}

inline float SpellOpeningDamage(Creature const* enemy, SpellInfo const& spell)
{
    if (spell.IsPositive())
        return 0.f;
    float damage = 0.f;
    for (auto const& effect : spell.Effects)
    {
        if (effect.Effect != SPELL_EFFECT_SCHOOL_DAMAGE && effect.Effect != SPELL_EFFECT_HEALTH_LEECH)
            continue;
        int32 level = enemy->GetLevel();
        if (spell.MaxLevel && level > int32(spell.MaxLevel))
            level = int32(spell.MaxLevel);
        else if (level < int32(spell.BaseLevel))
            level = int32(spell.BaseLevel);
        level -= int32(std::max(spell.BaseLevel, spell.SpellLevel));
        int32 highDie = effect.DieSides ? std::max(1, int32(effect.DieSides)) : 0;
        float base = effect.BasePoints + highDie + int32(level * effect.RealPointsPerLevel);
        damage += std::max(0.f, base * CreatureSpellScale(enemy, spell, effect));
    }
    return damage;
}

}
