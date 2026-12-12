#pragma once
#include "Defense.h"
#include "Retreat.h"
#include "Supplies.h"
#include "DBCStores.h"
#include "Item.h"
#include "QuestDef.h"
#include "SpellHistory.h"
#include <algorithm>
#include <list>

extern "C" void LabCombatStep(bool urgent) noexcept;

namespace BuddyHardcore
{
struct Work
{
    uint32 next = 0;
    uint32 active = 0;
    uint32 held = 0;
    uint32 retry = 0;
    uint32 skip = 0;
    uint32 travel = 0;
    uint32 revisit = 0;
    uint32 fire = 0;
    uint32 diagnostic = 0;
    uint32 output = 0;
    uint32 inventory = 0;
    uint32 settle = 0;
    bool initialized = false;
};

// Preserve inherited points. The stock factory wrote level*5 into both
// current and maximum; restore the *ceiling* for already learned ranks.
inline void RestoreCaps(Player* p)
{
    for (uint32 id = 1; id < sSkillLineStore.GetNumRows(); ++id)
    {
        if (!IsProfessionSkill(id) || !p->HasSkill(id))
            continue;
        uint16 value = p->GetPureSkillValue(id);
        uint16 prior = p->GetPureMaxSkillValue(id);
        uint16 step = p->GetSkillStep(id);
        uint16 cap = std::min<uint16>(150, 75 * std::max<uint16>(1, step));
        if (value && prior < cap)
        {
            p->SetSkill(id, std::max<uint16>(1, step), value, cap);
            Record(p, "capacity", id, prior, cap);
        }
    }
}

inline bool Materials(Player* p, SpellInfo const* spell)
{
    bool consumes = false;
    for (size_t i = 0; i < spell->Reagent.size(); ++i)
    {
        if (spell->Reagent[i] <= 0 || !spell->ReagentCount[i])
            continue;
        uint32 id = spell->Reagent[i];
        if (!p->HasItemCount(id, spell->ReagentCount[i]) || QuestSupply(p, id))
            return false;
        consumes = true;
    }
    for (auto tool : spell->Totem)
        if (tool && !p->HasItemCount(tool))
            return false;
    for (auto category : spell->TotemCategory)
        if (category && !p->HasItemTotemCategory(category))
            return false;
    return consumes;
}

inline bool AtStation(Player* p, uint32 focus)
{
    if (!focus)
        return true;
    GameObject* found = nullptr;
    Acore::GameObjectFocusCheck check(p, focus);
    Acore::GameObjectSearcher<Acore::GameObjectFocusCheck> search(p, found, check);
    // Match the core's spell focus check, including the object's own radius.
    Cell::VisitObjects(p, search, p->GetVisibilityRange());
    return found != nullptr;
}

inline uint32 Profession(Player* p, uint32 spell)
{
    auto bounds = sSpellMgr->GetSkillLineAbilityMapBounds(spell);
    for (auto i = bounds.first; i != bounds.second; ++i)
    {
        auto row = i->second;
        uint32 skill = row->SkillLine;
        if (!IsProfessionSkill(skill))
            continue;
        uint16 value = p->GetPureSkillValue(skill);
        if (value && value >= row->MinSkillLineRank && value < p->GetPureMaxSkillValue(skill)
            && value < row->TrivialSkillLineRankHigh)
            return skill;
    }
    return 0;
}

struct Choice
{
    uint32 spell = 0;
    uint32 skill = 0;
    int score = -1;
    uint32 focus = 0;
    uint32 output = 0;
};

inline Choice Plan(Player* p, uint32 skip)
{
    Choice best;
    for (auto const& pair : p->GetSpellMap())
    {
        uint32 id = pair.first;
        if (id == skip || !p->HasSpell(id))
            continue;
        auto info = sSpellMgr->GetSpellInfo(id);
        if (!info || info->IsPassive())
            continue;
        uint32 skill = Profession(p, id);
        if (!skill || !Materials(p, info))
            continue;
        for (auto const& effect : info->Effects)
        {
            if (effect.Effect != SPELL_EFFECT_CREATE_ITEM || !effect.ItemType)
                continue;
            ItemPosCountVec slots;
            if (p->CanStoreNewItem(NULL_BAG, NULL_SLOT, slots, effect.ItemType, 1) != EQUIP_ERR_OK)
                continue;
            int score = (skill == SKILL_COOKING ? 200 : skill == SKILL_FIRST_AID ? 150 : 100)
                        - std::min<uint32>(50, p->GetItemCount(effect.ItemType));
            uint32 focus = AtStation(p, info->RequiresSpellFocus) ? 0 : info->RequiresSpellFocus;
            if (focus)
                score -= 70;
            if (score > best.score || (score == best.score && id < best.spell))
                best = {id, skill, score, focus, effect.ItemType};
        }
    }
    return best;
}

inline bool TryWork(Player* p, Work& w)
{
    std::list<Creature*> near;
    auto check = [p](Creature* c) { return c->IsAlive() && p->IsWithinDistInMap(c, 53.f); };
    Acore::CreatureListSearcher<decltype(check)> search(p, near, check);
    Cell::VisitObjects(p, search, 53.f);
    for (Creature* c : near)
        if (c->IsHostileTo(p) && c->IsWithinDistInMap(p, c->GetAggroRange(p) + 3.f) && p->IsWithinLOSInMap(c))
            return false;
    Creature* teacher = nullptr;
    for (Creature* c : near)
    {
        if (!p->IsWithinDistInMap(c, 25.f))
            continue;
        if (uint32 lesson = AvailableLesson(p, c))
        {
            if (Teach(p, c, lesson))
            {
                w.next = 500;
                return true;
            }
            if (!teacher || p->GetDistance(c) < p->GetDistance(teacher))
                teacher = c;
        }
    }

    Choice choice = Plan(p, w.retry ? w.skip : 0);
    if (!w.diagnostic)
    {
        Record(p, "work_check", choice.spell, choice.skill, choice.focus);
        w.diagnostic = 60000;
    }
    if ((!choice.spell || choice.focus) && !w.revisit)
    {
        WorldObject* target = choice.focus ? FindStation(p, choice.focus) : nullptr;
        if (!target)
            target = teacher;
        if (target && Approach(p, target, near))
        {
            w.travel = 8000;
            w.revisit = 24000;
            return true;
        }
    }
    if (!choice.spell)
        return false;
    if (choice.focus)
    {
        // The general campfire ability still needs a valid outdoor site and cooldown.
        constexpr uint32 Campfire = 818;
        if (choice.skill != SKILL_COOKING || w.fire || !p->HasSpell(Campfire))
            return false;
        w.fire = p->GetSpellHistory()->GetRemainingCooldown(Campfire);
        if (w.fire)
            return false;
        w.fire = 10000;
        choice.spell = Campfire;
    }
    if (p->isMoving())
        p->StopMoving();
    w.output = choice.focus ? 0 : choice.output;
    w.inventory = w.output ? p->GetItemCount(w.output) : 0;
    auto result = p->CastSpell(p, choice.spell, false);
    if (result != SPELL_CAST_OK)
    {
        w.skip = choice.spell;
        w.retry = 30000;
        Record(p, "rejected", choice.spell, choice.skill, uint32(result));
        return false;
    }
    w.active = choice.spell;
    w.held = 0;
    Record(p, choice.focus ? "campfire_start" : "craft_start", choice.spell, choice.skill);
    return true;
}

// An old partial counter is not proof of ongoing progress. Count only
// unoccupied three-second checks. Combat, recovery and crafting take priority.
struct Progress
{
    uint32 quest = 0;
    uint32 items = 0;
    uint32 xp = 0;
    uint32 samples = 0;
    Position anchor;

    void Review(Player* p, PlayerbotAI* ai, Trail& trail)
    {
        auto* task = std::get_if<NewRpgInfo::DoQuest>(&ai->rpgInfo.data);
        if (!task || trail.recovery)
        {
            quest = 0;
            return;
        }
        auto const& log = p->getQuestStatusMap();
        auto it = log.find(task->questId);
        if (it == log.end() || it->second.Status != QUEST_STATUS_INCOMPLETE)
        {
            quest = 0;
            return;
        }
        uint32 count = 0;
        for (auto value : it->second.CreatureOrGOCount)
            count += value;
        for (auto value : it->second.ItemCount)
            count += value;
        uint32 experience = p->GetUInt32Value(PLAYER_XP);
        if (quest != task->questId || items != count || xp != experience || p->GetExactDist(anchor) > 65.f)
        {
            quest = task->questId;
            items = count;
            xp = experience;
            anchor = p->GetPosition();
            samples = 0;
        }
        else if (++samples >= 30)
        {
            trail.Defer(p, ai, false);
            quest = 0;
        }
    }
};

// Keep ownership between casting a fire and the recipe that needs it.
// On combat, immediately release it back to the server's combat engine.
inline bool Tick(Player* p, PlayerbotAI* ai, Member& member, uint32 elapsed)
{
    if (Finished(p, member))
        return true;
    auto& w = Local<Work>(member);
    w.next -= std::min(elapsed, w.next);
    w.retry -= std::min(elapsed, w.retry);
    w.revisit -= std::min(elapsed, w.revisit);
    w.fire -= std::min(elapsed, w.fire);
    w.diagnostic -= std::min(elapsed, w.diagnostic);
    bool fighting = p->IsInCombat() || p->GetVictim() || !p->getAttackers().empty();
    auto& travel = Local<Trail>(member);
    if (fighting || travel.moving || travel.hold)
        LabCombatStep(travel.retreating || travel.hold || p->getAttackers().size() >= 2 || p->GetHealthPct() < 65);
    Protect(p, ai, member, elapsed, fighting);
    bool withdrawing = TravelSafety(p, ai, member, elapsed, fighting);
    if (fighting)
    {
        if (w.active && p->IsNonMeleeSpellCast(false))
            p->InterruptNonMeleeSpells(false, w.active);
        w.active = 0;
        w.travel = 0;
        w.settle = 0;
        w.next = 3000;
        return withdrawing;
    }
    if (withdrawing)
        return true;
    if (w.travel)
    {
        w.travel -= std::min(elapsed, w.travel);
        if (p->isMoving() && w.travel)
            return true;
        w.travel = 0;
        w.next = 0;
    }
    if (w.active)
    {
        w.held += elapsed;
        if (p->IsNonMeleeSpellCast(false) && w.held < 20000)
            return true;
        if (w.output && p->GetItemCount(w.output) <= w.inventory)
        {
            Record(p, "craft_unconfirmed", w.active, w.inventory, p->GetItemCount(w.output));
            w.skip = w.active;
            w.retry = 30000;
        }
        // An ordinary AI tick here can start a long trip during the global
        // cooldown. Keep the local task until its next safe decision.
        w.settle = w.output ? 350 : 1100;
        w.active = 0;
        w.next = 0;
        w.diagnostic = 0;
    }
    if (w.settle)
    {
        w.settle -= std::min(elapsed, w.settle);
        if (w.settle)
            return true;
    }
    if (w.next || p->IsBeingTeleported() || !p->IsInWorld() || p->IsInFlight())
        return false;
    w.next = 3000;
    if (!w.initialized)
    {
        RestoreCaps(p);
        w.initialized = true;
        Record(p, "start");
    }
    if (p->GetHealthPct() < 85 || p->IsNonMeleeSpellCast(false) || p->IsMounted() || p->IsInWater())
        return false;
    auto& trip = Local<Journey>(member);
    if (Restock(p, ai, trip, w.next))
    {
        if (p->isMoving())
            w.travel = 6000;
        return true;
    }
    if (trip.vendor)
        return false;
    if (TryWork(p, w))
        return true;
    Local<Progress>(member).Review(p, ai, Local<Trail>(member));
    // A new quest can arrive while the bot is in a long random walk. Only
    // shorten that idle walk, never interrupt a quest, recovery or a detour.
    auto& rpg = ai->rpgInfo;
    bool wandering = std::holds_alternative<NewRpgInfo::WanderRandom>(rpg.data)
        || std::holds_alternative<NewRpgInfo::WanderNpc>(rpg.data);
    if (wandering && rpg.HasStatusPersisted(30000u) && !p->getQuestStatusMap().empty()
        && (!rpg.questGiver || GetMSTimeDiffToNow(rpg.questGiverLastTry) > 10000u)
        && !Local<Trail>(member).recovery)
    {
        rpg.ChangeToIdle();
        Record(p, "review_journal");
    }
    return false;
}
}
