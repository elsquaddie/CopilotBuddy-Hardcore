#pragma once
#include "TrainingField.h"
#include "TemporarySummon.h"
#include "CreatureAI.h"
#include <cstdio>
#include <optional>
#include <sstream>

namespace BuddyHardcore
{
enum class EqualKind : uint32 { Pair = 1, Caster };
enum class EqualReject : uint32 { Pool = 1, Terrain, LevelOrTarget, Contact, Persistence };

inline char const* EqualSource(EqualKind kind)
{
    return kind == EqualKind::Pair ? "equal_pair" : "equal_caster";
}

struct EqualTemplate
{
    uint32 level = 0, kind = 0, entry = 0, minimum = 0, maximum = 0, spell = 0;
};

inline std::vector<EqualTemplate> EqualTemplates(uint32 level, EqualKind kind)
{
    static auto const pool = [] {
        std::vector<EqualTemplate> entries;
        std::ifstream file(std::string(Root) + "equal-opponents.tsv");
        std::string line;
        while (std::getline(file, line))
        {
            std::istringstream row(line);
            EqualTemplate entry;
            if (row >> entry.level >> entry.kind >> entry.entry >> entry.minimum >> entry.maximum >> entry.spell)
                entries.push_back(entry);
        }
        return entries;
    }();
    std::vector<EqualTemplate> result;
    for (auto const& entry : pool)
        if (entry.level == level && entry.kind == uint32(kind) && entry.minimum <= level
            && entry.maximum >= level && (kind == EqualKind::Pair || entry.spell))
            result.push_back(entry);
    return result;
}

inline std::string EqualCursorPath(Member const& member)
{
    return std::string(Root) + "equal-stage-" + std::to_string(member.index + 1);
}

inline uint32 ReadEqualCursor(Member const& member)
{
    uint32 cursor = 0;
    std::ifstream(EqualCursorPath(member)) >> cursor;
    return cursor;
}

inline bool SaveEqualCursor(Member const& member, uint32 cursor)
{
    auto path = EqualCursorPath(member);
    auto next = path + ".next";
    std::ofstream output(next);
    output << cursor << '\n';
    output.close();
    return output && std::rename(next.c_str(), path.c_str()) == 0;
}

inline std::optional<Position> EqualGround(Player* p, Neighbors const& nearby, float heading, float radius)
{
    auto start = LocationOf(p);
    auto x = start.x + radius * std::cos(heading);
    auto y = start.y + radius * std::sin(heading);
    auto z = p->GetMap()->GetHeight(x, y, start.z + 5.f, true, 12.f);
    if (!std::isfinite(z) || std::abs(z - start.z) > 5.f || !p->IsWithinLOS(x, y, z + 1.f)
        || !RoundExitClear(p, nearby, {x, y, z}) || p->GetMap()->HasEnoughWater(p, x, y, z))
        return std::nullopt;
    Movement::PointsArray path{start};
    if (!AppendLeg(p, path, {x, y, z}) || Additional(p, nearby, path))
        return std::nullopt;
    return Position(x, y, z, heading + 3.14159265f);
}

inline std::array<std::optional<Position>, 2> PlanEqualGround(Player* p, Neighbors const& nearby, EqualKind kind)
{
    if (RoundThreat(p, nearby))
        return {};
    for (unsigned direction = 0; direction < 8; ++direction)
    {
        float heading = p->GetOrientation() + direction * .78539816f;
        auto primary = EqualGround(p, nearby, heading, kind == EqualKind::Pair ? 27.f : 29.f);
        if (!primary)
            continue;
        if (kind == EqualKind::Caster)
            return {primary, std::nullopt};
        auto secondary = EqualGround(p, nearby, heading + 2.35619449f, 29.f);
        if (secondary)
            return {primary, secondary};
    }
    return {};
}

inline TempSummon* SpawnEqualOpponent(Player* p, EqualTemplate row, Position const& at)
{
    auto const* model = sObjectMgr->GetCreatureTemplate(row.entry);
    if (!model || model->minlevel != row.minimum || model->maxlevel != row.maximum
        || model->maxlevel > p->GetLevel() + 4 || model->npcflag || model->ScriptID || model->VehicleId)
        return nullptr;
    for (unsigned roll = 0; roll < 8; ++roll)
    {
        auto* mob = p->GetMap()->SummonCreature(row.entry, at, nullptr, 16000);
        if (!mob)
            return nullptr;
        mob->SetTempSummonType(TEMPSUMMON_TIMED_DESPAWN_OUT_OF_COMBAT);
        if (mob->GetLevel() == p->GetLevel() && !mob->isElite() && mob->AI() && p->IsValidAttackTarget(mob))
            return mob;
        // The staging points are outside native aggro range. Never erase an actual fight.
        if (mob->IsInCombat())
            return nullptr;
        mob->UnSummon();
    }
    return nullptr;
}

inline void RejectEqualStage(Player* p, EqualKind kind, uint32 entry, EqualReject reason)
{
    Record(p, "training_equal_rejected", entry, uint32(kind), uint32(reason), 0, 0, nullptr, EqualSource(kind));
}

struct StagedEqual
{
    uint32 serial = 0;
    EqualKind kind = EqualKind::Pair;
    uint32 entry = 0;
    uint32 spell = 0;
    ObjectGuid first;
    ObjectGuid second;
};

inline StagedEqual CreateEqualStage(Player* p, Member const& member, Neighbors const& nearby)
{
    uint32 cursor = ReadEqualCursor(member);
    EqualKind kind = cursor % 2 ? EqualKind::Caster : EqualKind::Pair;
    auto pool = EqualTemplates(p->GetLevel(), kind);
    if (pool.empty())
    {
        RejectEqualStage(p, kind, 0, EqualReject::Pool);
        return {};
    }
    auto choice = pool[(cursor / 4) % pool.size()];
    auto positions = PlanEqualGround(p, nearby, kind);
    if (!positions[0])
    {
        RejectEqualStage(p, kind, choice.entry, EqualReject::Terrain);
        return {};
    }
    auto* first = SpawnEqualOpponent(p, choice, *positions[0]);
    auto* second = first && positions[1] ? SpawnEqualOpponent(p, choice, *positions[1]) : nullptr;
    bool ready = first && (kind == EqualKind::Caster || second);
    bool persisted = ready && SaveEqualCursor(member, cursor + 1);
    if (!persisted)
    {
        for (auto* mob : {first, second})
            if (mob && !mob->IsInCombat())
                mob->UnSummon();
        RejectEqualStage(p, kind, choice.entry, ready ? EqualReject::Persistence : EqualReject::LevelOrTarget);
        return {};
    }
    StagedEqual stage{cursor + 1, kind, choice.entry, choice.spell, first->GetGUID(),
                      second ? second->GetGUID() : ObjectGuid::Empty};
    Record(p, "training_equal_stage", stage.serial, uint32(kind), choice.entry,
           stage.first.GetCounter(), nearby.size(), nullptr, EqualSource(kind));
    Record(p, "training_equal_opponent", choice.entry, first->GetLevel(), 1,
           stage.first.GetCounter(), nearby.size(), nullptr, EqualSource(kind));
    if (second)
        Record(p, "training_equal_opponent", choice.entry, second->GetLevel(), 2,
               stage.second.GetCounter(), nearby.size(), nullptr, EqualSource(kind));
    if (choice.spell)
        Record(p, "training_equal_spell", choice.spell, choice.entry, stage.serial,
               stage.first.GetCounter(), nearby.size(), nullptr, EqualSource(kind));
    first->AI()->AttackStart(p);
    if (second)
        second->AI()->AttackStart(p);
    return stage;
}
}
