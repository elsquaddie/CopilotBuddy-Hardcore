#pragma once
#include "Hardcore.h"
#include "Map.h"
#include <cmath>
#include <unordered_map>
#include <vector>

namespace BuddyHardcore
{
struct ObjectiveSource
{
    int32 index;
    uint32 map, phase;
    float x, y, z;
};

inline auto const& ObjectiveSources()
{
    static auto const table = [] {
        std::unordered_map<uint32, std::vector<ObjectiveSource>> data;
        std::ifstream input(std::string(Root) + "objectives.tsv");
        uint32 quest;
        ObjectiveSource s{};
        while (input >> quest >> s.index >> s.map >> s.phase >> s.x >> s.y >> s.z)
            data[quest].push_back(s);
        return data;
    }();
    return table;
}

// A two-dimensional POI above a cave can map to the roof. Require a
// matching objective source, phase and a surface on its own floor.
inline float ObjectiveFloor(Player* p, uint32 id, int32 index, float& x, float& y, float& z)
{
    if (index < 0 || !Find(p))
        return 0;
    auto const& table = ObjectiveSources();
    auto it = table.find(id);
    if (it == table.end())
        return 0;
    ObjectiveSource const* match = nullptr;
    float nearest = 24.f;
    for (auto const& s : it->second)
    {
        if (s.index != index || s.map != p->GetMapId() || !(s.phase & p->GetPhaseMask()))
            continue;
        float d = std::hypot(x - s.x, y - s.y);
        if (d < nearest)
        {
            nearest = d;
            match = &s;
        }
    }
    if (!match || std::abs(z - match->z) < 8.f)
        return 0;
    for (auto const& other : it->second)
        if (other.index == index && other.map == match->map && (other.phase & p->GetPhaseMask())
            && std::hypot(x - other.x, y - other.y) < nearest + 2.f && std::abs(other.z - match->z) > 6.f)
            return 0;
    float ground = p->GetMap()->GetHeight(match->x, match->y, match->z + 3.f, true, 7.f);
    if (!std::isfinite(ground) || std::abs(ground - match->z) > 3.f)
        return 0;
    float difference = std::abs(z - ground);
    x = match->x;
    y = match->y;
    z = ground;
    return difference;
}
}
