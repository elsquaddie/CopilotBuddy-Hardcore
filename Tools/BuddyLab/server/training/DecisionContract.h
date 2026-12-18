#pragma once

// Shared with agent/DecisionV2.cs. No includes: training headers are nested in the module.
namespace DecisionV2
{
    constexpr unsigned Schema = 2;
    enum class Failure { None, Immune, Resisted, Interrupted, Obstacle, NoLos };

    constexpr char const* Gate(double ageMs, bool sameSnapshot, bool connected = true,
        bool stopped = false, bool blocked = false, bool visible = true)
    {
        if (stopped) return "stopped";
        if (!connected) return "disconnected";
        if (!sameSnapshot || !(ageMs >= 0 && ageMs <= 250)) return "stale";
        if (blocked) return "obstacle";
        return visible ? "ready" : "no_los";
    }

    constexpr char const* Resolve(char const* gate, bool sent, bool accepted, bool confirmed,
        Failure failure = Failure::None)
    {
        // Compare the token by value, including across translation units.
        char const* expected = "ready";
        if (!gate) return "unknown";
        for (auto it = gate; *it || *expected; ++it, ++expected)
            if (*it != *expected) return gate;
        switch (failure)
        {
            case Failure::Immune: return "immune";
            case Failure::Resisted: return "resisted";
            case Failure::Interrupted: return "interrupted";
            case Failure::Obstacle: return "obstacle";
            case Failure::NoLos: return "no_los";
            default: break;
        }
        if (!sent) return "dropped";
        if (!accepted) return "rejected";
        return confirmed ? "confirmed" : "pending";
    }
}
