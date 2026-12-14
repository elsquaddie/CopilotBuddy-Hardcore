#pragma once
#include "DBCStores.h"
#include "GameEventMgr.h"
#include "Hardcore.h"
#include "Map.h"
#include "ObjectMgr.h"
#include "PoolMgr.h"
#include <algorithm>
#include <sstream>
#include <unordered_map>
#include <vector>

namespace BuddyHardcore
{
struct CatalogQuestSource
{
    uint32 quest = 0, entry = 0, spawn = 0, map = 0, phase = 0, zone = 0, area = 0, faction = 0;
    Position position;
    bool object = false, starter = false;
    std::vector<int16> events;
};

inline void ReadQuestSourceEvents(CatalogQuestSource& source, std::string const& events)
{
    std::istringstream fields(events);
    int16 event;
    while (fields >> event)
    {
        if (event)
            source.events.push_back(event);
        if (fields.peek() != ',')
            break;
        fields.ignore();
    }
}

inline std::unordered_map<uint32, std::vector<CatalogQuestSource>> LoadQuestSources()
{
    std::unordered_map<uint32, std::vector<CatalogQuestSource>> maps;
    std::ifstream input(std::string(Root) + "quest-sources.tsv");
    CatalogQuestSource source;
    float x, y, z, facing;
    std::string events;
    while (input >> source.quest >> source.entry >> source.spawn >> source.map >> source.phase
                 >> source.zone >> source.area >> source.faction >> x >> y >> z >> facing
                 >> source.object >> source.starter >> events)
    {
        auto const* map = sMapStore.LookupEntry(source.map);
        if (!map || !map->IsWorldMap())
            continue;
        source.position.Relocate(x, y, z, facing);
        source.events.clear();
        ReadQuestSourceEvents(source, events);
        maps[source.map].push_back(source);
    }
    return maps;
}

inline std::vector<CatalogQuestSource> const& QuestSources(uint32 map)
{
    static auto const maps = LoadQuestSources();
    static std::vector<CatalogQuestSource> const empty;
    auto found = maps.find(map);
    return found != maps.end() ? found->second : empty;
}

inline bool QuestSourceEventActive(CatalogQuestSource const& source)
{
    bool eventOnly = false;
    bool eventActive = false;
    auto const& active = sGameEventMgr->GetActiveEventList();
    for (auto event : source.events)
    {
        if (event < 0 && active.count(uint16(-event)))
            return false;
        if (event > 0)
        {
            eventOnly = true;
            eventActive |= bool(active.count(uint16(event)));
        }
    }
    return !eventOnly || eventActive;
}

inline bool QuestSourceActive(Player* p, CatalogQuestSource const& source)
{
    if (p->GetMapId() != source.map || !QuestSourceEventActive(source))
        return false;
    auto const& pools = p->GetMap()->GetPoolData();
    if (source.object)
    {
        if (!sObjectMgr->GetGameObjectData(source.spawn)
            || (sPoolMgr->IsPartOfAPool<GameObject>(source.spawn) && !pools.IsSpawnedObject<GameObject>(source.spawn)))
            return false;
    }
    else if (!sObjectMgr->GetCreatureData(source.spawn)
        || (sPoolMgr->IsPartOfAPool<Creature>(source.spawn) && !pools.IsSpawnedObject<Creature>(source.spawn)))
        return false;

    QuestRelationBounds bounds = source.object
        ? (source.starter ? sObjectMgr->GetGOQuestRelationBounds(source.entry)
                          : sObjectMgr->GetGOQuestInvolvedRelationBounds(source.entry))
        : (source.starter ? sObjectMgr->GetCreatureQuestRelationBounds(source.entry)
                          : sObjectMgr->GetCreatureQuestInvolvedRelationBounds(source.entry));
    return std::any_of(bounds.first, bounds.second, [&](auto const& relation) { return relation.second == source.quest; });
}
}
