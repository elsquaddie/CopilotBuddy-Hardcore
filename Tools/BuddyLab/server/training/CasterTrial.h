#pragma once
#include "ControlTrial.h"
#include "Retreat.h"
#include <sstream>
#include <unordered_map>

namespace BuddyHardcore
{
enum class CasterOutcome : uint32 { Kill = 1, CombatEnded, Escape, Death, Interrupted };

struct CasterPractice
{
    ObjectGuid target;
    uint32 entry = 0;
    uint32 level = 0;
    uint32 id = 0;
    uint32 arm = 0;
    std::time_t started = 0;
    bool killed = false;
    bool equal = false;
    uint32 approachAttempts = 0;
    uint32 approachLeft = 0;
    uint32 approachCheck = 0;
    Position approachLast;
    bool primedHeal = false;
};

inline char const* CasterSource(CasterPractice const& trial)
{
    return trial.equal ? "equal_caster" : "caster";
}

inline std::pair<uint32, uint32> NextCasterTrial(Member const& member, uint32 entry, uint32 level, bool equal)
{
    struct Schedule
    {
        uint32 serial = 0;
        std::unordered_map<uint64, uint32> latest;
        bool loaded = false;
    };
    static std::array<Schedule, 2 * Size> schedules;
    auto& schedule = schedules[member.index + (equal ? Size : 0)];
    auto path = std::string(Root) + (equal ? "equal-caster-trials-" : "caster-trials-")
        + std::to_string(member.index + 1) + ".tsv";
    uint64 key = (uint64(entry) << 32) | level;
    if (!schedule.loaded)
    {
        std::ifstream input(path);
        std::string row;
        while (std::getline(input, row))
        {
            std::istringstream fields(row);
            uint64 recorded;
            uint32 id, arm;
            if (fields >> id >> recorded >> arm && id > schedule.serial && (arm == 1 || arm == 2))
            {
                schedule.serial = id;
                schedule.latest[recorded] = arm;
            }
        }
        schedule.loaded = true;
    }
    uint32 id = schedule.serial + 1;
    uint32 arm = schedule.latest[key] == 1 ? 2 : 1;
    std::ofstream journal(path, std::ios::app);
    journal << '\n' << id << '\t' << key << '\t' << arm << '\n';
    journal.close();
    if (!journal)
        return {};
    schedule.serial = id;
    schedule.latest[key] = arm;
    return {id, arm};
}

inline void EndCasterPractice(Player* p, CasterPractice& trial, CasterOutcome outcome)
{
    if (trial.id)
        Record(p, "training_caster_end", trial.id, uint32(outcome), uint32(trial.killed),
               trial.target.GetCounter(), p->getAttackers().size(), nullptr, CasterSource(trial));
    trial = {};
}

inline bool KeepEqualAdvance(Player* p, Unit* caster, Trail& trail, CasterPractice& trial, uint32 elapsed)
{
    if (!trial.approachLeft)
        return false;
    trial.approachLeft -= std::min(elapsed, trial.approachLeft);
    trial.approachCheck -= std::min(elapsed, trial.approachCheck);
    if (trial.approachCheck && trial.approachLeft)
        return true;
    float heading = 0;
    auto distance = p->GetExactDist(caster->GetPosition());
    bool progressed = p->GetExactDist(trial.approachLast) >= .5f;
    trial.approachLast = p->GetPosition();
    trial.approachCheck = 400;
    uint32 result = distance <= 6.f && p->IsWithinLOSInMap(caster) ? 1
        : !trial.approachLeft ? 3
        : !p->isMoving() || !progressed ? 4
        : ThreatAhead(p, true, heading) ? 2 : 0;
    if (!result)
        return true;
    trial.approachLeft = 0;
    trail.moving = 0;
    if (p->isMoving())
        Halt(p);
    Record(p, "training_equal_advance_end", trial.entry, result, uint32(distance),
           trial.target.GetCounter(), p->getAttackers().size(), nullptr, "equal_caster");
    return false;
}

inline float ApproachSeconds(Player* p, Route const& route)
{
    float length = 0;
    for (size_t i = 1; i < route.points.size(); ++i)
        length += (route.points[i] - route.points[i-1]).length();
    return length / std::max(1.f, p->GetSpeed(MOVE_RUN));
}

inline bool ApproachEqualCaster(Player* p, Unit* caster, Trail& trail, CasterPractice& trial)
{
    if (trial.approachAttempts >= 2 || !trail.previous || p->isMoving() || p->IsNonMeleeSpellCast(false)
        || p->HasUnitState(UNIT_STATE_LOST_CONTROL) || p->GetHealthPct() < 80.f)
        return false;
    auto const* stomp = Druid::Learned(p, Druid::WarStomp);
    auto const* bash = Druid::Learned(p, Druid::Bash);
    if (Druid::InBear(p) ? !bash : !stomp)
        return false;
    auto start = LocationOf(p);
    auto delta = LocationOf(caster) - start;
    float distance = std::hypot(delta.x, delta.y);
    if (distance < 8.f || distance > 35.f)
        return false;
    auto* hostile = Druid::HostileCast(p, caster);
    float walkTime = (distance - 4.5f) / std::max(1.f, p->GetSpeed(MOVE_RUN));
    if (hostile && hostile->GetCastTimeRemaining() <= int32(1000.f * walkTime) + 750)
        return false;
    auto end = start + delta * (std::min(31.f, distance - 4.5f) / distance);
    end.z = p->GetMap()->GetHeight(end.x, end.y, end.z + 5.f, true, 10.f);
    auto nearby = Watch(p, 65.f);
    Route best;
    if (std::isfinite(end.z) && std::abs(end.z - start.z) <= 5.f)
        Consider(p, nearby, best, Position(end.x, end.y, end.z), false, 0.f);
    if (best.usable && hostile && hostile->GetCastTimeRemaining() <= int32(1000.f * ApproachSeconds(p, best)) + 750)
        return false;
    ++trial.approachAttempts;
    Record(p, best.usable ? "training_equal_advance" : "training_equal_advance_rejected",
           trial.entry, uint32(distance), best.usable ? uint32(p->GetDistance(best.end)) : 0,
           trial.target.GetCounter(), nearby.size(), nullptr, "equal_caster");
    if (!best.usable)
        return false;
    trial.approachLeft = std::min(6500u, 1000u + uint32(1000.f * ApproachSeconds(p, best)));
    trial.approachCheck = 450;
    trial.approachLast = p->GetPosition();
    trail.moving = trial.approachLeft;
    trail.check = 200;
    trail.last = p->GetPosition();
    p->GetMotionMaster()->MoveSplinePath(&best.points);
    return true;
}

inline void LeaveEqualTravelForm(Player* p, PlayerbotAI* ai, Unit* caster, Spell* hostile)
{
    if (p->GetShapeshiftForm() != FORM_TRAVEL || p->isMoving() || p->GetHealthPct() < 85.f
        || p->GetExactDist(caster->GetPosition()) > 7.5f || !p->IsWithinLOSInMap(caster))
        return;
    auto const* stomp = Druid::Learned(p, Druid::WarStomp);
    if (hostile && (!Druid::Ready(p, stomp) || hostile->GetCastTimeRemaining() <= int32(stomp->CalcCastTime(p)) + 250))
        return;
    ai->RemoveShapeshift();
}

inline bool EqualCasterRotation(Player* p, PlayerbotAI* ai, Unit* caster, Trail& trail, CasterPractice& trial,
                                Druid::Tactics& tactics, uint32 elapsed)
{
    if (KeepEqualAdvance(p, caster, trail, trial, elapsed))
        return true;
    auto* hostile = Druid::HostileCast(p, caster);
    if (hostile && p->GetHealthPct() <= 90.f && Druid::CanAct(p, tactics)
        && Druid::Cast(p, ai, tactics, Druid::Barkskin, p))
        return true;
    bool prepare = !trial.primedHeal && (hostile || p->IsWithinDistInMap(caster, 20.f));
    if (RootTrial::EqualHeal(p, ai, tactics, prepare))
    {
        trial.primedHeal = true;
        return true;
    }
    return ApproachEqualCaster(p, caster, trail, trial) || RootTrial::EqualDamage(p, ai, caster, tactics);
}

inline bool AdvanceCasterPractice(Player* p, PlayerbotAI* ai, Member const& member, CasterPractice& trial, uint32 elapsed)
{
    if (!trial.target)
        return false;
    if (trial.killed)
    {
        EndCasterPractice(p, trial, CasterOutcome::Kill);
        return false;
    }
    auto const& attackers = p->getAttackers();
    if (attackers.size() > 1 || (attackers.size() == 1 && (*attackers.begin())->GetGUID() != trial.target)
        || std::time(nullptr) - trial.started >= 65)
    {
        EndCasterPractice(p, trial, CasterOutcome::Interrupted);
        return false;
    }
    if (attackers.empty())
        return false;
    Unit* caster = *attackers.begin();
    if (!trial.id)
    {
        auto [id, arm] = NextCasterTrial(member, trial.entry, trial.level, trial.equal);
        if (!id)
        {
            trial = {};
            return false;
        }
        trial.id = trial.equal ? 0xA0000000u + id : id;
        trial.arm = arm;
        trial.started = std::time(nullptr);
        Record(p, "training_caster_begin", trial.id, arm, trial.entry, trial.target.GetCounter(),
               attackers.size(), nullptr, CasterSource(trial));
    }
    DruidCasterObserve(p, caster, elapsed);
    auto& state = Local<Encounter>(member);
    auto& trail = Local<Trail>(member);
    if (trial.arm != 2)
        return false;
    if (p->GetHealthPct() < 65.f || trail.retreating || state.Losing(p))
    {
        if (trial.approachLeft && !trail.retreating)
        {
            Halt(p);
            trail.moving = 0;
        }
        trial.approachLeft = 0;
        return false;
    }
    if (trial.equal)
        LeaveEqualTravelForm(p, ai, caster, Druid::HostileCast(p, caster));
    if (DruidCasterExercise(p, ai, caster, state.incoming, elapsed))
    {
        trial.approachLeft = 0;
        return true;
    }
    if (!trial.equal)
        return false;
    auto& tactics = Local<Druid::Tactics>(member);
    return EqualCasterRotation(p, ai, caster, trail, trial, tactics, elapsed);
}
}
