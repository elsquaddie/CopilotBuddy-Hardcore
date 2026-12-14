#pragma once
#include "Hardcore.h"
#include "CellImpl.h"
#include "Creature.h"
#include "GameObject.h"
#include "GridNotifiersImpl.h"
#include "MotionMaster.h"
#include "ObjectMgr.h"
#include "PathGenerator.h"
#include "SpellMgr.h"
#include "Trainer.h"
#include <list>

namespace BuddyHardcore
{
// Only learn primary gathering professions on a fresh character. Respect the
// existing two slots and leave the profession limit to the trainer.
inline bool Relevant(Player* p, Trainer::Spell const& lesson)
{
    if (lesson.ReqSkillLine)
        return IsProfessionSkill(lesson.ReqSkillLine) && p->HasSkill(lesson.ReqSkillLine);
    auto* info = sSpellMgr->GetSpellInfo(lesson.SpellId);
    if (!info)
        return false;
    for (auto const& effect : info->Effects)
    {
        if (effect.Effect != SPELL_EFFECT_LEARN_SPELL)
            continue;
        auto bounds = sSpellMgr->GetSkillLineAbilityMapBounds(effect.TriggerSpell);
        for (auto it = bounds.first; it != bounds.second; ++it)
        {
            auto skill = it->second->SkillLine;
            if (skill == SKILL_FIRST_AID || skill == SKILL_COOKING || skill == SKILL_FISHING)
                return true;
            if ((skill == SKILL_HERBALISM || skill == SKILL_SKINNING || skill == SKILL_MINING)
                && p->GetFreePrimaryProfessionPoints())
                return true;
        }
    }
    return false;
}

inline uint32 TrainerLesson(Player* p, uint32 entry, bool affordableOnly)
{
    auto* trainer = sObjectMgr->GetTrainer(entry);
    if (!trainer || !trainer->IsTrainerValidForPlayer(p))
        return 0;
    bool job = trainer->GetTrainerType() == Trainer::Type::Tradeskill;
    if (!job && trainer->GetTrainerType() != Trainer::Type::Class)
        return 0;
    for (auto const& lesson : trainer->GetSpells())
        if ((!affordableOnly || lesson.MoneyCost <= p->GetMoney()) && (!job || Relevant(p, lesson))
            && p->IsSpellFitByClassAndRace(lesson.SpellId) && trainer->CanTeachSpell(p, &lesson))
            return lesson.SpellId;
    return 0;
}

inline uint32 AvailableLesson(Player* p, Creature* npc)
{
    if (!npc->HasNpcFlag(UNIT_NPC_FLAG_TRAINER) || !npc->IsFriendlyTo(p))
        return 0;
    return TrainerLesson(p, npc->GetEntry(), true);
}

inline bool Teach(Player* p, Creature* npc, uint32 id)
{
    if (!p->GetNPCIfCanInteractWith(npc->GetGUID(), UNIT_NPC_FLAG_TRAINER))
        return false;
    auto* trainer = sObjectMgr->GetTrainer(npc->GetEntry());
    uint32 money = p->GetMoney();
    trainer->TeachSpell(npc, p, id);
    if (!p->HasSpell(id) && p->GetMoney() == money)
        return false;
    Record(p, "lesson", id, money, p->GetMoney());
    return true;
}

inline bool Approach(Player* p, WorldObject* target, std::list<Creature*> const& near)
{
    if (p->IsWithinDistInMap(target, 2.f) || !p->IsWithinLOSInMap(target))
        return false;
    float x, y, z;
    target->GetContactPoint(p, x, y, z, 1.f);
    PathGenerator path(p);
    if (!path.CalculatePath(x, y, z, false) || path.GetPathType() != PATHFIND_NORMAL
        || path.getPathLength() > 33.f || path.GetPath().size() < 2)
        return false;
    for (Creature* mob : near)
    {
        if (!mob->IsHostileTo(p))
            continue;
        float risk = mob->GetAggroRange(p) + 4.f;
        for (auto const& pos : path.GetPath())
            if (mob->GetDistance(pos.x, pos.y, pos.z) <= risk)
                return false;
    }
    p->GetMotionMaster()->MovePoint(0, x, y, z, FORCED_MOVEMENT_NONE, 0.f, p->GetOrientation(), true, false);
    Record(p, "approach", target->GetEntry());
    return true;
}

inline GameObject* FindStation(Player* p, uint32 focus)
{
    GameObject* found = nullptr;
    auto filter = [p, focus](GameObject* go) {
        return go->isSpawned() && go->GetGOInfo()->type == GAMEOBJECT_TYPE_SPELL_FOCUS
            && go->GetGOInfo()->spellFocus.focusId == focus && p->IsWithinDistInMap(go, 25.f);
    };
    Acore::GameObjectSearcher<decltype(filter)> search(p, found, filter);
    Cell::VisitObjects(p, search, 25.0f);
    return found;
}
}
