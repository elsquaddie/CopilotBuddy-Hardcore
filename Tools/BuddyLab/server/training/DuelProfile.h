#pragma once
#include "Define.h"
#include <algorithm>
#include <charconv>
#include <cmath>
#include <fstream>
#include <sstream>
#include <string>
#include <utility>
#include <vector>

namespace BuddyHardcore::Training
{
struct DuelSpec
{
    uint32 level = 0, enemy = 0, enemyLevel = 0, map = 0;
    float x = 0, y = 0, z = 0;
    std::vector<uint32> gear, spells;
    std::vector<std::pair<uint16, uint16>> skills;
};

template<class Number>
inline bool ReadDuelNumber(std::istream& input, Number& value)
{
    std::string token;
    if (!(input >> token))
        return false;
    auto end = token.data() + token.size();
    auto parsed = std::from_chars(token.data(), end, value);
    return parsed.ec == std::errc{} && parsed.ptr == end;
}

inline bool ReadDuelIds(std::istream& input, std::vector<uint32>& ids, uint32 maximum)
{
    uint32 count;
    if (!ReadDuelNumber(input, count) || count > maximum)
        return false;
    for (uint32 i = 0; i < count; ++i)
    {
        uint32 id;
        if (!ReadDuelNumber(input, id) || !id)
            return false;
        ids.push_back(id);
    }
    return true;
}

inline bool ReadDuelSkills(std::istream& input, DuelSpec& spec)
{
    input >> std::ws;
    if (input.eof())
        return true;
    uint32 count = 0;
    if (!ReadDuelNumber(input, count) || count > 64)
        return false;
    for (uint32 i = 0; i < count; ++i)
    {
        uint16 id = 0, value = 0;
        if (!ReadDuelNumber(input, id) || !id || !ReadDuelNumber(input, value) || !value
            || std::any_of(spec.skills.begin(), spec.skills.end(), [id](auto skill) { return skill.first == id; }))
            return false;
        spec.skills.emplace_back(id, value);
    }
    return true;
}

inline DuelSpec ReadDuel(char const* root)
{
    std::ifstream input(std::string(root) + "duel.tsv");
    std::string row, extra;
    if (!std::getline(input, row) || input >> extra)
        return {};
    std::istringstream line(row);
    DuelSpec spec;
    if (!ReadDuelNumber(line, spec.level) || !spec.level || spec.level > 30
        || !ReadDuelNumber(line, spec.enemy) || !spec.enemy
        || !ReadDuelNumber(line, spec.enemyLevel) || !spec.enemyLevel || spec.enemyLevel > 255
        || !ReadDuelNumber(line, spec.map) || !ReadDuelNumber(line, spec.x)
        || !ReadDuelNumber(line, spec.y) || !ReadDuelNumber(line, spec.z)
        || !std::isfinite(spec.x) || !std::isfinite(spec.y) || !std::isfinite(spec.z)
        || !ReadDuelIds(line, spec.gear, 19) || !ReadDuelIds(line, spec.spells, 128)
        || !ReadDuelSkills(line, spec) || line >> extra)
        return {};
    return spec;
}

inline DuelSpec const& Duel(char const* root)
{
    static auto const spec = ReadDuel(root);
    return spec;
}

inline bool DuelSlot(char const* root, size_t index)
{
    return index == 4 && Duel(root).level != 0;
}
}
