#pragma once
#include <algorithm>
#include <array>
#include <cmath>
#include <fstream>
#include <sstream>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

namespace BuddyHardcore::Training
{
struct Ability
{
    char const* key;
    char const* name;
    unsigned spell;
};

inline constexpr std::array Abilities{
    Ability{"war_stomp", nullptr, 20549},
    Ability{"cat_form", nullptr, 768},
    Ability{"bear_form", nullptr, 5487},
    Ability{"dire_bear_form", nullptr, 9634},
    Ability{"travel_form", nullptr, 783},
    Ability{"flight_form", nullptr, 33943},
    Ability{"swift_flight_form", nullptr, 40120},
    Ability{"bash", "bash", 5211},
    Ability{"dash", "dash", 1850},
    Ability{"pounce", "pounce", 9005},
    Ability{"feral_charge_bear", nullptr, 16979},
    Ability{"feral_charge_cat", nullptr, 49376},
    Ability{"roots", "entangling roots", 339},
    Ability{"natures_grasp", "nature's grasp", 16689},
    Ability{"survival_instincts", nullptr, 61336},
    Ability{"rejuvenation", "rejuvenation", 774},
    Ability{"regrowth", "regrowth", 8936}
};
using AbilitySnapshot = std::array<unsigned, Abilities.size()>;

enum class Role { Caster, Bear, Cat };

inline char const* RoleName(Role role)
{
    switch (role)
    {
        case Role::Bear: return "bear";
        case Role::Cat: return "cat";
        default: return "caster";
    }
}

struct Profile
{
    unsigned level = 0;
    std::string build;
    Role role = Role::Caster;
    unsigned map = 0;
    float x = 0, y = 0, z = 0;
    std::vector<std::pair<unsigned, unsigned>> talents;
};

inline bool BuildName(char c)
{
    return (c >= 'a' && c <= 'z') || c == '-';
}

inline std::vector<std::pair<unsigned, unsigned>> ReadTalents(std::istream& line, unsigned count, unsigned budget)
{
    std::vector<std::pair<unsigned, unsigned>> talents;
    for (unsigned i = 0; i < count; ++i)
    {
        unsigned id, ranks;
        if (!(line >> id >> ranks) || !id || !ranks || ranks > 5 || ranks > budget)
            throw std::runtime_error("Invalid druid training talent allocation");
        talents.emplace_back(id, ranks);
        budget -= ranks;
    }
    std::string extra;
    if (line >> extra)
        throw std::runtime_error("Unexpected data after druid training talents");
    return talents;
}

inline Profile ReadProfile(std::string const& row)
{
    Profile profile;
    std::istringstream line(row);
    std::string role;
    unsigned count;
    if (!(line >> profile.level >> profile.build >> role >> profile.map >> profile.x >> profile.y >> profile.z >> count)
        || profile.level < 6 || profile.level > 30 || count > (profile.level > 9 ? profile.level - 9 : 0)
        || !std::all_of(profile.build.begin(), profile.build.end(), BuildName)
        || !std::isfinite(profile.x) || !std::isfinite(profile.y) || !std::isfinite(profile.z))
        throw std::runtime_error("Invalid druid training profile");
    if (role == "bear" && profile.level >= 10)
        profile.role = Role::Bear;
    else if (role == "cat" && profile.level >= 20)
        profile.role = Role::Cat;
    else if (role != "caster")
        throw std::runtime_error("Invalid druid training role");
    profile.talents = ReadTalents(line, count, profile.level > 9 ? profile.level - 9 : 0);
    return profile;
}

template<size_t Slots>
std::vector<Profile> LoadProfiles(char const* root)
{
    std::vector<Profile> profiles;
    std::ifstream file(std::string(root) + "profiles.tsv");
    std::string row;
    while (std::getline(file, row))
    {
        if (profiles.size() == Slots)
            throw std::runtime_error("Extra druid training profile");
        profiles.push_back(ReadProfile(row));
    }
    if (profiles.size() != 5 && profiles.size() != 25)
        throw std::runtime_error("Expected five or twenty-five training profiles");
    if (profiles.size() == 25)
        for (size_t i = 0; i < profiles.size(); ++i)
            if (profiles[i].level != i + 6)
                throw std::runtime_error("Mass training profiles must cover levels 6 through 30 in order");
    return profiles;
}

template<size_t Slots>
std::vector<Profile> const& Profiles(char const* root)
{
    static auto const profiles = LoadProfiles<Slots>(root);
    return profiles;
}

inline std::string RoundPath(char const* root, unsigned guid)
{
    return std::string(root) + "round-" + std::to_string(guid);
}

inline std::string BlockedPath(char const* root, unsigned guid)
{
    return std::string(root) + "blocked-" + std::to_string(guid);
}
}
