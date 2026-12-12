// Private Map.cpp extension. A given outdoor map runs on one worker per
// world tick, but may move between workers. Keep accumulated time per map.
#include <mutex>
#include <unordered_map>
#include <vector>
#include <cmath>

extern "C" int LabTarget() noexcept;

namespace LabInterest
{
struct Delay
{
    uint64 guid = 0;
    uint32 pending = 0;
};

struct Observer
{
    float x, y, radius;
};

class Updates
{
    std::vector<Delay>* timers = nullptr;
    std::vector<Observer> nearby;
    bool fast = false;

    static std::vector<Delay>& Outdoor(uint32 id)
    {
        static std::mutex guard;
        static std::unordered_map<uint32, std::vector<Delay>> timersByMap;
        std::lock_guard<std::mutex> lock(guard);
        return timersByMap[id];
    }

    bool distant(Creature* c) const
    {
        if (c->IsInCombat() || c->IsPet() || c->ToTempSummon() || c->GetOwnerGUID()
            || c->GetTransport() || !c->IsAlive())
            return false;
        for (auto const& watch : nearby)
        {
            float dx = c->GetPositionX() - watch.x;
            float dy = c->GetPositionY() - watch.y;
            if (dx * dx + dy * dy <= watch.radius * watch.radius)
                return false;
        }
        return true;
    }

public:
    explicit Updates(Map* map)
    {
        if (map->GetInstanceId() || map->IsDungeon() || map->IsBattlegroundOrArena())
            return;
        timers = &Outdoor(map->GetId());
        timers->resize(map->GetUpdatableObjectsCount());
        fast = LabTarget() > 1;
        for (auto const& ref : map->GetPlayers())
        {
            auto* p = ref.GetSource();
            if (!p)
                continue;
            nearby.push_back({p->GetPositionX(), p->GetPositionY(),
                              std::max(200.f, p->GetGridActivationRange() + 100.f)});
            if (auto* view = p->GetViewpoint())
                nearby.push_back({view->GetPositionX(), view->GetPositionY(), 200.f});
        }
    }

    void Update(WorldObject* object, uint32 index, uint32 diff, bool recheck)
    {
        if (timers && object->IsCreature())
        {
            auto& entry = (*timers)[index];
            auto id = object->GetGUID().GetRawValue();
            if (entry.guid != id)
                entry = {id, 0};
            if (fast && !recheck && distant(object->ToCreature()))
            {
                entry.pending += diff;
                if (entry.pending < 960)
                    return;
                diff = entry.pending;
            }
            else
                diff += entry.pending;
            entry.pending = 0;
        }
        object->Update(diff);
    }

    void Swapped(uint32 index, uint32 oldLast)
    {
        if (timers && oldLast < timers->size())
            (*timers)[index] = (*timers)[oldLast];
    }
};
}
