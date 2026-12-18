#pragma once

// Included inside BuddyHardcore after the shared practice and duel helpers.
enum class MassOutcome : uint32 { Kill = 1, Death, Escape, Interrupted, Timeout, NoContact };
enum class MassSetup : uint32 { Ready, Catalog, Arena, Staging, Spawn, Persistence, Preparation, StartMismatch };
enum class MassInterrupt : uint32 { HeroAttacker = 1, MissingNPC, UncreditedDeath, OtherVictim, OtherAttacker, AddUnavailable, NoSeparation, OtherKiller, Logout };
enum class MassSeries : uint32 { New, Ordinary, Elite, FieldUsual, FieldTreated, FieldEliteUsual, FieldEliteTreated };

inline bool MassFieldTreatment(MassSeries series)
{
    return series == MassSeries::FieldTreated || series == MassSeries::FieldEliteTreated;
}

inline bool MassEliteHero(MassSeries series)
{
    return series == MassSeries::Elite || series == MassSeries::FieldEliteUsual || series == MassSeries::FieldEliteTreated;
}

struct MassOpponent
{
    uint32 level = 0, kind = 0, entry = 0, minimum = 0, maximum = 0, spell = 0;
};

struct MassNPC
{
    MassOpponent model;
    ObjectGuid guid;
    bool killed = false;
    uint32 observedSpell = 0;
};

struct MassPractice
{
    uint32 order = 0, serial = 0, arm = 0, layout = 0, planned = 0;
    uint32 elapsed = 0, quiet = 0, recovery = 0, next = 0, failures = 0, bouts = 0, matchWait = 0;
    uint32 roots = 0, hero = 0, controlClock = 0;
    uint32 casterResponse = 0;
    uint32 badCohorts = 0;
    uint32 eliteCohort = 0;
    MassSeries series = MassSeries::New;
    bool preparingElite = false;
    bool fieldRetreat = false, fieldWithdrawal = false, fieldCritical = false, fieldSeparated = false;
    bool fieldProgress = false;
    uint32 fieldReview = 0, fieldSeparatedAt = 0;
    uint32 pursuitStart = 0, pursuitIndex = 0;
    Position fieldDeparture;
    bool loaded = false, active = false, contact = false, addReleased = false, cleaned = true;
    bool natural = false;
    bool leftUnsafe = false;
    Position home, least;
    std::array<Position, 3> positions;
    std::array<MassNPC, 3> opponents;

    bool Includes(ObjectGuid guid) const
    {
        return guid && std::any_of(opponents.begin(), opponents.end(), [guid](auto const& npc) {
            return npc.guid == guid;
        });
    }
};

inline std::string MassMarker(Player* p)
{
    return std::string(Root) + "mass-match-" + std::to_string(p->GetGUID().GetCounter());
}

inline std::string MassCursor(Member const& member)
{
    return std::string(Root) + "control-seq-" + std::to_string(member.index + 1) + "-mass";
}

inline uint32 MassGuid(MassPractice const& state)
{
    return state.opponents[0].guid ? state.opponents[0].guid.GetCounter() : state.hero;
}

inline bool SaveMassMarker(Player* p, MassPractice const& state)
{
    auto file = MassMarker(p);
    auto pending = file + ".next";
    std::ofstream output(pending);
    auto const& practice = Local<Practice>(*Find(p));
    output << state.serial << ' ' << state.arm << ' ' << MassGuid(state) << ' '
           << state.active << ' ' << state.bouts << ' ' << practice.fights << ' ' << practice.kills
           << ' ' << uint32(state.series) << ' ' << state.eliteCohort << '\n';
    output.close();
    return output && std::rename(pending.c_str(), file.c_str()) == 0;
}

using MassCatalog = std::array<std::vector<MassOpponent>, 31>;

inline MassCatalog LoadMassOpponents(char const* name, uint32 rank)
{
    MassCatalog result;
    std::ifstream file(std::string(Root) + name);
    MassOpponent row;
    while (file >> row.level >> row.kind >> row.entry >> row.minimum >> row.maximum >> row.spell)
    {
        if (row.level < 6 || row.level > 30 || row.kind < 1 || row.kind > 3 || !row.entry
            || row.minimum > row.level || row.level > row.maximum || (row.kind == 2 && !row.spell))
            continue;
        auto const* type = sObjectMgr->GetCreatureTemplate(row.entry);
        if (type && type->rank == rank && !type->npcflag && !type->VehicleId
            && type->minlevel == row.minimum && type->maxlevel == row.maximum)
            result[row.level].push_back(row);
    }
    return result;
}

inline MassCatalog const& MassOpponents()
{
    static auto const catalog = LoadMassOpponents("mass-opponents.tsv", CREATURE_ELITE_NORMAL);
    return catalog;
}

inline MassCatalog const& MassElites()
{
    static auto const catalog = LoadMassOpponents("mass-elites.tsv", CREATURE_ELITE_ELITE);
    return catalog;
}

inline std::unordered_set<uint64> const& MassNeighbors()
{
    static auto const neighbors = [] {
        std::unordered_set<uint64> result;
        std::ifstream input(std::string(Root) + "mass-neighbors.tsv");
        uint32 a, b;
        while (input >> a >> b)
            result.insert((uint64(a) << 32) | b);
        return result;
    }();
    return neighbors;
}

inline bool MassCompatible(MassOpponent const& row, MassOpponent const& first)
{
    if (!first.entry || row.entry == first.entry)
        return true;
    auto const* a = sObjectMgr->GetCreatureTemplate(row.entry);
    auto const* b = sObjectMgr->GetCreatureTemplate(first.entry);
    auto const* af = a ? sFactionTemplateStore.LookupEntry(a->faction) : nullptr;
    auto const* bf = b ? sFactionTemplateStore.LookupEntry(b->faction) : nullptr;
    return af && bf && af->IsFriendlyTo(*bf) && bf->IsFriendlyTo(*af)
        && !af->IsHostileTo(*bf) && !bf->IsHostileTo(*af);
}

inline uint32 MassHash(uint32 value)
{
    value ^= value >> 16;
    value *= 0x7feb352du;
    value ^= value >> 15;
    value *= 0x846ca68bu;
    return value ^ (value >> 16);
}

inline bool EliteSeriesEnabled()
{
    static bool const enabled = std::any_of(MassElites().begin(), MassElites().end(),
        [](auto const& entries) { return !entries.empty(); });
    return enabled;
}

inline bool FieldTrials()
{
    static bool const enabled = bool(std::ifstream(std::string(Root) + "field-trials"));
    return enabled;
}

inline uint32 MassArm(Member const& member, uint32 order)
{
    return 1 + ((order - 1 + uint32(member.index)) % 3);
}

#include "FieldReplay.h"
#include "LabRisk.h"
#include "DecisionContext.h"
#include "FieldMatch.h"
#include "TraceV2.h"

// Opt in for exactly one isolated run. Retain ordinary scenarios for comparison.
inline bool PursuitTrial(uint32 cohort)
{
    static bool const enabled = [] {
        std::string requested, current;
        std::ifstream(std::string(Root) + "field-pursuit-run") >> requested;
        std::ifstream(std::string(Root) + "../.training-run") >> current;
        return !requested.empty() && current == requested && FieldMatch::DeferredDecision();
    }();
    return enabled && !B5::Active() && cohort % 3 != 0;
}

inline MassOpponent ScheduleElite(uint32 heroLevel, uint32 slot, uint32 cohort)
{
    if (PursuitTrial(cohort))
        return {};
    if (auto* plan = FieldReplay::Select(heroLevel, cohort))
        return plan->layout >= 7 ? plan->models[0] : MassOpponent{};
    if (!EliteSeriesEnabled() || heroLevel < 6 || heroLevel > 30)
        return {};
    uint32 block = cohort / 2;
    uint32 placement = MassHash(block ^ MassHash(slot + 0x10d3u)) & 1u;
    if (cohort % 2 != placement)
        return {};
    uint32 seed = MassHash(block ^ MassHash(slot + 0x3e52u));
    auto const& rows = MassElites()[heroLevel];
    return rows.empty() ? MassOpponent{} : rows[MassHash(seed ^ heroLevel) % rows.size()];
}

inline MassOpponent SelectMassOpponent(uint32 level, uint32 equal, uint32 kind, uint32 seed,
                                       MassOpponent const& first = {}, MassOpponent const& second = {})
{
    for (auto tier : {level, equal})
    {
        auto const& rows = MassOpponents()[tier];
        MassOpponent best;
        bool preferred = false;
        uint32 bestScore = 0;
        for (auto const& row : rows)
        {
            if (row.kind != kind || !MassCompatible(row, first) || !MassCompatible(row, second))
                continue;
            bool neighbor = (!first.entry || MassNeighbors().contains((uint64(first.entry) << 32) | row.entry))
                && (!second.entry || MassNeighbors().contains((uint64(second.entry) << 32) | row.entry));
            uint32 score = MassHash(seed ^ MassHash(row.entry) ^ MassHash(row.spell));
            if (!best.entry || (neighbor && !preferred) || (neighbor == preferred && score > bestScore))
            {
                best = row;
                preferred = neighbor;
                bestScore = score;
            }
        }
        if (best.entry)
            return best;
    }
    return {};
}

inline bool PlanMassOpponents(Player* p, MassPractice& state, uint32 pattern, uint32 seed)
{
    auto hero = p->GetLevel();
    bool const pursuit = PursuitTrial(state.order / 3);
    int shift = pursuit ? 0 : pattern % 5 == 3 ? -1 : pattern % 5 == 4 ? 1 : 0;
    uint32 target = uint32(std::clamp(int(hero) + shift, 6, 30));
    state.layout = pursuit ? 4 : 1 + pattern % 6;
    state.planned = state.layout <= 2 ? 1 : state.layout <= 4 ? 2 : 3;
    uint32 firstKind = state.layout == 2 ? 2 : (pattern / 6) % 3 == 1 ? 3 : 1;
    auto& first = state.opponents[0].model;
    first = SelectMassOpponent(target, hero, firstKind, seed);
    if (!first.entry)
    {
        first = SelectMassOpponent(target, hero, 1, seed);
        if (!first.entry)
            first = SelectMassOpponent(target, hero, 3, seed);
        if (state.layout == 2)
            state.layout = 1;
    }
    if (!first.entry)
        return false;
    state.natural = state.planned > 1;
    for (uint32 i = 1; i < state.planned; ++i)
    {
        auto& row = state.opponents[i].model;
        auto const& second = i > 1 ? state.opponents[1].model : MassOpponent{};
        uint32 kind = state.layout == 4 && i == 1 ? 2 : (pattern / 6 + i) % 3 == 1 ? 3 : 1;
        uint32 positionSeed = MassHash(seed + i);
        row = SelectMassOpponent(target, hero, kind, positionSeed, first, second);
        if (!row.entry)
        {
            if (state.layout == 4)
                state.layout = 3;
            row = SelectMassOpponent(target, hero, kind == 3 ? 1 : 3, positionSeed, first, second);
            if (!row.entry)
                row = first;
        }
        state.natural &= MassNeighbors().contains((uint64(first.entry) << 32) | row.entry)
            && (!second.entry || MassNeighbors().contains((uint64(second.entry) << 32) | row.entry));
    }
    return true;
}

inline std::optional<Position> MassStaging(Player* p, Position const& arena,
                                           std::vector<Position> const& reserved = {})
{
    if (OtherDuelPlayer(p, arena, 50.f))
        return std::nullopt;
    auto nearby = Watch(p, 135.f);
    auto start = LocationOf(p);
    for (float distance : {62.f, 74.f, 55.f, 85.f})
        for (uint32 i = 0; i < 16; ++i)
        {
            float angle = p->GetOrientation() + i * .39269908f;
            float x = start.x + distance * std::cos(angle);
            float y = start.y + distance * std::sin(angle);
            float z = p->GetMap()->GetHeight(p->GetPhaseMask(), x, y, start.z + 14.f, true, 32.f);
            if (!std::isfinite(z) || std::abs(z - start.z) > 18.f || p->GetMap()->HasEnoughWater(p, x, y, z))
                continue;
            Position spot(x, y, z, angle);
            if (std::any_of(reserved.begin(), reserved.end(), [&spot](Position const& old) {
                return old.GetExactDist(spot) < 48.f;
            }) || OtherDuelPlayer(p, spot, 55.f) || !RoundExitClear(p, nearby, {x, y, z}))
                continue;
            return spot;
        }
    return std::nullopt;
}

inline TempSummon* SpawnMassNative(Player* p, MassOpponent const& model, Position const& staged, bool elite = false)
{
    auto const* type = sObjectMgr->GetCreatureTemplate(model.entry);
    auto rank = elite ? CREATURE_ELITE_ELITE : CREATURE_ELITE_NORMAL;
    if (!type || type->rank != rank || type->npcflag || type->VehicleId
        || type->minlevel != model.minimum || type->maxlevel != model.maximum)
        return nullptr;
    for (uint32 roll = 0; roll < 8; ++roll)
    {
        auto* npc = p->GetMap()->SummonCreature(model.entry, staged, nullptr, 45000);
        if (!npc)
            return nullptr;
        npc->SetTempSummonType(TEMPSUMMON_TIMED_DESPAWN_OUT_OF_COMBAT);
        if (npc->IsInCombat())
        {
            npc->DespawnOrUnsummon(Milliseconds(250));
            return nullptr;
        }
        if (npc->GetCreatureTemplate()->rank == rank && npc->GetLevel() == model.level
            && npc->AI() && p->IsValidAttackTarget(npc))
            return npc;
        npc->UnSummon();
    }
    return nullptr;
}

inline bool FindMassArena(Player* p, MassPractice& state, uint32 cohort, Neighbors const& near)
{
    if (RoundThreat(p, near) || OtherDuelPlayer(p, p->GetPosition(), 50.f))
        return false;
    std::list<Creature*> ambient;
    auto ambientCheck = [p](Creature* npc) {
        return npc->IsAlive() && npc->IsWithinDistInMap(p, 75.f);
    };
    Acore::CreatureListSearcher<decltype(ambientCheck)> scan(p, ambient, ambientCheck);
    Cell::VisitObjects(p, scan, 75.f);
    float distance = (cohort / 6) % 2 ? 26.f : 10.f;
    for (uint32 direction = 0; direction < 8; ++direction)
    {
        bool complete = true;
        for (uint32 i = 0; i < state.planned; ++i)
        {
            bool flank = PursuitTrial(state.order / 3) && state.order / 3 % 3 == 2;
            float heading = state.home.GetOrientation() + ((cohort + direction) % 8) * .78539816f
                + i * (flank ? float(M_PI) : 1.35f);
            float radius = state.layout == 6 && i == 2 ? 29.f : distance + i * 3.f;
            auto point = EqualGround(p, near, heading, radius);
            auto const* type = sObjectMgr->GetCreatureTemplate(state.opponents[i].model.entry);
            auto const* faction = type ? sFactionTemplateStore.LookupEntry(type->faction) : nullptr;
            if (!point || !faction || OtherDuelPlayer(p, *point, 45.f)
                || std::any_of(ambient.begin(), ambient.end(), [&](Creature* npc) {
                    auto const* other = npc->GetFactionTemplateEntry();
                    return other && npc->GetExactDist(*point) < 42.f
                        && (other->IsHostileTo(*faction) || faction->IsHostileTo(*other));
                }))
            {
                complete = false;
                break;
            }
            state.positions[i] = *point;
        }
        if (complete)
            return true;
    }
    return false;
}

inline void LogMassEnemy(Player* p, Creature* npc, uint32 expectedSpell, char const* event)
{
    Record(p, event, npc->GetEntry(), npc->GetLevel(), uint32(p->GetExactDist(npc)),
           npc->GetGUID().GetCounter(), npc->GetHealth(), nullptr, "mass");
    if (expectedSpell)
        Record(p, "mass_enemy_spell", expectedSpell, npc->GetEntry(), npc->GetLevel(),
               npc->GetGUID().GetCounter(), 0, nullptr, "mass");
}

inline void PullMassEnemy(Player* p, Creature* npc, Position at)
{
    npc->SetHomePosition(at);
    npc->NearTeleportTo(at);
    npc->AI()->AttackStart(p);
}

inline void QueueMassCleanup(Player* p, MassPractice const& state)
{
    if (!p->IsInWorld())
        return;
    for (auto const& npc : state.opponents)
        if (auto* mob = npc.guid && !npc.killed ? p->GetMap()->GetCreature(npc.guid) : nullptr)
            if (mob->IsAlive() && mob->ToTempSummon() && mob->GetEntry() == npc.model.entry)
                mob->DespawnOrUnsummon(Milliseconds(250));
}

inline bool MassSummonsRemain(Player* p, MassPractice const& state)
{
    for (auto const& npc : state.opponents)
        if (auto* mob = npc.guid && !npc.killed ? p->GetMap()->GetCreature(npc.guid) : nullptr)
            if (mob->IsAlive() && mob->ToTempSummon() && mob->GetEntry() == npc.model.entry)
                return true;
    return false;
}

#include "B5Progress.h"

inline void EndMass(Player* p, Member& member, MassPractice& state, MassOutcome outcome)
{
    if (!state.active)
        return;
    TraceV2::Write(p, member, state, "end", uint32(outcome));
    state.active = false;
    state.cleaned = false;
    state.recovery = 0;
    state.next = 3000;
    auto& practice = Local<Practice>(member);
    if (state.contact || outcome == MassOutcome::Kill || outcome == MassOutcome::Death)
        ++practice.fights;
    if (!SaveMassMarker(p, state))
        Record(p, "mass_marker_failed", state.serial);
    B5Progress::End(p, member, state);
    Record(p, "mass_end", state.serial, uint32(outcome), state.elapsed, MassGuid(state),
           p->GetPower(POWER_MANA), nullptr, "mass");
    if (state.fieldRetreat)
        Record(p, "mass_field_retreat_end", state.serial, uint32(outcome), state.elapsed, MassGuid(state),
               state.fieldWithdrawal ? uint32(p->GetExactDist(state.fieldDeparture) * 10.f) : 0, nullptr, "mass");
    QueueMassCleanup(p, state);
}

inline void InterruptMass(Player* p, Member& member, MassPractice& state, MassInterrupt reason,
                          ObjectGuid npc = {}, Unit const* actor = nullptr)
{
    if (!state.active)
        return;
    Record(p, "mass_interrupt", state.serial, uint32(reason), actor ? actor->GetEntry() : 0,
           npc.GetCounter(), actor ? actor->GetGUID().GetCounter() : 0, nullptr, "mass");
    EndMass(p, member, state, MassOutcome::Interrupted);
}

inline void PositionMassOpponents(MassPractice const& state, std::array<TempSummon*, 3> const& units, uint32 initial)
{
    for (uint32 i = 0; i < initial; ++i)
    {
        auto position = state.positions[i];
        units[i]->SetHomePosition(position);
        units[i]->NearTeleportTo(position);
    }
}

#include "BattleTrial.h"
#include "PairedTrial.h"

inline MassSetup StartMass(Player* p, PlayerbotAI* ai, Member& member, MassPractice& state,
                           Neighbors const& near, MassOpponent const& elite)
{
    uint32 cohort = state.order / 3;
    uint32 slot = uint32(member.index);
    auto level = p->GetLevel();
    bool hasElites = level < MassElites().size() && !MassElites()[level].empty();
    uint32 pattern = (hasElites ? cohort / 2 : cohort) + slot * 7;
    uint32 seed = MassHash(cohort ^ MassHash(slot + 1));
    state.opponents = {};
    state.hero = 0;
    auto* replay = PursuitTrial(cohort) ? nullptr : FieldReplay::Select(level, cohort);
    if (B5::Active() && !replay) return MassSetup::Catalog;
    if (replay)
        FieldReplay::Apply(*replay, state, pattern);
    else if (elite.entry)
    {
        state.layout = elite.kind == 2 ? 8 : 7;
        state.planned = 1;
        state.natural = false;
        state.opponents[0].model = elite;
    }
    else if (!PlanMassOpponents(p, state, pattern, seed))
        return MassSetup::Catalog;
    if (!FindMassArena(p, state, pattern, near))
        return MassSetup::Arena;
    // Balance the nearer spawn across both candidate indices, identically
    // within each triple. Preserve templates, line of sight and both distances.
    bool mirrored = BPosition::Natural() && state.planned == 2 && (MassHash(seed ^ 0x86bf3u) & 1u);
    if (mirrored) std::swap(state.positions[0], state.positions[1]);
    uint32 initial = state.layout == 6 ? 2 : state.planned;
    std::vector<Position> staged;
    for (uint32 i = 0; i < initial; ++i)
    {
        auto at = MassStaging(p, state.positions[i], staged);
        if (!at)
            return MassSetup::Staging;
        staged.push_back(*at);
    }
    std::array<TempSummon*, 3> units{};
    for (uint32 i = 0; i < initial; ++i)
    {
        units[i] = SpawnMassNative(p, state.opponents[i].model, staged[i], elite.entry != 0);
        if (!units[i])
        {
            for (auto* npc : units)
                if (npc)
                    npc->DespawnOrUnsummon(Milliseconds(250));
            return MassSetup::Spawn;
        }
        state.opponents[i].guid = units[i]->GetGUID();
    }
    if (FieldTrials())
    {
        PositionMassOpponents(state, units, initial);
        if (!FieldMatch::VerifyPull(p, member, state, units, initial, seed))
        {
            for (auto* npc : units)
                if (npc)
                    npc->DespawnOrUnsummon(Milliseconds(250));
            return MassSetup::StartMismatch;
        }
    }
    auto order = NextControlSequence(member, ControlSource::Mass);
    if (!order)
    {
        for (auto* npc : units)
            if (npc && !npc->IsInCombat())
                npc->UnSummon();
        return MassSetup::Persistence;
    }
    state.order = order;
    state.serial = uint32(member.index + 1) * 1000000 + order;
    BattleMode::Assign(member, state);
    state.arm = PairedTrial::Arm(member, order);
    state.elapsed = state.quiet = state.roots = state.controlClock = state.casterResponse = state.matchWait = 0;
    state.contact = state.addReleased = false;
    state.fieldRetreat = state.fieldWithdrawal = state.fieldCritical = state.fieldSeparated = false;
    state.fieldProgress = false;
    state.pursuitStart = state.pursuitIndex = 0;
    state.fieldReview = 0;
    state.fieldSeparatedAt = 0;
    state.active = true;
    state.cleaned = false;
    ++state.bouts;
    if (!SaveMassMarker(p, state))
    {
        for (auto* npc : units)
            if (npc)
                npc->DespawnOrUnsummon(Milliseconds(250));
        state.active = false;
        state.cleaned = true;
        Record(p, "mass_marker_failed", state.serial);
        return MassSetup::Persistence;
    }
    Local<Trail>(member) = Trail{};
    Local<Encounter>(member) = Encounter{};
    Local<RootTrial::Trial>(member) = RootTrial::Trial{};
    Local<Druid::CasterAttempt>(member) = Druid::CasterAttempt{};
    if (MassFieldTreatment(state.series))
        ResetFieldRotation(member);
    if (!FieldTrials())
        PositionMassOpponents(state, units, initial);
    PairedTrial::InitialMana(p, member, state);
    Record(p, "mass_begin", state.serial, state.arm, p->GetHealth(), MassGuid(state),
           p->GetPower(POWER_MANA), nullptr, "mass");
    if (BattleMode::Enabled())
    {
        auto const& a = Local<BattleMode::Assignment>(member);
        if (mirrored) Record(p, "b1_mirrored", state.serial, 1, 0, MassGuid(state), 0, nullptr, "b1");
        if (B5::Active())
        {
            Record(p, "b5_assignment", state.serial, a.search, cohort, MassGuid(state), level, nullptr, "b5");
            B5Progress::Begin(p, member, state);
        }
        Record(p, "b_assignment", state.serial, a.arm, a.variant, MassGuid(state), state.order, nullptr, "b");
    }
    LabRisk::Observe(p, state.serial, state.arm, units, initial);
    if (FieldTrials())
        FieldMatch::Save(p, member, state, "start", state.serial, state.arm, seed);
    Record(p, "mass_layout", state.serial, state.layout, state.planned, MassGuid(state), state.natural, nullptr, "mass");
    if (PursuitTrial(cohort))
        Record(p, "pursuit_layout", state.serial, cohort % 3, state.layout, MassGuid(state), 0, nullptr, "mass");
    if (replay)
        Record(p, "field_replay", replay->source, state.serial, replay->ranged, MassGuid(state), replay->count, nullptr, "mass");
    if (FieldTrials())
        Record(p, "mass_field_profile", state.serial, state.arm, uint32(MassFieldTreatment(state.series)),
               MassGuid(state), cohort, nullptr, "mass");
    for (uint32 i = 0; i < initial; ++i)
        LogMassEnemy(p, units[i], state.opponents[i].model.spell, "mass_enemy");
    if (elite.entry)
    {
        auto* npc = units[0];
        auto guid = MassGuid(state);
        Record(p, "mass_elite_opponent", npc->GetEntry(), npc->GetCreatureTemplate()->rank,
               npc->GetLevel(), guid, npc->GetMaxHealth(), nullptr, "mass");
        Record(p, "mass_elite_stats", npc->GetEntry(),
               uint32(std::max(0.f, npc->GetFloatValue(UNIT_FIELD_MINDAMAGE))),
               uint32(std::max(0.f, npc->GetFloatValue(UNIT_FIELD_MAXDAMAGE))), guid, 0, nullptr, "mass");
        Record(p, "mass_elite_hero", state.serial, p->GetMaxHealth(), p->GetArmor(),
               guid, p->GetMaxPower(POWER_MANA), nullptr, "mass");
        uint32 count = 0;
        for (auto const& [id, application] : p->GetAppliedAuras())
        {
            auto const* aura = application->GetBase();
            Record(p, "mass_elite_aura", id, uint32(std::max(0, aura->GetDuration())),
                   aura->GetStackAmount(), guid, 0, nullptr, "mass");
            ++count;
        }
        Record(p, "mass_elite_auras", state.serial, count, 0, guid, 0, nullptr, "mass");
    }
    Record(p, "mass_features", state.serial, initial, uint32(near.size()), MassGuid(state), 0, nullptr, "mass");
    TraceV2::Begin(p, member, state);
    if (PairedTrial::Begin(p, ai, member, state, units, initial, staged))
        return MassSetup::Ready;
    if (BPosition::NaturalPull(p, ai, member, state)) return MassSetup::Ready;
    for (uint32 i = 0; i < initial; ++i)
        units[i]->AI()->AttackStart(p);
    if (BattleMode::Positioning(member, state)) BPosition::Pull(p, ai, member, state, units[0]);
    else PracticeAttack(ai).Pull(units[0]);
    return MassSetup::Ready;
}

inline void SkipMassCohort(Player* p, Member const& member, MassPractice& state, MassSetup reason)
{
    uint32 first = state.order + 1;
    uint32 limit = state.order + (3u - state.order % 3u);
    while (state.order < limit)
    {
        uint32 next = NextControlSequence(member, ControlSource::Mass);
        if (!next || next <= state.order)
            break;
        state.order = next;
    }
    Record(p, "mass_cohort_skipped", uint32(member.index + 1) * 1000000 + first,
           state.order + 1 - first, uint32(reason), 0, state.layout, nullptr, "mass");
    state.failures = 0;
    ++state.badCohorts;
}

inline bool ReleaseMassAdd(Player* p, MassPractice& state)
{
    state.addReleased = true;
    auto staged = MassStaging(p, state.positions[2]);
    if (!staged)
        return false;
    auto* npc = SpawnMassNative(p, state.opponents[2].model, *staged);
    if (!npc)
        return false;
    state.opponents[2].guid = npc->GetGUID();
    PullMassEnemy(p, npc, state.positions[2]);
    LogMassEnemy(p, npc, state.opponents[2].model.spell, "mass_add");
    return true;
}

inline void MassKill(Player* p, Member& member, Creature const* killed)
{
    auto& state = Local<MassPractice>(member);
    if (!state.active || !killed)
        return;
    for (auto& npc : state.opponents)
        if (npc.guid == killed->GetGUID() && !npc.killed)
        {
            npc.killed = true;
            ++Local<Practice>(member).kills;
            Record(p, "mass_kill", killed->GetEntry(), killed->GetLevel(), state.elapsed,
                   npc.guid.GetCounter(), state.serial, nullptr, "mass");
            B5Progress::Kill(p, member, state, killed);
            break;
        }
    bool completed = std::all_of(state.opponents.begin(), state.opponents.begin() + state.planned,
                                 [](auto const& npc) { return npc.killed; });
    if (completed && BattleMode::Enabled() && std::any_of(p->getAttackers().begin(), p->getAttackers().end(),
        [&](auto* enemy) { return enemy->IsAlive() && !state.Includes(enemy->GetGUID()); }))
        return;
    if (completed)
        EndMass(p, member, state, MassOutcome::Kill);
    else if (state.layout == 6 && !state.addReleased && state.opponents[0].killed && state.opponents[1].killed)
    {
        Record(p, "mass_add_unavailable", state.serial, state.elapsed);
        EndMass(p, member, state, MassOutcome::Interrupted);
    }
}

inline void MassDeath(Player* p, Member& member, Creature const* killer)
{
    auto& state = Local<MassPractice>(member);
    if (killer && state.Includes(killer->GetGUID()))
        EndMass(p, member, state, MassOutcome::Death);
    else
        InterruptMass(p, member, state, MassInterrupt::OtherKiller, {}, killer);
}

inline void MassLogout(Player* p, Member& member)
{
    auto& state = Local<MassPractice>(member);
    InterruptMass(p, member, state, MassInterrupt::Logout);
}

inline bool MassSuppressFlee(Player* p)
{
    auto* member = p && p->getClass() == CLASS_DRUID ? Find(p) : nullptr;
    if (!member || CurrentExerciseMode() != ExerciseMode::Mass)
        return false;
    auto const& state = Local<MassPractice>(*member);
    return state.active && FieldMatch::CurrentArm(state) == 3;
}

inline Creature* ObserveMassBattle(Player* p, MassPractice& state)
{
    Creature* caster = nullptr;
    state.contact |= std::any_of(p->getAttackers().begin(), p->getAttackers().end(), [&state](Unit* enemy) {
        return state.Includes(enemy->GetGUID());
    });
    for (auto& npc : state.opponents)
    {
        auto* creature = npc.guid && !npc.killed ? p->GetMap()->GetCreature(npc.guid) : nullptr;
        if (creature && creature->GetVictim() == p && creature->IsInCombat())
            state.contact = true;
        auto* cast = creature ? Druid::HostileCast(p, creature) : nullptr;
        uint32 spell = cast ? cast->GetSpellInfo()->Id : 0;
        if (spell && spell != npc.observedSpell)
            Record(p, "mass_hostile_cast", spell, creature->GetEntry(), uint32(cast->GetCastTimeRemaining()),
                   npc.guid.GetCounter(), creature->GetHealth(), nullptr, "mass");
        npc.observedSpell = spell;
        if (spell && !caster)
            caster = creature;
    }
    return caster;
}

inline bool MassAnswerCaster(Player* p, PlayerbotAI* ai, Member& member, Creature* caster, uint32 elapsed)
{
    DruidCasterObserve(p, caster, elapsed);
    auto const incoming = Local<Encounter>(member).incoming;
    if (p->getAttackers().size() == 1)
        return DruidCasterExercise(p, ai, caster, incoming, elapsed);
    auto& trial = Local<Druid::CasterAttempt>(member);
    auto& tactics = Local<Druid::Tactics>(member);
    auto* cast = Druid::HostileCast(p, caster);
    if (!cast || cast != trial.observed || trial.response || !p->getAttackers().count(caster)
        || p->GetHealthPct() < 80.f || incoming >= 3.f || !Druid::CanAct(p, tactics))
        return false;
    if (Druid::InBear(p) && p->IsWithinMeleeRange(caster)
        && Druid::AnswerCast(p, ai, caster, *cast, tactics, trial, Druid::Bash, Druid::CasterResponse::Stun))
        return true;
    return Druid::StompCaster(p, ai, caster, *cast, tactics, trial, incoming);
}

inline bool MassRootThird(Player* p, PlayerbotAI* ai, Member& member, MassPractice& state)
{
    if (state.roots || p->getAttackers().size() != 3 || p->GetHealthPct() < 80.f
        || Local<Encounter>(member).incoming >= 3.f || p->isMoving())
        return false;
    auto& tactics = Local<Druid::Tactics>(member);
    auto const* spell = Druid::Learned(p, RootTrial::EntanglingRoots);
    auto* primary = p->GetVictim();
    if (!RootTrial::Attacking(p, primary) || !Druid::Ready(p, spell) || !Druid::CanAct(p, tactics))
        return false;
    for (auto* add : p->getAttackers())
    {
        if (!state.Includes(add->GetGUID()) || !RootTrial::CanRootAdd(p, primary, add, spell))
            continue;
        Record(p, "mass_decision", state.serial, 1, add->GetHealth(), add->GetGUID().GetCounter(),
               p->GetPower(POWER_MANA), nullptr, "mass");
        state.roots = spell->Id; // One independent attempt in the three-target arm.
        if (!Druid::Cast(p, ai, tactics, RootTrial::EntanglingRoots, add, add))
            return false;
        Record(p, "mass_control", spell->Id, 1, add->GetHealth(), add->GetGUID().GetCounter(),
               p->GetPower(POWER_MANA), nullptr, "mass");
        return true;
    }
    return false;
}

#include "GuardedFight.h"
#include "FieldOffense.h"
#include "BCombat.h"
#include "BResume.h"
#include "B5Attack.h"

inline void LogMassFieldDecision(Player* p, MassPractice const& state, char const* event)
{
    Record(p, event, state.serial, state.elapsed, p->GetHealth(), MassGuid(state),
           uint32(p->getAttackers().size()), nullptr, "mass");
    for (auto const& enemy : state.opponents)
        if (auto* npc = enemy.guid && !enemy.killed ? p->GetMap()->GetCreature(enemy.guid) : nullptr)
        {
            auto* cast = Druid::HostileCast(p, npc);
            Record(p, "mass_field_context", state.serial, npc->GetHealth(), uint32(p->GetExactDist(npc) * 10.f),
                   enemy.guid.GetCounter(), cast ? cast->GetSpellInfo()->Id : 0, nullptr, "mass");
        }
    auto* cast = p->GetCurrentSpell(CURRENT_GENERIC_SPELL);
    auto* target = p->GetVictim();
    Record(p, "mass_field_context_self", state.serial, p->GetPower(POWER_MANA),
           uint32(Watch(p, 35.f).size()), target ? target->GetGUID().GetCounter() : 0,
           cast ? cast->GetSpellInfo()->Id : 0, nullptr, "mass");
}

inline void ConfirmFieldEscape(Player* p, PlayerbotAI* ai, Member& member, MassPractice& state,
                               bool separated, uint32 elapsed)
{
    if (!separated)
    {
        state.fieldSeparated = false;
        if (state.quiet >= 5000)
            InterruptMass(p, member, state, MassInterrupt::NoSeparation);
        return;
    }
    if (!state.fieldSeparated)
    {
        state.fieldSeparated = true;
        state.fieldSeparatedAt = state.elapsed;
        state.fieldReview = 0;
        ClearPracticeTargets(p, ai);
        Record(p, "mass_field_separated", state.serial, state.elapsed, state.quiet,
               MassGuid(state), 0, nullptr, "mass");
    }
    uint32 clearFor = state.elapsed - state.fieldSeparatedAt;
    if (clearFor < 10000)
    {
        if (MassFieldTreatment(state.series)
            && (state.quiet < 3500 || Local<FieldMedicine::State>(member).recovery.spell))
        {
            bool safe = !p->isMoving() && !RoundThreat(p, Watch(p, 35.f));
            if (safe && state.quiet < 3500 && p->GetHealthPct() <= 80.f && p->GetShapeshiftForm() != FORM_NONE)
                ai->RemoveShapeshift();
            FieldMedicine::Tick(p, ai, member, elapsed, safe);
        }
        return;
    }
    if (clearFor < state.fieldReview)
        return;
    auto nearby = Watch(p, 50.f);
    auto* threat = RoundThreat(p, nearby);
    bool stable = StableRoundGround(p) && !p->isMoving();
    if (stable && !threat)
    {
        EndMass(p, member, state, MassOutcome::Escape);
        return;
    }
    auto* cast = p->GetCurrentSpell(CURRENT_GENERIC_SPELL);
    if (!cast)
        cast = p->GetCurrentSpell(CURRENT_CHANNELED_SPELL);
    Record(p, "mass_field_escape_pending", state.serial, state.quiet, threat ? threat->GetEntry() : 0,
           threat ? threat->GetGUID().GetCounter() : 0, cast ? cast->GetSpellInfo()->Id : 0, nullptr, "mass");
    if (clearFor >= 17000)
        InterruptMass(p, member, state, MassInterrupt::NoSeparation, {}, threat);
    else
    {
        state.fieldReview = clearFor + 1000;
        if (stable && threat)
            MoveToRoundExit(p, Local<Trail>(member), nearby, threat);
    }
}

inline void ObserveMassCriticalRisk(Player* p, MassPractice const& state)
{
    if (!FieldMatch::DeferredDecision())
        return;
    std::array<Creature*, 3> enemies{};
    uint32 n = 0;
    for (uint32 i = 0; i < state.planned; ++i)
    {
        auto const& opponent = state.opponents[i];
        if (auto* enemy = opponent.guid && !opponent.killed ? p->GetMap()->GetCreature(opponent.guid) : nullptr;
            enemy && enemy->IsAlive())
            enemies[n++] = enemy;
    }
    LabRisk::Observe(p, state.serial, state.arm, enemies, n, state.elapsed);
}

inline bool AdvanceMass(Player* p, PlayerbotAI* ai, Member& member, MassPractice& state, uint32 elapsed)
{
    if (PairedTrial::Tick(p, ai, member, state, elapsed))
        return true;
    state.elapsed += elapsed;
    TraceV2::Sample(p, member, state);
    if (state.pursuitStart && p->IsAlive())
        DecisionContext::Follow(p, state);
    bool engaged = p->IsInCombat() || !p->getAttackers().empty();
    if (engaged)
        LabCombatStep(p->getAttackers().size() > 1 || p->GetHealthPct() < 65.f);
    if (state.fieldWithdrawal && !state.fieldProgress && p->GetExactDist(state.fieldDeparture) >= 2.f)
    {
        state.fieldProgress = true;
        TraceV2::Write(p, member, state, "progress");
        Record(p, "mass_field_progress", state.serial, state.elapsed,
               uint32(p->GetExactDist(state.fieldDeparture) * 10.f), MassGuid(state),
               uint32(p->getAttackers().size()), nullptr, "mass");
    }
    if (engaged && BattleMode::Enabled()) BCombat::Rescue(p, ai, member, state);
    Protect(p, ai, member, elapsed, engaged,
            MassFieldTreatment(state.series) && engaged && FieldMedicine::WaitForHealTick(p, member));
    if (state.layout >= 7 && engaged)
        EliteCombatSupply(p, ai, member);
    if (engaged && state.fieldSeparated)
    {
        Record(p, "mass_field_reaggro", state.serial, state.elapsed, state.quiet, MassGuid(state),
               uint32(p->getAttackers().size()), nullptr, "mass");
        for (auto* attacker : p->getAttackers())
            Record(p, "mass_field_reaggro_source", state.serial, attacker->GetEntry(),
                   state.Includes(attacker->GetGUID()), attacker->GetGUID().GetCounter(),
                   uint32(p->GetExactDist(attacker) * 10.f), nullptr, "mass");
        state.fieldSeparated = false;
    }
    for (auto* enemy : p->getAttackers())
        if (!state.Includes(enemy->GetGUID()))
        {
            if (BCombat::Extra(p, member, state, enemy)) continue;
            InterruptMass(p, member, state, MassInterrupt::HeroAttacker, {}, enemy);
            return true;
        }
    for (auto const& npc : state.opponents)
    {
        if (!npc.guid || npc.killed)
            continue;
        auto* creature = p->GetMap()->GetCreature(npc.guid);
        if (!creature || !creature->IsAlive())
        {
            InterruptMass(p, member, state, creature ? MassInterrupt::UncreditedDeath : MassInterrupt::MissingNPC, npc.guid);
            return true;
        }
        if (auto* victim = creature->GetVictim(); victim && victim != p)
        {
            InterruptMass(p, member, state, MassInterrupt::OtherVictim, npc.guid, victim);
            return true;
        }
        for (auto* attacker : creature->getAttackers())
            if (attacker != p)
            {
                InterruptMass(p, member, state, MassInterrupt::OtherAttacker, npc.guid, attacker);
                return true;
            }
    }
    if (BattleMode::Enabled() && !engaged && state.planned && std::all_of(state.opponents.begin(),
        state.opponents.begin() + state.planned, [](auto const& npc) { return npc.killed; }))
    {
        EndMass(p, member, state, MassOutcome::Kill);
        return true;
    }
    auto* caster = ObserveMassBattle(p, state);
    BPosition::NaturalWatch(p, ai, member, state, engaged, elapsed);
    if (!engaged && BPosition::AwaitingPull(member, state)) return true;
    if (BCombat::Resume(p, ai, member, state, engaged)) return true;
    if (state.layout == 6 && state.contact && engaged && !state.addReleased && state.elapsed >= 4500)
        if (!ReleaseMassAdd(p, state))
        {
            Record(p, "mass_add_unavailable", state.serial, state.elapsed);
            InterruptMass(p, member, state, MassInterrupt::AddUnavailable);
            return true;
        }
    auto& trail = Local<Trail>(member);
    if (FieldTrials() && engaged)
    {
        auto& encounter = Local<Encounter>(member);
        if (!state.fieldCritical && (p->GetHealthPct() <= 35.f || encounter.Losing(p)))
        {
            state.fieldCritical = true;
            TraceV2::Write(p, member, state, "critical");
            if (PursuitTrial((state.order - 1) / 3))
            {
                state.pursuitStart = state.elapsed;
                DecisionContext::Follow(p, state);
            }
            LogMassFieldDecision(p, state, "mass_field_critical");
            FieldMatch::Checkpoint(p, member, state);
            ObserveMassCriticalRisk(p, state);
        }
    }
    if (state.contact && !engaged)
    {
        state.quiet += elapsed;
        if (state.quiet >= 1800)
        {
            bool separated = true;
            for (auto const& npc : state.opponents)
                if (auto* mob = npc.guid && !npc.killed ? p->GetMap()->GetCreature(npc.guid) : nullptr)
                    separated &= p->GetExactDist(mob) > 12.f && !mob->IsInCombat();
            if (FieldTrials())
                ConfirmFieldEscape(p, ai, member, state, separated, elapsed);
            else if (separated)
                EndMass(p, member, state, MassOutcome::Escape);
            else
                InterruptMass(p, member, state, MassInterrupt::NoSeparation);
            return true;
        }
    }
    else
        state.quiet = 0;
    if (state.elapsed >= 90000 || (!state.contact && state.elapsed >= 12000))
    {
        EndMass(p, member, state, state.contact ? MassOutcome::Timeout : MassOutcome::NoContact);
        return true;
    }
    if (engaged && PairedTrial::Control(p, ai, member, state, elapsed))
    {
        trail.Update(p, elapsed);
        return true;
    }
    if (MassFieldTreatment(state.series) && engaged)
    {
        bool safeWindow = std::none_of(state.opponents.begin(), state.opponents.end(), [&](auto const& enemy) {
            auto* npc = enemy.guid && !enemy.killed ? p->GetMap()->GetCreature(enemy.guid) : nullptr;
            return npc && (p->GetExactDist(npc) < 12.f || Druid::HostileCast(p, npc)
                || enemy.model.kind == 2 || !npc->HasAuraType(SPELL_AURA_MOD_ROOT));
        });
        if (FieldMedicine::Tick(p, ai, member, elapsed, safeWindow) || FieldRotation(p, ai, member, elapsed))
        {
            trail.Update(p, elapsed);
            return true;
        }
    }
    if (engaged && B5::Active() && B5::Attack(p, ai, member, state))
    {
        trail.Update(p, elapsed);
        return true;
    }
    if (engaged && BattleMode::Enabled())
        if (auto decision = BCombat::Tick(p, ai, member, state, elapsed)) return *decision;
    bool const holding = BPosition::Holding(p, member);
    uint32 const arm = holding ? 1u : FieldMatch::CurrentArm(state);
    if (arm == 3)
    {
        trail.Update(p, elapsed);
        return engaged && FieldOffense::Tick(p, ai, member, state);
    }
    if (arm == 2 && engaged)
    {
        state.controlClock -= std::min(state.controlClock, elapsed);
        if (caster && !MassFieldTreatment(state.series))
        {
            if (!state.controlClock)
            {
                state.controlClock = 2000;
                Record(p, "mass_decision", state.serial, 2, caster->GetHealth(), caster->GetGUID().GetCounter(),
                       p->GetPower(POWER_MANA), nullptr, "mass");
            }
            if (MassAnswerCaster(p, ai, member, caster, elapsed))
            {
                uint32 response = Local<Druid::CasterAttempt>(member).response;
                if (response && state.casterResponse != response)
                {
                    Record(p, "mass_control", response, 2, caster->GetHealth(), caster->GetGUID().GetCounter(),
                           p->GetPower(POWER_MANA), nullptr, "mass");
                    state.controlClock = 2000;
                    state.casterResponse = response;
                }
                trail.Update(p, elapsed);
                return true;
            }
        }
        if (MassRootThird(p, ai, member, state))
        {
            trail.Update(p, elapsed);
            return true;
        }
        if (!state.roots)
        {
            auto opportunity = RootTrial::FindOpportunity(p, ai, member);
            if (opportunity.spell && opportunity.secondary)
                Record(p, "mass_decision", state.serial, 1, opportunity.secondary->GetHealth(),
                       opportunity.secondary->GetGUID().GetCounter(), p->GetPower(POWER_MANA), nullptr, "mass");
        }
        auto step = ControlTrial(p, ai, member, elapsed);
        auto const& roots = Local<RootTrial::Trial>(member);
        if (roots.spell && roots.secondary && state.roots != roots.spell)
        {
            state.roots = roots.spell;
            auto* target = p->GetMap()->GetCreature(roots.secondary);
            Record(p, "mass_control", roots.spell, 1, target ? target->GetHealth() : 0,
                   roots.secondary.GetCounter(), p->GetPower(POWER_MANA), nullptr, "mass");
        }
        if (step != ControlStep::NormalDefense)
        {
            trail.Update(p, elapsed);
            return step == ControlStep::HoldTick;
        }
    }
    if (engaged && arm == 2 && MassFieldTreatment(state.series)
        && GuardedFight::Continue(p, member, state.elapsed, state.serial))
    {
        trail.Update(p, elapsed);
        DruidTacticsUpdate(p, ai, member, elapsed, true);
        return DruidCombat(p, ai, Local<Encounter>(member).incoming);
    }
    if (FieldTrials() && engaged && !state.fieldRetreat
        && (trail.retreating || Local<Encounter>(member).Losing(p)))
    {
        state.fieldRetreat = true;
        LogMassFieldDecision(p, state, "mass_field_retreat");
    }
    bool taken = TravelSafety(p, ai, member, elapsed, engaged || p->GetVictim(), false, PairedTrial::Challenge() || BattleMode::Enabled());
    if (state.fieldRetreat && !state.fieldWithdrawal && trail.retreating && trail.moving && p->isMoving())
    {
        state.fieldWithdrawal = true;
        TraceV2::Write(p, member, state, "withdrawal");
        state.fieldDeparture = p->GetPosition();
        Record(p, "mass_field_withdrawal", state.serial, state.elapsed, p->GetHealth(), MassGuid(state),
               uint32(p->getAttackers().size()), nullptr, "mass");
    }
    return taken || holding || (engaged && arm == 2 && FieldOffense::Tick(p, ai, member, state));
}

inline bool RecoverMass(Player* p, PlayerbotAI* ai, Member& member, Practice& practice,
                        MassPractice& state, Neighbors const& near, uint32 elapsed)
{
    if (!state.cleaned)
    {
        CancelControlTrial(p, ai, member);
        if ((!p->IsInCombat() && p->getAttackers().empty())
            || (p->GetVictim() && state.Includes(p->GetVictim()->GetGUID())
                && std::all_of(p->getAttackers().begin(), p->getAttackers().end(), [&state](Unit* enemy) {
                    return state.Includes(enemy->GetGUID());
                })))
            ClearPracticeTargets(p, ai);
        state.cleaned = true;
    }
    bool engaged = p->IsInCombat() || !p->getAttackers().empty();
    Protect(p, ai, member, elapsed, engaged);
    if (MassSummonsRemain(p, state))
    {
        if (!state.next)
        {
            QueueMassCleanup(p, state);
            state.next = 3000;
            Record(p, "mass_cleanup_wait", state.serial, state.recovery, 0, MassGuid(state), 0, nullptr, "mass");
        }
        return engaged && TravelSafety(p, ai, member, elapsed, true);
    }
    if (!StableRoundGround(p))
        return TravelSafety(p, ai, member, elapsed, engaged || p->GetVictim());
    if (auto* threat = RoundThreat(p, near))
    {
        auto& trail = Local<Trail>(member);
        if (trail.moving && p->isMoving())
            return TravelSafety(p, ai, member, elapsed, false);
        if (p->isMoving() || state.next)
            return false;
        state.next = state.recovery < 30000 ? 2500 : 7500;
        if (MoveToRoundExit(p, trail, near, threat))
        {
            state.leftUnsafe = true;
            Record(p, "mass_recovery_exit", state.serial, state.recovery, threat->GetEntry(),
                   threat->GetGUID().GetCounter(), 0, nullptr, "mass");
            return true;
        }
        Record(p, "mass_recovery_unsafe", state.serial, state.recovery, threat->GetEntry(),
               threat->GetGUID().GetCounter(), 0, nullptr, "mass");
        return false;
    }
    if (state.leftUnsafe && !p->isMoving())
    {
        state.leftUnsafe = false;
        state.home = p->GetPosition();
        Record(p, "mass_recovery_rebase", state.serial, state.recovery, 0, MassGuid(state), 0, nullptr, "mass");
    }
    uint32 cohort = state.order / 3;
    auto elite = ScheduleElite(p->GetLevel(), uint32(member.index), cohort);
    bool eliteHero = MassEliteHero(state.series);
    bool treated = FieldTrials() && (FieldMatch::DeferredDecision() || MassArm(member, state.order + 1) != 1);
    MassSeries desired = elite.entry ? MassSeries::Elite : MassSeries::Ordinary;
    if (FieldTrials())
        desired = elite.entry ? (treated ? MassSeries::FieldEliteTreated : MassSeries::FieldEliteUsual)
                              : (treated ? MassSeries::FieldTreated : MassSeries::FieldUsual);
    if (FieldTrials() && !state.bouts && state.recovery >= 120000)
    {
        Record(p, "mass_match_admission_timeout", state.order + 1, FieldMatch::HeroMismatch(p, state),
               state.recovery, 0, uint32(desired), nullptr, "mass");
        SkipMassCohort(p, member, state, MassSetup::StartMismatch);
        if (eliteHero)
            EliteCleanup(p, member);
        return FinishRound(p, member, practice, uint32(std::time(nullptr) - practice.started));
    }
    if (state.bouts >= 6 || (state.bouts && state.recovery >= 120000)
        || (state.series != MassSeries::New && state.series != desired)
        || (eliteHero && state.eliteCohort != cohort + 1))
    {
        if (eliteHero)
            EliteCleanup(p, member);
        return FinishRound(p, member, practice, uint32(std::time(nullptr) - practice.started));
    }
    if (state.badCohorts >= 3 && !state.next)
    {
        Record(p, "mass_slot_retry", p->GetLevel(), state.badCohorts, uint32(member.index + 1),
               0, state.order, nullptr, "mass");
        state.next = 30000;
        state.badCohorts = 0;
        return false;
    }
    if (p->GetExactDist(state.home) > (FieldTrials() ? FieldMatch::StartDistance : 5.f))
    {
        auto& trail = Local<Trail>(member);
        if (trail.moving && p->isMoving())
            return TravelSafety(p, ai, member, elapsed, false);
        if (state.next)
            return false;
        state.next = 1500;
        Movement::PointsArray route{LocationOf(p)};
        G3D::Vector3 at(state.home.GetPositionX(), state.home.GetPositionY(), state.home.GetPositionZ());
        if (!AppendLeg(p, route, at) || Additional(p, near, route))
            return false;
        trail.moving = 16000;
        trail.check = 200;
        p->GetMotionMaster()->MoveSplinePath(&route);
        return true;
    }
    bool restored = p->GetHealthPct() >= 98.f
        && uint64(p->GetPower(POWER_MANA)) * 100 >= uint64(p->GetMaxPower(POWER_MANA)) * 95;
    // During controlled setup keep ownership while regenerating. Returning
    // to the normal idle AI here lets it cancel and re-cast the assigned form.
    bool const holdingForm = FieldTrials() && !engaged && !p->isMoving()
        && p->GetShapeshiftForm() == FORM_TRAVEL && FieldMatch::ExpectedForm(p) == FORM_TRAVEL;
    if (state.next && holdingForm)
        return true;
    if (state.next || p->isMoving() || (!FieldTrials() && !restored && !state.preparingElite))
        return false;
    if (FieldTrials())
    {
        auto mismatch = FieldMatch::HeroMismatch(p, state);
        if (mismatch && !state.matchWait)
            Record(p, "mass_match_wait", state.order + 1, mismatch, p->GetHealth(), 0, p->GetPower(POWER_MANA), nullptr, "mass");
        state.matchWait = mismatch ? state.matchWait + elapsed : 0;
        if (FieldMatch::PreparePosition(p, state))
            return true;
    }
    if (state.series == MassSeries::New)
    {
        state.series = desired;
        state.eliteCohort = elite.entry ? cohort + 1 : 0;
        if ((elite.entry || FieldTrials()) && !SaveMassMarker(p, state))
        {
            state.series = MassSeries::New;
            state.eliteCohort = 0;
            state.next = 3000;
            Record(p, "mass_marker_failed", state.serial);
            return false;
        }
    }
    if (treated)
    {
        if (FieldTrials() && !Local<FieldMedicine::State>(member).supplied
            && FieldMatch::PrepareForm(p, ai, state, FORM_NONE))
            return true;
        FieldMedicine::Prepare(p, member);
        if (FieldMedicine::AwaitStock(p, member, elapsed))
            return true;
        if (!FieldTrials() && !restored)
            return false;
    }
    if (elite.entry)
    {
        state.preparingElite = true;
        auto prepared = ElitePrepare(p, ai, member, elapsed, elite.kind == 2);
        if (prepared == EliteSupplyStatus::Waiting)
            return true;
        if (prepared == EliteSupplyStatus::Unavailable)
        {
            Record(p, "mass_setup_failed", p->GetLevel(), elite.kind == 2 ? 8 : 7,
                   uint32(MassSetup::Preparation), 0, 1, nullptr, "mass");
            SkipMassCohort(p, member, state, MassSetup::Preparation);
            EliteCleanup(p, member);
            return FinishRound(p, member, practice, uint32(std::time(nullptr) - practice.started));
        }
        if (!FieldTrials() && !restored)
            return false;
        state.preparingElite = false;
    }
    if (FieldTrials())
    {
        if (FieldMatch::PrepareForm(p, ai, state, FieldMatch::ExpectedForm(p)))
            return true;
        if (auto mismatch = FieldMatch::HeroMismatch(p, state))
            return holdingForm && !(mismatch & ~(FieldMatch::Resources | FieldMatch::GlobalCooldown));
    }
    auto setup = StartMass(p, ai, member, state, near, elite);
    if (setup == MassSetup::Ready)
    {
        state.failures = 0;
        state.badCohorts = 0;
        return true;
    }
    state.next = 2500;
    ++state.failures;
    Record(p, "mass_setup_failed", p->GetLevel(), state.layout, uint32(setup), 0, state.failures, nullptr, "mass");
    if (state.failures >= 3)
        SkipMassCohort(p, member, state, setup);
    return false;
}

inline bool MassTick(Player* p, PlayerbotAI* ai, Member& member, Practice& practice, uint32 elapsed)
{
    auto& state = Local<MassPractice>(member);
    if (!state.loaded)
    {
        state.loaded = true;
        auto const& profile = Training::Profiles<Size>(Root)[member.index];
        state.home.Relocate(profile.x, profile.y, profile.z, FieldTrials() ? 0.f : p->GetOrientation());
        state.next = 1000;
        std::ifstream(MassCursor(member)) >> state.order;
        std::ifstream marker(MassMarker(p));
        if (marker >> state.serial >> state.arm >> state.hero >> state.active >> state.bouts)
        {
            marker >> practice.fights >> practice.kills;
            uint32 series = 0;
            if (marker >> series >> state.eliteCohort && series <= uint32(MassSeries::FieldEliteTreated))
                state.series = MassSeries(series);
            else if (state.bouts)
                state.series = MassSeries::Ordinary;
            if (state.active)
            {
                Record(p, "mass_restart_interrupted", state.serial, state.arm, 0, state.hero, 0, nullptr, "mass");
                EndMass(p, member, state, MassOutcome::Interrupted);
            }
        }
    }
    if (state.active)
        return AdvanceMass(p, ai, member, state, elapsed);
    state.recovery += elapsed;
    state.next -= std::min(state.next, elapsed);
    if (state.cleaned && state.next && !p->IsInCombat() && p->getAttackers().empty())
        return false;
    return RecoverMass(p, ai, member, practice, state, Watch(p, 90.f), elapsed);
}
