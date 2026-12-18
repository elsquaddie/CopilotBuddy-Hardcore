#pragma once

// Included inside BuddyHardcore. Only templates validated against the loaded
// catalogs can be replayed. A row describes a start, never an injected result.
namespace FieldReplay
{
struct Scenario
{
    uint32 source = 0, layout = 0, ranged = 0, count = 0;
    std::array<MassOpponent, 3> models{};
};
using Plans = std::array<std::vector<Scenario>, 31>;

inline bool ReadModels(std::istream& file, Scenario& plan, uint32 hero)
{
    bool elite = plan.layout >= 7;
    auto const& catalog = elite ? MassElites() : MassOpponents();
    for (uint32 i = 0; i < plan.count; ++i)
    {
        uint32 entry, level;
        if (!(file >> entry >> level) || level < 6 || level > 30 || (elite && level != hero))
            return false;
        auto const& rows = catalog[level];
        auto it = std::find_if(rows.begin(), rows.end(), [entry](auto const& row) { return row.entry == entry; });
        if (it == rows.end() || (elite && (it->kind == 2) != (plan.layout == 8)))
            return false;
        plan.models[i] = *it;
    }
    return true;
}

inline Plans Load()
{
    std::ifstream file(std::string(Root) + "field-trials");
    std::string source;
    Plans plans;
    file >> source;
    uint32 hero;
    Scenario plan;
    while (file >> hero >> plan.source >> plan.layout >> plan.ranged >> plan.count)
    {
        if (hero < 6 || hero > 30 || !plan.source || plan.layout < 1 || plan.layout > 8 || plan.ranged > 1)
            return {};
        auto expected = plan.layout < 3 || plan.layout >= 7 ? 1u : plan.layout < 5 ? 2u : 3u;
        if (plan.count != expected || !ReadModels(file, plan, hero))
            return {};
        plans[hero].push_back(plan);
    }
    return plans;
}

inline Scenario const* Select(uint32 level, uint32 cohort)
{
    if (!FieldTrials() || level > 30 || (!B5::Active() && cohort % 5))
        return nullptr;
    static auto const plans = Load();
    auto const& rows = plans[level];
    return rows.empty() ? nullptr : &rows[(B5::Active() ? cohort : cohort / 5) % rows.size()];
}

inline void Apply(Scenario const& plan, MassPractice& state, uint32& pattern)
{
    state.layout = plan.layout;
    state.planned = plan.count;
    state.natural = false;
    pattern = pattern % 6 + 6 * plan.ranged;
    for (uint32 i = 0; i < plan.count; ++i)
        state.opponents[i].model = plan.models[i];
}
}
