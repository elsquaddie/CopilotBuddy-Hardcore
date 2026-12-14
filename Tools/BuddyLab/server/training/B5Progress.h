#pragma once

// Included inside BuddyHardcore after MassPractice. Only B5 assignments call Begin.
namespace B5Progress
{
// Use the explicit simulation clock from WorldClock.h. The generic inline
// getMSTime() can be linked from a host-clock library in this build.
std::chrono::steady_clock::time_point WorldTime() noexcept asm("LabSteadyNow");

struct Observation
{
    uint32 serial = 0;
    std::chrono::steady_clock::time_point started{};
};

inline void Snapshot(Player* p, char const* event, uint32 serial)
{
    Record(p, event, serial, p->GetUInt32Value(PLAYER_NEXT_LEVEL_XP), p->GetUInt32Value(PLAYER_XP),
           p->GetGUID().GetCounter(), uint32(p->HasPlayerFlag(PLAYER_FLAGS_NO_XP_GAIN)), nullptr, "b5");
}

inline void Begin(Player* p, Member const& member, MassPractice const& state)
{
    Local<Observation>(member) = {state.serial, WorldTime()};
    Snapshot(p, "b5_xp_start", state.serial);
}

inline void Kill(Player* p, Member const& member, MassPractice const& state, Creature const* killed)
{
    if (!state.serial || Local<Observation>(member).serial != state.serial)
        return;
    // Gain is the core's solo PvE estimate, never an award. Its API requires
    // a non-const Unit. Missing objects stay distinguishable from zero XP.
    auto* npc = p->GetMap()->GetCreature(killed->GetGUID());
    bool const found = npc == killed;
    Record(p, "b5_xp_kill", state.serial, found ? Acore::XP::Gain(p, npc) : 0, killed->GetLevel(),
           killed->GetGUID().GetCounter(), uint32(found), nullptr, "b5");
}

inline void End(Player* p, Member const& member, MassPractice const& state)
{
    auto& obs = Local<Observation>(member);
    if (!state.serial || obs.serial != state.serial)
        return;
    // Version 2 records the entire interval including the final game tick.
    auto const duration = std::chrono::duration_cast<std::chrono::milliseconds>(WorldTime() - obs.started);
    Snapshot(p, "b5_xp_end", state.serial);
    Record(p, "b5_game_time", state.serial, uint32(duration.count()), state.elapsed,
           p->GetGUID().GetCounter(), 2, nullptr, "b5");
    obs = {};
}
}
