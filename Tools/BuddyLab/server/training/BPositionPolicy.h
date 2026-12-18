#pragma once
namespace BPosition
{
enum Choice : unsigned { None, Sleep = 2637, Roots = 339 };

constexpr Choice Choose(bool beastOrDragon, bool sleep, bool roots, bool caster, bool dot)
{
    if (dot) return None;
    if (beastOrDragon && sleep) return Sleep;
    return roots && !caster ? Roots : None;
}

constexpr bool Separated(float distance, float reach, float speed, float delaySeconds)
{
    return distance > reach + speed * delaySeconds + .35f;
}

constexpr bool UsefulMove(bool exposed, bool incomingCast, bool cover)
{
    return cover ? incomingCast : exposed;
}

constexpr bool WaitForCover(unsigned waiting, unsigned remaining, float hp, float incoming)
{
    return waiting < 2400 && remaining > 2800 && hp >= 65.f && hp - 2.4f * incoming >= 54.f;
}

constexpr bool SafeHit(bool controlledTarget, bool area, bool cleave)
{
    return !(controlledTarget || area || cleave);
}

constexpr bool SingleProof(bool ordered, bool hit, bool decreased, bool contact,
                           bool killed, bool quiet, bool other)
{
    return ordered && hit && decreased && contact && killed && quiet && !other;
}
}
