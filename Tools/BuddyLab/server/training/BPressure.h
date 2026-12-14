#pragma once

namespace BPressure
{
// Positioning branches only. Control and healing-only stay frozen.
constexpr bool ExitArm(unsigned arm)
{
    return arm == 1 || arm == 3;
}

constexpr bool NeedsExit(float farthest, float proposed, unsigned adds, unsigned recycled, bool cooldown)
{
    return recycled && !cooldown && (adds || proposed < farthest + 2.f);
}

enum Action : unsigned { Withdraw = 1, Probe, Finish, Press, Isolate };

struct Facts
{
    float hp, rate, seconds;
    unsigned threats, elapsed, variant;
    bool heavy, reserve, isolated, extra;
};

// Measured damage and HP are in % per second and %, time to kill in seconds.
// Never credit an expected heal as HP. Reassess after every world update.
constexpr Action Choose(Facts f)
{
    if (f.extra || f.hp < 40 || f.threats > 2 || f.hp - 2 * f.rate < 36)
        return Withdraw;
    bool longer = f.variant == 2 && f.hp >= 65 && f.reserve && !f.heavy;
    float risk = f.rate > 2 ? f.rate : 2;
    float after = f.hp - risk * (f.seconds + 3);
    if (f.seconds <= (longer ? 5.5f : 3.5f) && after >= (f.heavy ? 52 : 38)) return Finish;
    if (f.heavy) return Withdraw;
    if (f.isolated && f.threats <= 1 && f.hp >= 64 && f.hp - risk * 4 >= 48) return Isolate;
    if (!f.variant) return Withdraw;
    if (f.elapsed <= (longer ? 5000u : 3000u) && f.hp >= 80 && f.rate < 5) return Probe;
    if (f.seconds <= (f.reserve ? 12 : 7) && after >= (f.threats > 1 ? 53 : 45)) return Press;
    return Withdraw;
}
}
