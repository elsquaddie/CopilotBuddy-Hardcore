// One live attempt per slot. Only the server world thread assigns a slot.
#pragma once
#include "Player.h"
#include <array>
#include <atomic>
#include <ctime>
#include <fstream>
#include <mutex>
#include <stdexcept>
#include <string>

extern "C" std::time_t LabHostTime() noexcept;

namespace BuddyHardcore
{
constexpr char Root[] = "/opt/buddylab/playerbots/runtime/core/hardcore/";
constexpr unsigned Goal = 30;
constexpr size_t Size = 10;

inline std::string Retired(uint32 id)
{
    return std::string(Root) + "retired-" + std::to_string(id);
}

struct Member
{
    std::atomic<uint32> guid{0};
    bool completed = false;
    uint32 pending = 0;
    std::time_t retry = 0;
    size_t index = 0;
    std::atomic<bool> retired{false};
};

inline std::string Completed(uint32 id)
{
    return std::string(Root) + "goal-" + std::to_string(id);
}

// Map callbacks use slot-local state. Never hand a new player the previous
// player's trail, pending craft, used potion or retreat timer.
template<class State>
State& Local(Member const& member)
{
    struct Entry { uint32 owner = 0; State value{}; };
    static std::array<Entry, Size> entries;
    auto& entry = entries[member.index];
    if (entry.owner != member.guid)
    {
        entry.value = State{};
        entry.owner = member.guid;
    }
    return entry.value;
}

struct Roster
{
    std::array<Member, Size> slots;
    Roster()
    {
        std::ifstream input(std::string(Root) + "roster");
        for (Member& slot : slots)
        {
            uint32 id;
            if (!(input >> id) || !id)
                throw std::runtime_error("Missing simulation roster");
            slot.guid = id;
            slot.completed = std::ifstream(Completed(id)).good();
            slot.index = &slot - slots.data();
            slot.retired = std::ifstream(Retired(slot.guid)).good();
        }
    }
};

inline Roster& Cohort()
{
    static Roster roster;
    return roster;
}

inline Member* Find(uint32 id)
{
    for (Member& slot : Cohort().slots)
        if (slot.guid == id)
            return &slot;
    return nullptr;
}

inline Member* Find(Player const* player)
{
    return player ? Find(player->GetGUID().GetCounter()) : nullptr;
}

// Log facts from the core. Calls to CastSpell never count as completed crafts.
inline void Record(Player* p, char const* event, uint32 id = 0, uint32 before = 0, uint32 after = 0)
{
    static std::mutex mutex;
    std::lock_guard<std::mutex> lock(mutex);
    static std::ofstream out(std::string(Root) + "events.jsonl", std::ios::app);
    out << "{\"utc\":" << LabHostTime() << ",\"world\":" << std::time(nullptr) << ",\"guid\":" << p->GetGUID().GetCounter()
        << ",\"name\":\"" << p->GetName() << "\",\"class\":" << unsigned(p->getClass())
        << ",\"event\":\"" << event << "\",\"id\":" << id << ",\"before\":" << before
        << ",\"after\":" << after << ",\"level\":" << unsigned(p->GetLevel())
        << ",\"hp\":" << p->GetHealth() << ",\"map\":" << p->GetMapId()
        << ",\"x\":" << p->GetPositionX() << ",\"y\":" << p->GetPositionY()
        << ",\"z\":" << p->GetPositionZ() << "}\n" << std::flush;
}

inline void Retire(Player* p, Member& member)
{
    if (member.retired.exchange(true))
        return;
    std::ofstream(Retired(member.guid)) << std::time(nullptr) << '\n';
    Record(p, "death");
}

inline bool Finished(Player* p, Member& member)
{
    if (member.retired)
        return true;
    if (p->isDead())
    {
        Retire(p, member);
        return true;
    }
    return false;
}
}
