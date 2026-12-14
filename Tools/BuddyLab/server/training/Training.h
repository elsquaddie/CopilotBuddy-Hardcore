#pragma once
#include "CasterTrial.h"
#include "ControlTrial.h"
#include "Defense.h"
#include "Recovery.h"
#include "TrainingField.h"
#include "AiObjectContext.h"
#include "AllSpellScript.h"
#include "AttackAction.h"
#include "CreatureAI.h"
#include "DBCStores.h"
#include "EqualExercise.h"
#include "Item.h"
#include "PlayerbotFactory.h"
#include "SpellAuraEffects.h"
#include "TemporarySummon.h"
#include <cstdio>
#include <optional>
#include <unordered_set>

extern "C" void LabCombatStep(bool urgent) noexcept;

namespace BuddyHardcore
{
enum class Exhaustion : uint32 { None, NoTarget, Recovering, PullRejected, Moving };
enum class ControlArm : uint32 { Baseline = 1, Roots = 2 };
enum class ControlOutcome : uint32 { Kill = 1, CombatEnded, Escape, Death, Interrupted };
enum class ControlSource { Incidental, Directed, Staged, Equal, Mass };
enum class ExerciseMode { Disabled, Invite, Stage, Caster, Equal, Mass };
inline ExerciseMode CurrentExerciseMode();

inline char const* ControlSourceName(ControlSource source)
{
    if (source == ControlSource::Staged)
        return "staged";
    if (source == ControlSource::Equal)
        return "equal_pair";
    if (source == ControlSource::Mass)
        return "mass";
    return source == ControlSource::Directed ? "directed" : "incidental";
}

struct PracticeControl
{
    uint32 sequence = 0;
    ControlArm arm = ControlArm::Baseline;
    ControlSource source = ControlSource::Incidental;
    std::array<ObjectGuid, 2> opponents;
    uint32 kills = 0;
    std::time_t opened = 0;
    bool treatmentStopped = false;

    bool Includes(ObjectGuid guid) const
    {
        return guid == opponents[0] || guid == opponents[1];
    }
};

struct PracticePull
{
    ObjectGuid guid;
    uint32 entry = 0;
    uint32 level = 0;
    uint32 hostiles = 0;
    float distance = 0;
    std::time_t ordered = 0;
    std::time_t progress = 0;
    std::time_t sample = 0;
};

struct Practice
{
    enum class State { Fresh, Ready, Failed };
    State state = State::Fresh;
    ShapeshiftForm form = FORM_NONE;
    bool ranged = false;
    bool engaged = false;
    bool stallRecorded = false;
    bool closing = false;
    bool controlConsidered = false;
    bool exerciseUsed = false;
    ObjectGuid exerciseTarget;
    ControlSource exerciseSource = ControlSource::Incidental;
    uint32 stagedAttempts = 0;
    std::time_t nextStage = 0;
    uint32 exerciseAdmission = 0;
    uint32 exerciseCheck = 0;
    Exhaustion exhaustion = Exhaustion::None;
    uint32 idleAtClose = 0;
    uint32 nextPull = 2500;
    uint32 fights = 0;
    uint32 kills = 0;
    std::time_t started = 0;
    std::time_t lastEngagement = 0;
    PracticePull pull;
    PracticeControl control;
    CasterPractice caster;
    std::unordered_set<ObjectGuid> reportedRisk;
    uint32 equalStage = 0;
    uint32 equalEntry = 0;
    ObjectGuid equalPrimary;
    EqualKind equalKind = EqualKind::Pair;
    std::time_t equalSince = 0;
    std::time_t nextEqual = 0;
    bool equalAdmitted = false;
};

inline uint32 NextControlSequence(Member const& member, ControlSource source, uint32 entry = 0)
{
    // Roster order gives one independently alternating sequence per build and source.
    auto path = std::string(Root) + "control-seq-" + std::to_string(member.index + 1) + "-" + ControlSourceName(source);
    if (entry)
        path += "-" + std::to_string(entry);
    uint32 sequence = 0;
    std::ifstream(path) >> sequence;
    auto pending = path + ".next";
    std::ofstream next(pending);
    next << ++sequence << '\n';
    next.close();
    if (!next || std::rename(pending.c_str(), path.c_str()) != 0)
        return 0;
    return sequence;
}

inline bool BeginPracticeControl(Player* p, PlayerbotAI* ai, Member const& member, Practice& practice, uint32 elapsed)
{
    auto const& attackers = p->getAttackers();
    if (practice.controlConsidered || attackers.size() < 2)
        return false;
    bool pair = attackers.size() == 2;
    Unit* invited = nullptr;
    if (pair && practice.exerciseTarget)
        for (Unit* attacker : attackers)
            if (attacker->GetGUID() == practice.exerciseTarget)
                invited = attacker;
    bool stagingPair = practice.equalStage && practice.exerciseSource == ControlSource::Equal;
    bool originalPrimary = std::any_of(attackers.begin(), attackers.end(), [&practice](Unit* enemy) {
        return enemy->GetGUID() == practice.equalPrimary;
    });
    bool equalPair = stagingPair && invited && originalPrimary;
    if (stagingPair && !equalPair)
    {
        practice.controlConsidered = true;
        return false;
    }
    bool eligible = pair && (equalPair || CanStartControlTrial(p, ai, member));
    if (!eligible && invited && practice.exerciseAdmission && p->GetHealthPct() >= 80.f
        && Local<Encounter>(member).incoming < 3.f && !Local<Trail>(member).retreating
        && !p->isMoving() && !p->IsWithinDistInMap(invited, 14.f))
    {
        practice.exerciseAdmission -= std::min(elapsed, practice.exerciseAdmission);
        return practice.exerciseAdmission != 0;
    }
    practice.controlConsidered = true;
    if (!eligible)
        return false;
    auto source = invited ? practice.exerciseSource : ControlSource::Incidental;
    auto order = NextControlSequence(member, source, equalPair ? practice.equalEntry : 0);
    if (!order)
        return false;
    auto arm = order % 2 ? ControlArm::Baseline : ControlArm::Roots;
    uint32 sequence = equalPair ? 0x90000000u + practice.equalStage :
        source == ControlSource::Staged ? 0x80000000u + order : 2 * order - (invited ? 0 : 1);
    practice.control = {sequence, arm, source, {(*attackers.begin())->GetGUID(), (*std::next(attackers.begin()))->GetGUID()},
                        0, std::time(nullptr), false};
    Record(p, "training_control_begin", sequence, uint32(arm), practice.kills,
           invited ? invited->GetGUID().GetCounter() : 0, 2, nullptr, ControlSourceName(source));
    if (equalPair)
        practice.equalAdmitted = true;
    return false;
}

inline void EndPracticeControl(Player* p, Member const& member, ControlOutcome outcome)
{
    auto& practice = Local<Practice>(member);
    if (outcome == ControlOutcome::Death || outcome == ControlOutcome::Interrupted)
    {
        if (practice.equalStage && !practice.equalAdmitted && !practice.caster.id)
            Record(p, "training_equal_unadmitted", practice.equalStage, uint32(practice.equalKind),
                   outcome == ControlOutcome::Death ? 3 : 4, 0, 0, nullptr, EqualSource(practice.equalKind));
        practice.equalStage = 0;
        EndCasterPractice(p, practice.caster, outcome == ControlOutcome::Death ? CasterOutcome::Death : CasterOutcome::Interrupted);
    }
    auto& control = practice.control;
    if (!control.sequence)
        return;
    Record(p, "training_control_end", control.sequence, uint32(outcome), control.kills,
           0, 0, nullptr, ControlSourceName(control.source));
    control = PracticeControl{};
}

inline void CountPracticeKill(Member const& member, Creature const* killed)
{
    auto& practice = Local<Practice>(member);
    ++practice.kills;
    if (practice.caster.id && practice.caster.target == killed->GetGUID())
        practice.caster.killed = true;
    if (practice.control.sequence && practice.control.Includes(killed->GetGUID()))
        ++practice.control.kills;
}

inline bool OutsideControlPair(Player* p, PracticeControl const& control)
{
    return std::any_of(p->getAttackers().begin(), p->getAttackers().end(), [&control](Unit* enemy) {
        return !control.Includes(enemy->GetGUID());
    });
}

inline ControlStep AdvancePracticeControl(Player* p, PlayerbotAI* ai, Member& member, Practice& practice,
                                          uint32 elapsed)
{
    auto& control = practice.control;
    if (!control.sequence)
        return ControlStep::NormalDefense;
    bool roots = control.arm == ControlArm::Roots;
    if (OutsideControlPair(p, control) || std::time(nullptr) - control.opened >= 45)
    {
        if (roots)
            CancelControlTrial(p, ai, member);
        EndPracticeControl(p, member, ControlOutcome::Interrupted);
        return ControlStep::NormalDefense;
    }
    if (!roots || control.treatmentStopped)
        return ControlStep::NormalDefense;
    auto health = p->GetHealthPct();
    if (health < 60.f || (health <= 80.f && 10.f * Local<Encounter>(member).incoming >= health))
    {
        CancelControlTrial(p, ai, member);
        control.treatmentStopped = true;
        return ControlStep::NormalDefense;
    }
    auto step = ControlTrial(p, ai, member, elapsed, control.source == ControlSource::Equal);
    if (step != ControlStep::NormalDefense || control.source != ControlSource::Equal
        || !practice.exerciseAdmission || health < 85.f || Local<Encounter>(member).incoming >= 2.f
        || Local<Trail>(member).retreating || p->getAttackers().size() != 2)
        return step;
    bool room = std::any_of(p->getAttackers().begin(), p->getAttackers().end(), [p, &practice](Unit* add) {
        return add->GetGUID() == practice.exerciseTarget && !p->IsWithinDistInMap(add, 14.f);
    });
    if (!room)
        return step;
    practice.exerciseAdmission -= std::min(elapsed, practice.exerciseAdmission);
    return practice.exerciseAdmission ? ControlStep::HoldTick : step;
}

inline void FinishPracticeCombat(Player* p, PlayerbotAI* ai, Member& member, Practice& practice, bool escaped)
{
    if (practice.equalStage && !practice.equalAdmitted)
        Record(p, "training_equal_unadmitted", practice.equalStage, uint32(practice.equalKind), 2,
               0, 0, nullptr, EqualSource(practice.equalKind));
    practice.equalStage = 0;
    practice.controlConsidered = false;
    practice.exerciseTarget.Clear();
    EndCasterPractice(p, practice.caster, practice.caster.killed ? CasterOutcome::Kill :
                      escaped ? CasterOutcome::Escape : CasterOutcome::CombatEnded);
    // Drive the helper's normal combat-end reset even if it released roots earlier.
    ControlTrial(p, ai, member, 0);
    auto result = escaped ? ControlOutcome::Escape :
        practice.control.kills ? ControlOutcome::Kill : ControlOutcome::CombatEnded;
    EndPracticeControl(p, member, result);
}

using UnreachablePulls = std::unordered_map<ObjectGuid, std::time_t>;

inline UnreachablePulls& MissedPulls(Member const& member)
{
    // A new druid at this slot inherits terrain observations, never AI state.
    static std::array<UnreachablePulls, Size> failed;
    return failed[member.index];
}

class PracticeSpells : public AllSpellScript
{
public:
    PracticeSpells() : AllSpellScript("BuddyTrainingSpells", {ALLSPELLHOOK_ON_CAST, ALLSPELLHOOK_ON_CAST_CANCEL}) {}

    void OnSpellCast(Spell* spell, Unit* caster, SpellInfo const* info, bool) override
    {
        DruidCasterReleased(spell, caster);
        auto* player = caster ? caster->ToPlayer() : nullptr;
        if (!player || spell->IsTriggered())
            return;
        auto* member = Find(player);
        if (member && Local<Practice>(*member).state == Practice::State::Ready)
            Record(player, "training_cast", info->Id, player->IsInCombat());
    }

    void OnSpellCastCancel(Spell* spell, Unit* caster, SpellInfo const*, bool bySelf) override
    {
        DruidCasterCancelled(spell, caster, bySelf);
    }
};

inline uint32 RequestedPoints(Training::Profile const& profile)
{
    uint32 points = 0;
    for (auto const& [id, ranks] : profile.talents)
        points += ranks;
    return points;
}

inline bool RequestedRanks(Player* p, Training::Profile const& profile)
{
    for (auto const& [id, ranks] : profile.talents)
    {
        auto const* talent = sTalentStore.LookupEntry(id);
        if (!talent || !talent->RankID[ranks - 1] || !p->HasTalent(talent->RankID[ranks - 1], p->GetActiveSpec()))
            return false;
    }
    uint32 budget = profile.level > 9 ? profile.level - 9 : 0;
    return RequestedPoints(profile) <= budget && p->GetFreeTalentPoints() == budget - RequestedPoints(profile);
}

inline bool LearnedForms(Player* p)
{
    return (p->GetLevel() < 10 || p->HasSpell(5487)) && (p->GetLevel() < 20 || p->HasSpell(768));
}

inline void CombatSkills(Player* p)
{
    auto cap = uint16(p->GetLevel() * 5);
    for (auto skill : {SKILL_DEFENSE, SKILL_UNARMED, SKILL_MACES, SKILL_STAVES, SKILL_2H_MACES,
                       SKILL_DAGGERS, SKILL_POLEARMS, SKILL_FIST_WEAPONS})
    {
        uint16 available = CurrentExerciseMode() == ExerciseMode::Mass ? p->GetPureMaxSkillValue(skill) : cap;
        if (available)
            p->SetSkill(skill, p->GetSkillStep(skill), std::min(cap, available), available);
    }
}

inline bool SeedPractice(Player* p, Training::Profile const& profile)
{
    static std::mutex factoryUse;
    std::lock_guard<std::mutex> lock(factoryUse);
    if (p->GetLevel() != 1 || p->GetMapId() != profile.map)
        return false;
    p->SetPlayerFlag(PLAYER_FLAGS_NO_XP_GAIN);
    p->GiveLevel(profile.level);
    p->InitStatsForLevel(true);
    p->InitTalentForLevel();
    PlayerbotFactory factory(p, profile.level, ITEM_QUALITY_UNCOMMON);
    factory.InitClassSpells();
    factory.InitAvailableSpells();
    CombatSkills(p);
    for (auto const& [id, ranks] : profile.talents)
        for (unsigned rank = 0; rank < ranks; ++rank)
            p->LearnTalent(id, rank);
    if (p->GetLevel() != profile.level || !RequestedRanks(p, profile) || !LearnedForms(p))
        return false;
    factory.InitEquipment(false);
    factory.InitFood();
    p->SetFullHealth();
    p->SetPower(POWER_MANA, p->GetMaxPower(POWER_MANA));
    p->SaveToDB(false, false);
    return true;
}

inline uint32 Equipped(Player* p)
{
    uint32 equipped = 0;
    for (uint8 i = EQUIPMENT_SLOT_START; i < EQUIPMENT_SLOT_END; ++i)
        if (p->GetItemByPos(INVENTORY_SLOT_BAG_0, i))
            ++equipped;
    return equipped;
}

inline void ConfigurePractice(Player* p, PlayerbotAI* ai, Training::Role role)
{
    ai->ResetStrategies(false);
    ai->ChangeStrategy("-grind,-new rpg,-rpg,-travel,-move random,-start duel,-duel,-mount,-quest,-gather",
                       BOT_STATE_NON_COMBAT);
    if (role == Training::Role::Bear)
        ai->ChangeStrategy("-cat,-balance,-resto,+bear", BOT_STATE_COMBAT);
    if (role == Training::Role::Cat)
        ai->ChangeStrategy("-bear,-balance,-resto,-pull,-pull back,+cat", BOT_STATE_COMBAT);
    if (PlayerbotAI::IsHeal(p, true))
        ai->ChangeStrategy("+healer dps", BOT_STATE_COMBAT);
}

inline Training::AbilitySnapshot KnownPracticeAbilities(Player* p, PlayerbotAI* ai)
{
    Training::AbilitySnapshot known{};
    auto* context = ai->GetAiObjectContext();
    for (size_t i = 0; i < Training::Abilities.size(); ++i)
    {
        auto const& ability = Training::Abilities[i];
        uint32 rank = ability.name ? context->GetValue<uint32>("spell id", ability.name)->Get() : ability.spell;
        if (rank && p->HasSpell(rank))
            known[i] = rank;
        else if (p->HasSpell(ability.spell))
            known[i] = ability.spell;
    }
    return known;
}

inline bool ReadyPractice(Player* p, PlayerbotAI* ai, Member& member, Practice& practice)
{
    if (practice.state != Practice::State::Fresh)
        return practice.state == Practice::State::Ready;
    if (!p->IsInWorld() || p->IsBeingTeleported())
        return false;
    auto const& profile = Training::Profiles<Size>(Root)[member.index];
    bool correct = p->getRace() == RACE_TAUREN && p->getClass() == CLASS_DRUID;
    if (correct && p->GetLevel() == 1)
        correct = SeedPractice(p, profile);
    if (!correct || p->GetLevel() != profile.level || !RequestedRanks(p, profile) || !LearnedForms(p))
    {
        practice.state = Practice::State::Failed;
        member.setupFailed = true;
        std::ofstream(Training::BlockedPath(Root, member.guid.load())) << "invalid prepared character\n";
        Record(p, "training_setup_failed", profile.level, p->GetFreeTalentPoints(), RequestedPoints(profile));
        return false;
    }
    ConfigurePractice(p, ai, profile.role);
    practice.ranged = profile.role == Training::Role::Caster;
    practice.state = Practice::State::Ready;
    practice.started = std::time(nullptr);
    practice.lastEngagement = practice.started;
    auto abilities = KnownPracticeAbilities(p, ai);
    Record(p, "training_ready", Equipped(p), p->GetFreeTalentPoints(), RequestedPoints(profile), 0, 0, &abilities);
    return true;
}

class PracticeAttack : public AttackAction
{
public:
    explicit PracticeAttack(PlayerbotAI* ai) : AttackAction(ai, "training attack") {}

    bool Pull(Creature* target)
    {
        return Attack(target);
    }
};

inline Creature* PracticeTarget(Player* p, Neighbors const& nearby, UnreachablePulls const& missed, Practice& practice)
{
    bool seekCaster = CurrentExerciseMode() == ExerciseMode::Caster;
    bool equalMode = CurrentExerciseMode() == ExerciseMode::Equal;
    float radius = seekCaster ? 83.f : 60.f;
    Neighbors candidates;
    auto check = [p, &missed, radius, equalMode](Creature* c) {
        return (!equalMode || !c->ToTempSummon()) && !missed.contains(c->GetGUID())
            && c->IsAlive() && !c->isElite() && !c->IsInCombat() && !c->IsCivilian()
            && c->GetLevel() <= p->GetLevel() && c->GetLevel() + 3 >= p->GetLevel()
            && p->IsValidAttackTarget(c) && p->IsWithinDistInMap(c, radius) && p->IsWithinLOSInMap(c);
    };
    Acore::CreatureListSearcher<decltype(check)> scan(p, candidates, check);
    Cell::VisitObjects(p, scan, radius);
    Creature* best = nullptr;
    float score = FLT_MAX;
    for (Creature* target : candidates)
    {
        float cost = p->GetDistance(target) + 12.f * (p->GetLevel() - target->GetLevel());
        if ((!seekCaster && cost >= score) || !SafePull(p, target, nearby))
            continue;
        auto risk = PracticeSpellRisk(target);
        if (risk.Exceeds(p->GetHealth()))
        {
            if (practice.reportedRisk.insert(target->GetGUID()).second)
                Record(p, "training_pull_risk", target->GetEntry(), uint32(risk.largest), uint32(risk.opening),
                       target->GetGUID().GetCounter(), nearby.size());
            continue;
        }
        if (seekCaster && risk.ModerateCaster(p->GetHealth()))
            cost -= 90.f;
        else if (!p->IsWithinDistInMap(target, 60.f))
            continue;
        cost += 22.f * risk.opening / p->GetHealth();
        if (cost < score && ReachablePracticePull(p, target, nearby, practice.ranged))
        {
            best = target;
            score = cost;
        }
    }
    return best;
}

inline bool FinishRound(Player* p, Member& member, Practice& practice, uint32 elapsed)
{
    if (p->isMoving())
    {
        Halt(p);
        practice.nextPull = 0;
        return true;
    }
    member.roundExit = {practice.fights, practice.kills, elapsed, uint32(practice.exhaustion), practice.idleAtClose};
    member.roundEnded = true;
    return true;
}

inline void ClearPracticeTargets(Player* p, PlayerbotAI* ai)
{
    p->AttackStop();
    p->SetSelection(ObjectGuid::Empty);
    auto* context = ai->GetAiObjectContext();
    context->GetValue<Unit*>("current target")->Set(nullptr);
    context->GetValue<Unit*>("old target")->Set(nullptr);
    context->GetValue<ObjectGuid>("pull target")->Set(ObjectGuid::Empty);
    ai->ChangeEngine(BOT_STATE_NON_COMBAT);
    if (!p->IsFalling() && !p->GetTransport() && !p->IsInFlight())
        Halt(p);
}

inline bool MatchesPracticeContact(Player* p, ObjectGuid target)
{
    auto const& attackers = p->getAttackers();
    if (!attackers.empty())
        return std::any_of(attackers.begin(), attackers.end(), [target](Unit* enemy) { return enemy->GetGUID() == target; });
    auto* victim = p->GetVictim();
    return victim && victim->GetGUID() == target;
}

inline void ConfirmPracticeContact(Player* p, Practice& practice)
{
    auto& pull = practice.pull;
    bool selected = MatchesPracticeContact(p, pull.guid);
    Record(p, selected ? "training_contact" : "training_pull_interrupted", pull.entry,
           pull.level, uint32(p->getAttackers().size()), pull.guid.GetCounter(), pull.hostiles);
    pull = PracticePull{};
}

inline void ResumeTravelPull(Player* p, PlayerbotAI* ai, Member const& member, Practice const& practice, Unit* target)
{
    struct Resume
    {
        ObjectGuid guid;
        std::time_t ordered = 0;
    };
    auto const& pull = practice.pull;
    auto& resumed = Local<Resume>(member);
    if ((resumed.guid == pull.guid && resumed.ordered == pull.ordered)
        || p->GetShapeshiftForm() != FORM_TRAVEL || p->isMoving() || !StableRoundGround(p)
        || !p->IsInWorld() || p->IsBeingTeleported() || !p->CanFreeMove()
        || p->HasUnitState(UNIT_STATE_LOST_CONTROL))
        return;
    auto* mob = target->ToCreature();
    if (!mob || mob->IsInCombat() || mob->IsCivilian() || !p->IsWithinDistInMap(mob, 30.f)
        || !p->IsValidAttackTarget(mob) || !p->IsWithinLOSInMap(mob))
        return;
    auto nearby = Watch(p, 85.f);
    if (!SafePull(p, mob, nearby) || PracticeSpellRisk(mob).Exceeds(p->GetHealth())
        || !ReachablePracticePull(p, mob, nearby, practice.ranged))
        return;
    resumed = {pull.guid, pull.ordered};
    ai->RemoveShapeshift();
    bool accepted = false;
    if (p->GetShapeshiftForm() == FORM_NONE)
    {
        ClearPracticeTargets(p, ai);
        accepted = PracticeAttack(ai).Pull(mob);
    }
    Record(p, "training_pull_resume", pull.entry, uint32(p->GetDistance(mob)), uint32(accepted),
           pull.guid.GetCounter(), nearby.size());
}

inline void ObservePracticePull(Player* p, PlayerbotAI* ai, Member const& member, Practice& practice, bool engaged)
{
    auto& pull = practice.pull;
    if (!pull.guid)
        return;
    if (engaged)
    {
        ConfirmPracticeContact(p, practice);
        return;
    }
    auto now = std::time(nullptr);
    if (now < pull.sample)
        return;
    pull.sample = now + 1;
    Unit* target = ai->GetUnit(pull.guid);
    bool available = target && target->IsAlive() && target->IsInWorld() && target->GetMapId() == p->GetMapId();
    if (available && p->GetDistance(target) + 1.5f < pull.distance)
    {
        pull.distance = p->GetDistance(target);
        pull.progress = now;
    }
    if (available && now - pull.ordered < 45 && now - pull.progress < 16)
    {
        if (now - pull.progress >= 6 && now - pull.ordered <= 40)
            ResumeTravelPull(p, ai, member, practice, target);
        return;
    }
    MissedPulls(member)[pull.guid] = now + 180;
    if (!practice.caster.id && practice.caster.target == pull.guid)
        practice.caster = {};
    Record(p, "training_pull_timeout", pull.entry, uint32(now - pull.ordered), available ? 0 : 1,
           pull.guid.GetCounter(), pull.hostiles);
    pull = PracticePull{};
    ClearPracticeTargets(p, ai);
    practice.nextPull = 1200;
}

inline bool ClosePractice(Player* p, Member& member, Practice& practice, Neighbors const& nearby,
                          uint32 elapsed, uint32 idle, Exhaustion exhaustion)
{
    if (!practice.closing)
    {
        practice.closing = true;
        practice.exhaustion = exhaustion;
        practice.idleAtClose = idle;
    }
    if (!StableRoundGround(p))
        return false;
    Creature* threat = RoundThreat(p, nearby);
    if (!threat)
        return FinishRound(p, member, practice, elapsed);
    if (!practice.stallRecorded)
    {
        Record(p, "training_stalled", 0, idle, practice.fights);
        practice.stallRecorded = true;
    }
    if (p->isMoving())
        return false;
    practice.nextPull = 8000;
    return MoveToRoundExit(p, Local<Trail>(member), nearby, threat);
}

inline bool OrderPracticePull(Player* p, PlayerbotAI* ai, Member& member, Practice& practice,
                              Creature* target, uint32 hostiles, std::time_t now)
{
    auto guid = target->GetGUID();
    float distance = p->GetDistance(target);
    Record(p, "training_pull_selected", target->GetEntry(), target->GetLevel(), uint32(distance),
           guid.GetCounter(), hostiles);
    if (!PracticeAttack(ai).Pull(target))
    {
        MissedPulls(member)[guid] = now + 30;
        Record(p, "training_pull_rejected", target->GetEntry(), target->GetLevel(), uint32(distance),
               guid.GetCounter(), hostiles);
        return false;
    }
    practice.pull = {guid, target->GetEntry(), target->GetLevel(), hostiles, distance, now, now, now + 1};
    if (CurrentExerciseMode() == ExerciseMode::Caster && PracticeSpellRisk(target).ModerateCaster(p->GetHealth()))
        practice.caster = {guid, target->GetEntry(), target->GetLevel(), 0, 0, now, false};
    Record(p, "training_pull", target->GetEntry(), target->GetLevel(), target->GetHealth(), guid.GetCounter(), hostiles);
    return true;
}

inline Exhaustion FindPracticePull(Player* p, PlayerbotAI* ai, Member& member, Practice& practice,
                                    Neighbors const& nearby, std::time_t now)
{
    if (!Healthy(p) || p->IsInWater())
        return Exhaustion::Recovering;
    if (p->isMoving())
        return Exhaustion::Moving;
    auto& missed = MissedPulls(member);
    std::erase_if(missed, [now](auto const& failed) { return failed.second <= now; });
    auto* target = PracticeTarget(p, nearby, missed, practice);
    if (!target)
        return Exhaustion::NoTarget;
    float distance = p->GetDistance(target);
    if ((!practice.ranged && distance > 36.f) || distance > 60.f)
    {
        if (!ApproachPracticeTarget(p, Local<Trail>(member), target, nearby))
        {
            missed[target->GetGUID()] = now + 45;
            Record(p, "training_approach_rejected", target->GetEntry(), target->GetLevel(), uint32(distance),
                   target->GetGUID().GetCounter(), nearby.size());
        }
        return Exhaustion::None;
    }
    return OrderPracticePull(p, ai, member, practice, target, nearby.size(), now)
        ? Exhaustion::None : Exhaustion::PullRejected;
}

inline bool PracticeIdle(Player* p, PlayerbotAI* ai, Member& member, Practice& practice, uint32 diff)
{
    practice.nextPull -= std::min(diff, practice.nextPull);
    if (practice.nextPull || p->IsNonMeleeSpellCast(false) || !p->IsInWorld() || p->IsBeingTeleported())
        return false;
    practice.nextPull = 1800;
    auto now = std::time(nullptr);
    auto elapsed = uint32(std::max<std::time_t>(0, now - practice.started));
    auto idle = uint32(std::max<std::time_t>(0, now - practice.lastEngagement));
    auto nearby = Watch(p, 85.f);
    if (practice.closing || practice.fights >= 10 || elapsed >= 1200)
        return ClosePractice(p, member, practice, nearby, elapsed, idle, Exhaustion::None);
    if (CurrentExerciseMode() == ExerciseMode::Equal)
    {
        if (practice.equalStage)
        {
            if (now - practice.equalSince < 12)
                return true;
            Record(p, "training_equal_unadmitted", practice.equalStage, uint32(practice.equalKind), 1,
                   0, 0, nullptr, EqualSource(practice.equalKind));
            practice.equalStage = 0;
            practice.exerciseTarget.Clear();
            practice.caster = {};
        }
        if (now >= practice.nextEqual && !p->isMoving() && StableRoundGround(p)
            && p->GetPhaseMask() == PHASEMASK_NORMAL && p->GetHealthPct() >= 95.f
            && p->GetPower(POWER_MANA) >= p->GetMaxPower(POWER_MANA) / 2
            && Druid::Ready(p, Druid::Learned(p, RootTrial::EntanglingRoots)))
        {
            practice.nextEqual = now + 8;
            auto stage = CreateEqualStage(p, member, nearby);
            if (stage.serial)
            {
                practice.equalStage = stage.serial;
                practice.equalEntry = stage.entry;
                practice.equalPrimary = stage.first;
                practice.equalKind = stage.kind;
                practice.equalSince = now;
                practice.equalAdmitted = false;
                if (stage.kind == EqualKind::Pair)
                {
                    practice.exerciseTarget = stage.second;
                    practice.exerciseSource = ControlSource::Equal;
                    practice.exerciseAdmission = 1600;
                }
                else
                    practice.caster = {stage.first, stage.entry, p->GetLevel(), 0, 0, now, false, true};
                return true;
            }
        }
    }
    auto exhaustion = FindPracticePull(p, ai, member, practice, nearby, now);
    return exhaustion != Exhaustion::None && idle >= 75
        && ClosePractice(p, member, practice, nearby, elapsed, idle, exhaustion);
}

inline Creature* ExerciseOpponent(Player* p, Unit const* primary, Neighbors const& nearby)
{
    Neighbors candidates;
    auto check = [p, primary](Creature* c) {
        return c != primary && c->IsAlive() && !c->IsInCombat() && !c->isElite() && !c->IsCivilian()
            && c->GetLevel() <= p->GetLevel() && c->GetLevel() + 3 >= p->GetLevel()
            && p->IsValidAttackTarget(c) && p->IsWithinLOSInMap(c)
            && p->IsWithinDistInMap(c, 25.f) && !p->IsWithinDistInMap(c, 22.f)
            && !primary->IsWithinDistInMap(c, 14.f);
    };
    Acore::CreatureListSearcher<decltype(check)> scan(p, candidates, check);
    Cell::VisitObjects(p, scan, 28.f);
    auto start = LocationOf(p);
    for (auto* target : candidates)
    {
        auto end = LocationOf(target);
        bool bystanders = std::any_of(nearby.begin(), nearby.end(), [p, target, start, end](Creature* other) {
            return other != target && ForecastClearance(p, other, start, end) <= 6.f;
        });
        if (!bystanders && ReachablePracticePull(p, target, nearby, false))
            return target;
    }
    return nullptr;
}

inline uint32 InviteExerciseOpponent(Player* p, PlayerbotAI* ai, Creature* target)
{
    for (char const* name : {"faerie fire (feral)", "wrath", "faerie fire"})
    {
        uint32 spell = ai->GetAiObjectContext()->GetValue<uint32>("spell id", name)->Get();
        if (spell && p->HasSpell(spell) && ai->CanCastSpell(spell, target) && ai->CastSpell(spell, target))
            return spell;
    }
    return 0;
}

inline ExerciseMode ReadExerciseMode()
{
    std::ifstream marker(std::string(Root) + "control-exercise");
    if (!marker)
        return ExerciseMode::Disabled;
    std::string mode;
    marker >> mode;
    if (mode == "caster")
        return ExerciseMode::Caster;
    if (mode == "equal")
        return ExerciseMode::Equal;
    if (mode == "mass")
        return ExerciseMode::Mass;
    return mode == "stage" ? ExerciseMode::Stage : ExerciseMode::Invite;
}

inline ExerciseMode CurrentExerciseMode()
{
    static auto const mode = ReadExerciseMode();
    return mode;
}

inline bool CanCloneExerciseOpponent(Player* p, Creature const* primary)
{
    auto const* model = primary->GetCreatureTemplate();
    return p->GetPhaseMask() == PHASEMASK_NORMAL && model->minlevel <= p->GetLevel()
        && model->unit_class == CLASS_WARRIOR && !model->npcflag && !model->VehicleId && !model->ScriptID
        && std::none_of(std::begin(model->spells), std::end(model->spells), [](uint32 spell) { return spell != 0; });
}

inline bool SafeExercisePosition(Player* p, Neighbors const& nearby, G3D::Vector3 start, G3D::Vector3 end)
{
    if (!std::isfinite(end.z) || std::abs(end.z - start.z) > 4.f || !p->IsWithinLOS(end.x, end.y, end.z + 1.f))
        return false;
    Movement::PointsArray path{start};
    return RoundExitClear(p, nearby, end) && AppendLeg(p, path, end) && !Additional(p, nearby, path);
}

inline std::optional<Position> StagePosition(Player* p, Creature const* primary, Neighbors const& nearby)
{
    auto start = LocationOf(p);
    float heading = primary->GetAngle(p);
    constexpr float Step = 3.14159265f / 4.f;
    for (int offset : {0, 1, -1, 2, -2, 4})
    {
        float angle = heading + offset * Step;
        float x = start.x + 24.f * std::cos(angle);
        float y = start.y + 24.f * std::sin(angle);
        float z = p->GetMap()->GetHeight(x, y, start.z + 5.f, true, 12.f);
        if (primary->GetExactDist(x, y, z) > 15.f && SafeExercisePosition(p, nearby, start, {x, y, z}))
            return Position(x, y, z, angle + 4.f * Step);
    }
    return std::nullopt;
}

inline bool StageControlOpponent(Player* p, Creature const* primary, Neighbors const& nearby, Practice& practice)
{
    if (!CanCloneExerciseOpponent(p, primary) || !Druid::Ready(p, Druid::Learned(p, RootTrial::EntanglingRoots)))
        return false;
    auto position = StagePosition(p, primary, nearby);
    if (!position)
        return false;
    ++practice.stagedAttempts;
    practice.nextStage = std::time(nullptr) + 90;
    auto* added = p->GetMap()->SummonCreature(primary->GetEntry(), *position, nullptr, 16000);
    if (!added)
        return false;
    added->SetTempSummonType(TEMPSUMMON_TIMED_DESPAWN_OUT_OF_COMBAT);
    auto guid = added->GetGUID();
    Record(p, "training_control_spawn", added->GetEntry(), added->GetLevel(), uint32(p->GetDistance(added)),
           guid.GetCounter(), nearby.size(), nullptr, "staged");
    if (!added->AI() || added->GetLevel() > p->GetLevel() || added->isElite()
        || !p->IsValidAttackTarget(added) || (added->GetVictim() && added->GetVictim() != p))
    {
        if (!added->IsInCombat())
            added->UnSummon();
        return false;
    }
    // UnitAI starts ordinary chase and melee; neutral wild creatures keep their native faction.
    added->AI()->AttackStart(p);
    practice.exerciseTarget = guid;
    practice.exerciseSource = ControlSource::Staged;
    practice.exerciseAdmission = 1600;
    return true;
}

inline bool OrderControlExercise(Player* p, PlayerbotAI* ai, Member const& member, Practice& practice,
                                 uint32 elapsed)
{
    auto mode = CurrentExerciseMode();
    if ((mode != ExerciseMode::Invite && mode != ExerciseMode::Stage)
        || practice.exerciseUsed || practice.exerciseTarget || practice.closing || practice.controlConsidered
        || p->getAttackers().size() != 1 || !Healthy(p) || p->isMoving() || p->IsNonMeleeSpellCast(false)
        || p->IsInWater() || p->IsInFlight() || Local<Trail>(member).retreating)
        return false;
    if (p->GetPower(POWER_MANA) < p->GetMaxPower(POWER_MANA) / 2 || Local<Encounter>(member).incoming >= 2.f)
        return false;
    if (mode == ExerciseMode::Stage && (practice.stagedAttempts >= 3 || practice.nextStage > std::time(nullptr)))
        return false;
    practice.exerciseCheck -= std::min(elapsed, practice.exerciseCheck);
    if (practice.exerciseCheck)
        return false;
    practice.exerciseCheck = 2000;
    Unit const* current = *p->getAttackers().begin();
    auto* primary = current->ToCreature();
    if (!primary || !primary->IsAlive() || primary->isElite()
        || primary->GetLevel() > p->GetLevel() || !p->IsWithinDistInMap(primary, 14.f))
        return false;
    auto nearby = Watch(p, 60.f);
    if (mode == ExerciseMode::Stage)
        return StageControlOpponent(p, primary, nearby, practice);
    auto* target = ExerciseOpponent(p, primary, nearby);
    if (!target)
        return false;
    uint32 distance = uint32(p->GetDistance(target));
    if (!InviteExerciseOpponent(p, ai, target))
        return false;
    practice.exerciseUsed = true;
    practice.exerciseTarget = target->GetGUID();
    practice.exerciseSource = ControlSource::Directed;
    practice.exerciseAdmission = 1600;
    Record(p, "training_control_invite", target->GetEntry(), target->GetLevel(), distance,
           practice.exerciseTarget.GetCounter(), nearby.size(), nullptr, "directed");
    return true;
}

#include "Duel.h"
#include "EliteSupplies.h"
#include "BattleMode.h"
#include "FieldMedicine.h"
#include "FieldRotation.h"
#include "Mass.h"

inline bool TrainingTick(Player* p, PlayerbotAI* ai, Member& member, uint32 elapsed)
{
    if (Finished(p, member) || member.roundEnded || member.setupFailed || member.rotationFailed)
    {
        if (p->isDead())
            EndPracticeControl(p, member, ControlOutcome::Death);
        return true;
    }
    if (p->getClass() == CLASS_MAGE)
        return DuelTick(p, ai, member, elapsed);
    auto& practice = Local<Practice>(member);
    if (!ReadyPractice(p, ai, member, practice))
        return !p->IsInCombat() && p->getAttackers().empty();
    if (CurrentExerciseMode() == ExerciseMode::Mass)
        return MassTick(p, ai, member, practice, elapsed);
    auto form = p->GetShapeshiftForm();
    if (practice.form != form)
    {
        Record(p, "training_form", 0, unsigned(practice.form), unsigned(form));
        practice.form = form;
    }
    bool engaged = p->IsInCombat() || !p->getAttackers().empty();
    ObservePracticePull(p, ai, member, practice, engaged);
    bool ended = practice.engaged && !engaged;
    if (ended)
    {
        ++practice.fights;
        practice.nextPull = 3500;
        practice.lastEngagement = std::time(nullptr);
        practice.stallRecorded = false;
        if (p->GetVictim())
            ClearPracticeTargets(p, ai);
    }
    practice.engaged = engaged;
    bool fighting = engaged || bool(practice.pull.guid);
    auto& trail = Local<Trail>(member);
    if (engaged || trail.retreating || trail.hold)
        LabCombatStep(trail.retreating || trail.hold || p->getAttackers().size() >= 2 || p->GetHealthPct() < 65);
    Protect(p, ai, member, elapsed, engaged);
    if (engaged)
    {
        auto mode = CurrentExerciseMode();
        if (mode == ExerciseMode::Caster || (mode == ExerciseMode::Equal && practice.equalStage && practice.equalKind == EqualKind::Caster))
        {
            bool acted = AdvanceCasterPractice(p, ai, member, practice.caster, elapsed);
            practice.equalAdmitted |= practice.caster.id != 0;
            if (acted)
            {
                trail.Update(p, elapsed);
                DruidTacticsUpdate(p, ai, member, elapsed, engaged);
                return true;
            }
        }
        else if (mode != ExerciseMode::Equal || practice.equalStage)
        {
            bool preparing = BeginPracticeControl(p, ai, member, practice, elapsed)
                || OrderControlExercise(p, ai, member, practice, elapsed);
            auto control = preparing ? ControlStep::HoldTick : AdvancePracticeControl(p, ai, member, practice, elapsed);
            if (control != ControlStep::NormalDefense)
            {
                trail.Update(p, elapsed);
                DruidTacticsUpdate(p, ai, member, elapsed, engaged);
                return control == ControlStep::HoldTick;
            }
        }
    }
    bool escape = ended && !fighting && trail.retreating && trail.map == p->GetMapId()
        && p->IsInWorld() && !p->IsBeingTeleported() && !p->IsInWater() && !p->IsInFlight();
    bool travel = TravelSafety(p, ai, member, elapsed, fighting);
    if (ended)
        FinishPracticeCombat(p, ai, member, practice, escape && !trail.retreating);
    if (travel)
        return true;
    return !fighting && PracticeIdle(p, ai, member, practice, elapsed);
}
}
