#pragma once
#include "ActionSignals.h"
#include "DecisionWeights.h"

// Local laboratory only. A probe evaluates a short corridor, never issues movement.
namespace DecisionContext
{
using Extras = std::array<double, 15>;

struct Exits
{
    unsigned passable = 0, clear = 0;
    float gain = 0;
};

inline float Nearest(std::array<Creature*, 3> const& enemies, uint32 n, G3D::Vector3 at)
{
    float nearest = 1000.f;
    for (uint32 i = 0; i < n; ++i)
        nearest = std::min(nearest, (LocationOf(enemies[i]) - at).length());
    return nearest;
}

inline Exits Probe(Player* p, std::array<Creature*, 3> const& enemies, uint32 n, Neighbors const& near)
{
    auto start = LocationOf(p);
    float before = Nearest(enemies, n, start);
    Exits result;
    PathGenerator ground(p);
    for (unsigned i = 0; i < 8; ++i)
    {
        float angle = i * .785398163f;
        G3D::Vector3 step(2.f * std::cos(angle), 2.f * std::sin(angle), 0.f);
        Movement::PointsArray path{start};
        bool clear = true;
        for (unsigned j = 0; j < 6; ++j)
        {
            auto end = path.back() + step;
            if (!GroundEdge(p, ground, path.back(), end))
                break;
            clear &= ClearEdge(p, near, path.back(), end, false);
            path.push_back(end);
        }
        if (path.size() != 7)
            continue;
        ++result.passable;
        if (!clear || Additional(p, near, path))
            continue;
        float gain = Nearest(enemies, n, path.back()) - before;
        result.gain = std::max(result.gain, gain);
        if (gain >= 3.f)
            ++result.clear;
    }
    return result;
}

inline Extras Capture(Player* p, Member const& member, MassPractice const& state,
                      std::array<Creature*, 3> const& enemies, uint32 n)
{
    auto near = Watch(p, 55.f);
    near.remove_if([&](Creature* npc) { return state.Includes(npc->GetGUID()); });
    auto exits = Probe(p, enemies, n, near);
    auto abilities = ActionSignals::Resources(p, enemies, n);
    auto const& combat = Local<Encounter>(member);
    Extras x{};
    std::copy(abilities.begin(), abilities.end(), x.begin());
    x[8] = combat.incoming;
    x[9] = combat.outgoing / std::max(1u, p->GetMaxHealth());
    x[10] = exits.passable;
    x[11] = exits.clear;
    x[12] = exits.gain;
    x[13] = near.size();
    x[14] = 1.;
    for (uint32 i = 0; i < n; ++i)
        x[14] = std::min(x[14], double(enemies[i]->GetHealth()) / std::max(1u, enemies[i]->GetMaxHealth()));
    return x;
}

inline void Forecast(std::ostream& out, RiskWeights::Input base, Extras const& extras)
{
    DecisionWeights::Input input{};
    static_assert(DecisionWeights::Input{}.size() == RiskWeights::Input{}.size() + Extras{}.size() + 4);
    std::copy(extras.begin(), extras.end(), input.begin() + base.size());
    // A temporary free cast doesn't imply hundreds of future heals.
    input[base.size() + 1] = std::min(20., extras[1]);
    out << ",\"context_predictions_v1\":[";
    for (unsigned i = 0; i < 3; ++i)
    {
        base[0] = i == 1;
        base[1] = i == 2;
        std::copy(base.begin(), base.end(), input.begin());
        auto mlp = RiskWeights::Predict(base);
        auto trees = RiskWeights::Boost(base);
        unsigned j = base.size() + extras.size();
        for (double value : {mlp[0], mlp[2], trees[0], trees[2]})
            input[j++] = LabRisk::ppm(value) / 1000000.;
        auto neural = DecisionWeights::Predict(input);
        auto boost = DecisionWeights::Boost(input);
        out << (i ? ",[" : "[") << neural[0] << ',' << neural[2] << ','
            << boost[0] << ',' << boost[2] << ']';
    }
    out << ']';
}

inline uint32 Living(Player* p, MassPractice const& state, std::array<Creature*, 3>& enemies)
{
    uint32 n = 0;
    for (auto const& npc : state.opponents)
        if (npc.guid && !npc.killed)
            if (auto* unit = p->GetMap()->GetCreature(npc.guid); unit && unit->IsAlive())
                enemies[n++] = unit;
    return n;
}

inline void Follow(Player* p, MassPractice& state)
{
    constexpr uint32 at[] = {0, 1000, 3000, 6000, 10000, 20000, 30000};
    uint32 age = state.elapsed - state.pursuitStart;
    if (state.pursuitIndex >= std::size(at) || age < at[state.pursuitIndex])
        return;
    while (state.pursuitIndex < std::size(at) && age >= at[state.pursuitIndex])
        ++state.pursuitIndex;
    std::array<Creature*, 3> enemies{};
    uint32 n = Living(p, state, enemies);
    if (!n)
        return;
    auto near = Watch(p, 55.f);
    near.remove_if([&](Creature* npc) { return state.Includes(npc->GetGUID()); });
    auto exits = Probe(p, enemies, n, near);
    uint32 distance = uint32(Nearest(enemies, n, LocationOf(p)) * 100.f + .5f);
    uint32 casts = 0;
    for (uint32 i = 0; i < n; ++i)
        casts += bool(Druid::HostileCast(p, enemies[i]));
    Record(p, "pursuit_gap", state.serial, age, distance, MassGuid(state),
           uint32(p->getAttackers().size()), nullptr, "mass");
    Record(p, "pursuit_exits", state.serial, exits.passable, exits.clear, MassGuid(state),
           uint32(near.size()), nullptr, "mass");
    Record(p, "pursuit_casts", state.serial, casts, state.fieldWithdrawal, MassGuid(state),
           n, nullptr, "mass");
}

inline void Write(std::ostream& out, Player* p, Member const& member, MassPractice const& state)
{
    std::array<Creature*, 3> enemies{};
    uint32 n = Living(p, state, enemies);
    if (!n)
        return;
    auto x = Capture(p, member, state, enemies, n);
    auto precision = out.precision(17);
    out << ",\"context_v1\":[";
    for (unsigned i = 0; i < x.size(); ++i)
        out << (i ? "," : "") << x[i];
    out << ']';
    std::optional<uint32> elapsed;
    if (state.fieldCritical)
        elapsed = state.elapsed;
    Forecast(out, LabRisk::Inputs(p, enemies, n, elapsed), x);
    out.precision(precision);
}
}
