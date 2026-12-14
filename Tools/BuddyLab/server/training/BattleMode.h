#pragma once
#include "B5Policy.h"
namespace B5 { struct Trial; inline bool Active(); }

// Training only. Require the trace, paired start and B permission for this run.
struct MassPractice;
namespace BattleMode
{
struct Assignment
{
    uint32 serial = 0, arm = 0, variant = 0, decision = 0;
    uint32 nextExitSearch = 0, search = 0;
    bool releasedForItem = false;
    std::unordered_set<uint64> extras;
};
inline bool Enabled();
inline bool Healing(Member const& member)
{
    return (Local<Assignment>(member).arm & 2u) != 0;
}
}
