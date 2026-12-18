// Included only in the private hardcore copy of worldserver/Main.cpp.
// The clock is advanced by exactly one step between completed world updates.
// No host clock, database client, network timer or other process is patched.
#include <atomic>
#include <chrono>
#include <cstdio>
#include <thread>
#include <unistd.h>

namespace LabClock
{
using Wall = std::chrono::system_clock;
using Steady = std::chrono::steady_clock;
using Ms = std::chrono::milliseconds;
using Ns = std::chrono::nanoseconds;
constexpr int QuietStep = 120;
constexpr int CombatStep = 60;
constexpr int DangerStep = 20;
std::atomic<int> nextStep{QuietStep};
constexpr char State[] = "hardcore/clock.tsv";
constexpr char Pending[] = "hardcore/clock.next";
constexpr char Rate[] = "hardcore/clock.rate";

std::atomic<long long> elapsed{0};
std::atomic<int> requested{1};
Steady::time_point start;
Wall::time_point epoch;

long long HostMs()
{
    return std::chrono::duration_cast<Ms>(Wall::now().time_since_epoch()).count();
}

// Keep the game's calendar continuous on a restart, even during world load.
// Only the difference from wall time survives. Offline time passes at 1x.
long long Offset()
{
    static long long const saved = [] {
        auto* input = std::fopen(State, "r");
        if (!input)
            return 0LL;
        long long lead = 0;
        int count = std::fscanf(input, "%lld", &lead);
        std::fclose(input);
        if (count != 1)
            throw std::runtime_error("Invalid BuddyLab game clock checkpoint");
        return lead;
    }();
    return saved;
}

int Target()
{
    auto* input = std::fopen(Rate, "r");
    if (!input)
        return 1;
    int target = 0;
    int count = std::fscanf(input, "%d", &target);
    std::fclose(input);
    return count == 1 && target >= 1 && target <= 100 ? target : 1;
}

class Driver
{
    Steady::time_point mark;
    Steady::time_point due;
    long long tick = 0;
    long long sample = 0;
    int target = 1;
    int step = 20;

public:
    Driver()
    {
        target = Target();
        requested.store(target);
        epoch = Wall::now() + Ms(Offset());
        start = due = mark = Steady::now();
    }

    int advance()
    {
        // Pace from the last completed step. A long load or DB stall is
        // never converted into one giant combat delta or a catch-up burst.
        int requestedStep = nextStep.exchange(QuietStep);
        step = target > 1 ? requestedStep : DangerStep;
        due += Ns(1000000LL * step / target);
        auto now = Steady::now();
        if (now < due)
            std::this_thread::sleep_for(due - now);
        else
            due = now;
        tick += step;
        elapsed.store(tick, std::memory_order_release);
        return step;
    }

    void checkpoint(bool ending = false)
    {
        auto now = Steady::now();
        auto window = std::chrono::duration_cast<Ms>(now - mark).count();
        if (!ending && window < 1000)
            return;
        long long wall = HostMs();
        long long sim = std::chrono::duration_cast<Ms>(epoch.time_since_epoch()).count() + tick;
        long long real = std::chrono::duration_cast<Ms>(now - start).count();
        auto* out = std::fopen(Pending, "w");
        if (!out)
            throw std::runtime_error("Cannot save BuddyLab game clock");
        int n = std::fprintf(out, "%lld\t%d\t%lld\t%lld\t%lld\t%lld\t%d\t%d\t%lld\t%lld\n",
            sim - wall, int(getpid()), wall, sim, real, tick, target, step,
            static_cast<long long>(window), tick - sample);
        if (std::fclose(out) || n < 0 || std::rename(Pending, State))
            throw std::runtime_error("Cannot publish BuddyLab game clock");
        mark = now;
        sample = tick;
        target = Target();
        requested.store(target);
    }
};
}

extern "C" void LabCombatStep(bool urgent) noexcept
{
    int step = urgent ? LabClock::DangerStep : LabClock::CombatStep;
    int current = LabClock::nextStep.load();
    while (current > step && !LabClock::nextStep.compare_exchange_weak(current, step)) { }
}

extern "C" int LabTarget() noexcept
{
    return LabClock::requested.load();
}

// objcopy redirects only calls in private copies of the game, scripts and
// Playerbots archives. Unmodified host clock functions are linked in Main.
LabClock::Steady::time_point LabSteadyNow() noexcept asm("LabSteadyNow");
LabClock::Steady::time_point LabSteadyNow() noexcept
{
    auto t = LabClock::elapsed.load(std::memory_order_acquire);
    return t ? LabClock::start + LabClock::Ms(t) : LabClock::Steady::now();
}

LabClock::Wall::time_point LabGameNow() noexcept asm("LabGameNow");
LabClock::Wall::time_point LabGameNow() noexcept
{
    auto t = LabClock::elapsed.load(std::memory_order_acquire);
    return t ? LabClock::epoch + LabClock::Ms(t) : LabClock::Wall::now() + LabClock::Ms(LabClock::Offset());
}

extern "C" std::time_t LabGameTime(std::time_t* output) noexcept
{
    auto value = LabClock::Wall::to_time_t(LabGameNow());
    if (output)
        *output = value;
    return value;
}

extern "C" std::time_t LabHostTime() noexcept
{
    return LabClock::Wall::to_time_t(LabClock::Wall::now());
}
