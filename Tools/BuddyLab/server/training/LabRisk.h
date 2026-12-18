// Included inside BuddyHardcore. All output is observational, never game input.
#pragma once
#include "RiskWeights.h"

namespace LabRisk
{
inline uint32 ppm(double p) { return uint32(p * 1000000. + .5); }

inline double SnapshotDistance(Unit const* hero, Unit const* enemy)
{
    auto const cm = [](float coordinate) { return std::lround(coordinate * 100.f); };
    double const dx = cm(hero->GetPositionX()) - cm(enemy->GetPositionX());
    double const dy = cm(hero->GetPositionY()) - cm(enemy->GetPositionY());
    double const dz = cm(hero->GetPositionZ()) - cm(enemy->GetPositionZ());
    return std::sqrt(dx * dx + dy * dy + dz * dz) / 100.;
}

template<class Enemies>
inline RiskWeights::Input Inputs(Player* p, Enemies const& units, uint32 n,
                                 std::optional<uint32> criticalElapsed)
{
    double enemyHp = 0., enemyMaxHp = 0., topLevel = 0., distance = 40.;
    unsigned inLos = 0;
    for (uint32 i = 0; i < n; ++i)
    {
        auto const* enemy = units[i];
        enemyHp += enemy->GetHealth();
        enemyMaxHp += enemy->GetMaxHealth();
        topLevel = std::max(topLevel, double(enemy->GetLevel()));
        distance = std::min(distance, SnapshotDistance(p, enemy));
        inLos += p->IsWithinLOSInMap(enemy);
    }
    auto const form = p->GetShapeshiftForm();
    auto const maxHp = double(p->GetMaxHealth());
    return {0., 0., double(criticalElapsed.has_value()), double(p->GetLevel()),
        p->GetHealth() / std::max(1., maxHp),
        double(p->GetPower(POWER_MANA)) / std::max(1u, p->GetMaxPower(POWER_MANA)),
        maxHp, double(n), topLevel - p->GetLevel(), enemyHp / std::max(1., enemyMaxHp),
        enemyHp / std::max(1., maxHp), distance, std::min(30., criticalElapsed.value_or(0) / 1000.),
        double(form == FORM_CAT), double(form == FORM_TRAVEL), double(form == FORM_BEAR),
        double(inLos), double(p->getAttackers().size())};
}

template<class Enemies>
inline void Observe(Player* p, uint32 serial, uint32 arm, Enemies const& units, uint32 n,
                    std::optional<uint32> criticalElapsed = std::nullopt)
{
    if (!n || n > 3 || !p->IsAlive() || p->getClass() != CLASS_DRUID
        || p->GetLevel() < 6 || p->GetLevel() > 30)
        return;
    for (uint32 i = 0; i < n; ++i)
        if (!units[i] || !units[i]->IsAlive())
            return;
    auto x = Inputs(p, units, n, criticalElapsed);
    constexpr char const* events[] = {"risk_usual", "risk_control", "risk_stand"};
    constexpr char const* criticalEvents[] = {"risk_mid_usual", "risk_mid_control", "risk_mid_stand"};
    constexpr char const* trees[] = {"boost_usual", "boost_control", "boost_stand"};
    constexpr char const* criticalTrees[] = {"boost_mid_usual", "boost_mid_control", "boost_mid_stand"};
    for (unsigned i = 0; i < 3; ++i)
    {
        x[0] = i == 1;
        x[1] = i == 2;
        auto pred = RiskWeights::Predict(x);
        Record(p, criticalElapsed ? criticalEvents[i] : events[i], serial, ppm(pred[0]), ppm(pred[2]));
        auto check = RiskWeights::Boost(x);
        Record(p, criticalElapsed ? criticalTrees[i] : trees[i], serial, ppm(check[0]), ppm(check[2]));
    }
    Record(p, criticalElapsed ? "risk_mid_shadow" : "risk_shadow", serial, arm, 0);
    Record(p, criticalElapsed ? "boost_mid_shadow" : "boost_shadow", serial, arm, 0);
}

struct Contact
{
    bool active = false, critical = false;
    uint32 sequence = 0, age = 0, peak = 0;
};

inline void ObserveCombat(Player* p, Member const& member, bool engaged, uint32 elapsed,
                          bool losing, bool trapped)
{
    auto& contact = Local<Contact>(member);
    if (!engaged)
    {
        contact.active = false;
        return;
    }
    if (contact.active)
        contact.age += elapsed;
    auto count = p->getAttackers().size();
    bool firstCritical = !contact.critical && (losing || p->GetHealthPct() <= 35.f);
    if (!count || (contact.active && !firstCritical && count <= contact.peak))
        return;
    bool initial = !contact.active;
    if (initial)
    {
        ++contact.sequence;
        contact.active = true;
        contact.critical = false;
        contact.age = contact.peak = 0;
    }
    else if (firstCritical)
        contact.critical = true;
    contact.peak = uint32(count);
    // Training arenas do not reproduce a boxed-in approach. Preserve this
    // distinction even if both models assign a low conditional death risk.
    if (trapped || count > 3)
        Record(p, "campaign_risk_unsupported", contact.sequence, trapped, uint32(count));
    if (count > 3)
        return;
    std::array<Unit*, 3> enemies{};
    uint32 n = 0;
    for (auto* unit : p->getAttackers())
    {
        if (n == 3 || !unit->ToCreature())
            return;
        enemies[n++] = unit;
    }
    if (!initial)
        Record(p, "campaign_risk_update", contact.sequence, firstCritical, n);
    Observe(p, contact.sequence, 0, enemies, n, initial ? std::nullopt : std::optional<uint32>(contact.age));
}
}
