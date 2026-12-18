#pragma once
#include "Defense.h"
#include "Retreat.h"
#include "Supplies.h"
#include "Recovery.h"
#include "QuestStrategy.h"
#include "CampaignCombat.h"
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
    uint32 nextSchool = 0;
    uint32 nextSupply = 0;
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

// Keep room for a quest reward. An existing stack can still be topped up
// when inventory is tight. Count all ranks so switching recipes cannot
// turn another stack of materials into an unusable stockpile.
inline bool UsefulCraft(Player* p, uint32 output, uint32 skill)
{
    auto const* proto = sObjectMgr->GetItemTemplate(output);
    if (!proto)
        return false;
    uint32 held = p->GetItemCount(output);
    uint32 stack = std::max<uint32>(1, proto->GetMaxStackSize());
    if (NormalSpace(p) <= 2 && !(held % stack))
        return false;
    bool food = skill == SKILL_COOKING && MealCategory(*proto) == SPELL_CATEGORY_FOOD;
    bool bandage = skill == SKILL_FIRST_AID && Bandage(*proto);
    if (!food && !bandage)
        return held < stack;
    bool bonus = food && !PlainFood(*proto);
    uint32 portions = 0;
    FindCarried(p, [&](Item* item) {
        auto const& other = *item->GetTemplate();
        if (bandage ? Bandage(other) : MealCategory(other) == SPELL_CATEGORY_FOOD && (!bonus || !PlainFood(other)))
            portions += item->GetCount();
        return false;
    });
    return portions < (bandage ? BandageReserve : bonus ? stack : FoodReserve);
}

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
            if (!UsefulCraft(p, effect.ItemType, skill)
                || p->CanStoreNewItem(NULL_BAG, NULL_SLOT, slots, effect.ItemType, 1) != EQUIP_ERR_OK)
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

inline uint32 IntroSkill(Player* p, Creature* teacher)
{
    uint32 id = AvailableLesson(p, teacher);
    auto* spell = id ? sSpellMgr->GetSpellInfo(id) : nullptr;
    if (!spell)
        return 0;
    for (auto const& effect : spell->Effects)
    {
        if (effect.Effect != SPELL_EFFECT_LEARN_SPELL)
            continue;
        auto bounds = sSpellMgr->GetSkillLineAbilityMapBounds(effect.TriggerSpell);
        for (auto it = bounds.first; it != bounds.second; ++it)
        {
            uint32 skill = it->second->SkillLine;
            if (!p->HasSkill(skill) && (skill == SKILL_COOKING || skill == SKILL_FIRST_AID || skill == SKILL_FISHING))
                return skill;
        }
    }
    return 0;
}

// Scan a settlement only when actually visiting its services. Ordinary
// field travel never pays for this scan. Teach() still requires contact.
inline bool VisitSchool(Player* p, Work& w, Neighbors const& nearby)
{
    if (w.nextSchool || !Healthy(p))
        return false;
    bool camp = std::any_of(nearby.begin(), nearby.end(), [p](Creature* c) {
        return c->IsFriendlyTo(p) && p->IsWithinDistInMap(c, 24.f) &&
            (c->HasNpcFlag(UNIT_NPC_FLAG_VENDOR) || c->HasNpcFlag(UNIT_NPC_FLAG_INNKEEPER)
             || c->HasNpcFlag(UNIT_NPC_FLAG_TRAINER));
    });
    if (!camp)
        return false;
    w.nextSchool = 90000;
    Neighbors teachers;
    auto check = [p](Creature* c) {
        return c->IsAlive() && c->HasNpcFlag(UNIT_NPC_FLAG_TRAINER) && c->IsFriendlyTo(p)
            && p->IsWithinDistInMap(c, 170.f) && !p->IsWithinDistInMap(c, 4.f);
    };
    Acore::CreatureListSearcher<decltype(check)> scan(p, teachers, check);
    Cell::VisitObjects(p, scan, 170.f);
    Creature* target = nullptr;
    float best = FLT_MAX;
    uint32 skill = 0;
    for (auto* npc : teachers)
    {
        auto* trainer = sObjectMgr->GetTrainer(npc->GetEntry());
        bool classLesson = trainer && trainer->GetTrainerType() == Trainer::Type::Class;
        uint32 offered = classLesson ? AvailableLesson(p, npc) : IntroSkill(p, npc);
        if (offered)
        {
            float cost = p->GetExactDist(npc) + (classLesson ? 0.f : offered == SKILL_COOKING ? 170.f : 340.f);
            if (cost < best)
            {
                target = npc;
                best = cost;
                skill = offered;
            }
        }
    }
    if (!target)
        return false;
    Movement::PointsArray path{LocationOf(p)};
    if (!AppendLeg(p, path, LocationOf(target)) || path.size() < 2 || Additional(p, Watch(p, 205.f), path))
        return false;
    float distance = 0;
    for (size_t i = 1; i < path.size(); ++i)
    {
        distance += std::sqrt((path[i] - path[i-1]).squaredLength());
        if (distance > 190.f || Crossing(p, path[i-1], path[i]) > .5f)
            return false;
    }
    auto& travel = Local<Trail>(*Find(p));
    travel.moving = 36000;
    travel.check = 200;
    p->GetMotionMaster()->MoveSplinePath(&path);
    Record(p, skill == SKILL_COOKING || skill == SKILL_FIRST_AID || skill == SKILL_FISHING
        ? "school_path" : "class_school_path", target->GetEntry(), skill, uint32(distance));
    return true;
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

    if (!w.nextSupply)
    {
        w.nextSupply = 20000;
        for (auto* vendor : near)
        {
            if (!vendor->IsFriendlyTo(p) || !vendor->HasNpcFlag(UNIT_NPC_FLAG_VENDOR)
                || !p->IsWithinDistInMap(vendor, INTERACTION_DISTANCE))
                continue;
            // Use an existing stop even with plenty of free space. A failed
            // charge or stale dialog must not trigger an immediate retry.
            if (!(vendor->GetCreatureTemplate()->flags_extra & CREATURE_FLAG_EXTRA_NO_SELL_VENDOR)
                && p->GetNPCIfCanInteractWith(vendor->GetGUID(), UNIT_NPC_FLAG_VENDOR))
                if (auto* spare = FindCarried(p, [p](Item* item) { return SpareArmor(p, item); }))
                {
                    if (SellStack(p, vendor, spare))
                        w.nextSupply = 500;
                    w.next = 500;
                    return true;
                }
            auto needs = CheckSupplies(p);
            if ((needs.food || needs.drink || needs.healing || needs.bag != NULL_SLOT) && BuySupplies(p, vendor, needs))
            {
                w.next = 500;
                return true;
            }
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
        return VisitSchool(p, w, near);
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
    uint32 samples = 0;
    Position anchor;

    void Review(Player* p, PlayerbotAI* ai, Trail& trail)
    {
        auto* task = std::get_if<NewRpgInfo::DoQuest>(&ai->rpgInfo.data);
        if (!task || trail.recovery || (!task->lastReachPOI && task->pos != WorldPosition()
                                        && p->GetExactDist(task->pos) > 15.f))
        {
            quest = 0;
            return;
        }
        auto const& log = p->getQuestStatusMap();
        auto it = log.find(task->questId);
        if (it == log.end() || (it->second.Status != QUEST_STATUS_INCOMPLETE && it->second.Status != QUEST_STATUS_COMPLETE))
        {
            quest = 0;
            return;
        }
        uint32 count = 0;
        for (auto value : it->second.CreatureOrGOCount)
            count += value;
        for (auto value : it->second.ItemCount)
            count += value;
        if (quest != task->questId || items != count || p->GetExactDist(anchor) > 65.f)
        {
            quest = task->questId;
            items = count;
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

struct EscapeWatch
{
    uint32 serial = 0;
    uint32 quest = 0;
    uint32 age = 0;
    uint32 quiet = 0;
    uint32 peak = 0;
    uint32 map = 0;
    uint32 clearCheck = 0;
    bool pending = false;
    bool wasWithdrawing = false;
    bool initialSeparation = false;
    bool reaggro = false;
    bool initiated = false;
    bool unattributed = false;
    ObjectGuid outbound;

    void Sample(Player* p, PlayerbotAI* ai, char const* event, bool engaged) const
    {
        bool stable = p->IsAlive() && p->IsInWorld() && !p->IsBeingTeleported()
            && !p->IsFalling() && !p->IsInWater() && !p->IsInFlight() && !p->GetTransport();
        bool safe = stable && p->GetMapId() == map && !engaged && Watch(p, 20.f).empty();
        auto* task = std::get_if<NewRpgInfo::DoQuest>(&ai->rpgInfo.data);
        // Bits in order: alive, safe now, separation observed, renewed aggression,
        // observed new attack, original quest resumed, contact without attribution.
        uint32 status = uint32(p->IsAlive()) | (uint32(safe) << 1) | (uint32(initialSeparation) << 2)
            | (uint32(reaggro) << 3) | (uint32(initiated) << 4)
            | (uint32(quest && task && task->questId == quest) << 5) | (uint32(unattributed) << 6);
        Record(p, event, serial, status, p->GetPower(POWER_MANA));
    }

    void Update(Player* p, PlayerbotAI* ai, Trail const& t, uint32 elapsed)
    {
        bool engaged = p->IsInCombat() || !p->getAttackers().empty();
        bool withdrawing = t.retreating || t.escapeFailures;
        bool started = withdrawing && !wasWithdrawing;
        wasWithdrawing = withdrawing;
        if (!pending)
        {
            if (!started || !p->IsAlive())
                return;
            auto* task = std::get_if<NewRpgInfo::DoQuest>(&ai->rpgInfo.data);
            pending = true;
            ++serial;
            quest = task ? task->questId : 0;
            age = quiet = clearCheck = 0;
            peak = t.pursuers.size();
            map = p->GetMapId();
            initialSeparation = reaggro = initiated = unattributed = false;
            outbound = ObjectGuid::Empty;
            Record(p, "escape_observation", serial, quest, p->GetPower(POWER_MANA));
        }
        if (!p->IsAlive() || !p->IsInWorld() || p->GetMapId() != map)
        {
            Sample(p, ai, "escape_observation_ended", engaged);
            pending = false;
            return;
        }
        uint32 attackers = p->getAttackers().size();
        if (attackers > peak)
        {
            Record(p, "escape_additional_attackers", serial, peak, attackers);
            peak = attackers;
        }
        if (!engaged)
        {
            outbound = p->GetVictim() ? p->GetVictim()->GetGUID() : ObjectGuid::Empty;
            quiet = std::min(quiet + elapsed, 1800u);
            clearCheck -= std::min(clearCheck, elapsed);
            if (!initialSeparation && quiet == 1800 && !outbound && !clearCheck)
            {
                clearCheck = 600;
                if (!p->IsFalling() && !p->IsInWater() && !p->IsBeingTeleported() && !p->IsInFlight()
                    && !p->GetTransport() && Watch(p, 20.f).empty())
                {
                    initialSeparation = true;
                    age = 0;
                    Record(p, "escaped", quest, serial, attackers);
                }
            }
        }
        else
        {
            if (quiet)
            {
                bool planned = outbound && p->GetVictim() && p->GetVictim()->GetGUID() == outbound;
                bool received = attackers && !p->GetVictim();
                reaggro |= received;
                initiated |= planned;
                unattributed |= !planned && !received;
                Record(p, planned ? "escape_new_attack" : received ? "escape_reaggro" : "escape_recontact",
                       serial, quiet, attackers);
            }
            quiet = 0;
        }
        if (initialSeparation && age < 10000 && age + elapsed >= 10000)
            Sample(p, ai, "escape_10s", engaged || p->GetVictim());
        age += elapsed;
        if (age >= (initialSeparation ? 30000u : 90000u))
        {
            Sample(p, ai, initialSeparation ? "escape_30s" : "escape_separation_unconfirmed",
                   engaged || p->GetVictim());
            pending = false;
        }
    }
};

// Keep ownership between casting a fire and the recipe that needs it.
// On combat, immediately release it back to the server's combat engine.
inline bool Tick(Player* p, PlayerbotAI* ai, Member& member, uint32 elapsed)
{
    Local<EscapeWatch>(member).Update(p, ai, Local<Trail>(member), elapsed);
    if (Finished(p, member))
        return true;
    auto& w = Local<Work>(member);
    w.next -= std::min(elapsed, w.next);
    w.retry -= std::min(elapsed, w.retry);
    w.revisit -= std::min(elapsed, w.revisit);
    w.fire -= std::min(elapsed, w.fire);
    w.diagnostic -= std::min(elapsed, w.diagnostic);
    w.nextSchool -= std::min(elapsed, w.nextSchool);
    w.nextSupply -= std::min(elapsed, w.nextSupply);
    bool engaged = p->IsInCombat() || !p->getAttackers().empty();
    bool fighting = engaged || p->GetVictim();
    auto& travel = Local<Trail>(member);
    if (engaged || travel.retreating || travel.hold)
        LabCombatStep(travel.retreating || travel.hold || p->getAttackers().size() >= 2 || p->GetHealthPct() < 65);
    if (!fighting && Local<Encounter>(member).fighting)
    {
        ResetFieldRotation(member);
        Local<Druid::CasterAttempt>(member) = {};
    }
    Protect(p, ai, member, elapsed, fighting);
    auto& recovery = Local<Recovery>(member);
    auto& trip = Local<Journey>(member);
    auto home = recovery.home.Wait(p, ai, elapsed, fighting, travel, trip);
    if (home == HomeReturn::Result::Casting)
        return true;
    if (home == HomeReturn::Result::Arrived)
    {
        recovery.previous.emplace(p);
        recovery.Restart(p, trip);
        w.travel = 0;
        w.next = 0;
    }
    // Contested travel, an active retreat and adverse damage projections
    // remain under TravelSafety. Never inherit the stand-to-death trial arm.
    LabRisk::ObserveCombat(p, member, engaged, elapsed,
                           engaged && Local<Encounter>(member).Losing(p),
                           recovery.boxedIn || recovery.failedLegs >= 2 || travel.recycledLegs >= 3);
    if (recovery.CheckExit(p, ai, travel, trip, elapsed, fighting))
        return true;
    bool answered = engaged && !travel.retreating && !travel.hold && !p->IsInWater()
        && !p->IsBeingTeleported() && !Local<Encounter>(member).Losing(p)
        && FieldRotation(p, ai, member, elapsed);
    bool withdrawing = answered || TravelSafety(p, ai, member, elapsed, fighting, true);
    if (trip.vendor && (fighting || withdrawing) && !trip.shopSuspended)
        trip.shopSuspended = std::time(nullptr);
    if (fighting)
    {
        if (w.active && p->IsNonMeleeSpellCast(false))
            p->InterruptNonMeleeSpells(false, w.active);
        w.active = 0;
        w.travel = 0;
        w.settle = 0;
        w.next = 3000;
        return withdrawing || (engaged && !travel.hold && !p->IsInWater() && !p->IsBeingTeleported()
            && FieldOffense::Solo(p, ai, member));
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
    UpdateBagVisit(p, member);
    if (!w.initialized)
    {
        RestoreCaps(p);
        w.initialized = true;
        Record(p, "start");
    }
    if (p->GetHealthPct() < 85 || p->IsNonMeleeSpellCast(false) || p->IsMounted() || p->IsInWater()
        || p->GetLootGUID())
        return false;
    if (EquipCarriedBag(p))
        return true;
    if (!trip.vendor && trip.vendorFailures >= 3 && NormalSpace(p) <= 1
        && std::time(nullptr) - trip.lastVendorFailure < 600
        && recovery.home.Begin(p, ai, 0, trip.vendorFailures))
    {
        trip.vendorFailures = 0;
        return true;
    }
    if (Restock(p, ai, trip, w.next))
    {
        if (p->isMoving())
            w.travel = 6000;
        return true;
    }
    if (trip.vendor)
    {
        // Restock already limits the journey by time and measured distance.
        // Do not cancel a progressing trip because a prior quest was stuck.
        if (std::time(nullptr) - trip.progress < 25)
            return false;
        return recovery.Check(p, ai, travel, trip);
    }
    if (TryWork(p, w))
        return true;
    if (ReviewQuestInteraction(p, ai, member) != InteractionReview::Continue)
        return false;
    if (recovery.Check(p, ai, travel, trip))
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
