namespace Bots.Hardcore;

internal readonly record struct QuestMechanicPoint(float X, float Y, float Z);

internal abstract record CatalogQuestMechanic(uint Id, uint Map, QuestMechanicPoint Anchor);

internal sealed record QuestUseAt(uint Id, uint Map, QuestMechanicPoint Anchor, uint Item, uint Focus, bool RequireVisibleFocus = false)
    : CatalogQuestMechanic(Id, Map, Anchor);

internal sealed record QuestUseNearby(uint Id, uint Map, QuestMechanicPoint Anchor, uint Item, uint[] Targets,
    bool GameObject, bool Targeted, QuestMechanicPoint[] SearchPoints)
    : CatalogQuestMechanic(Id, Map, Anchor);

internal sealed record QuestDialogue(uint Id, uint Map, QuestMechanicPoint Anchor, uint Npc)
    : CatalogQuestMechanic(Id, Map, Anchor);

internal sealed record QuestSummon(uint Id, uint Map, QuestMechanicPoint Anchor, uint Item, uint Focus, uint Enemy, uint Spirit)
    : CatalogQuestMechanic(Id, Map, Anchor);

internal sealed record QuestEscort(uint Id, uint Map, QuestMechanicPoint Anchor, uint Npc)
    : CatalogQuestMechanic(Id, Map, Anchor);

internal sealed record QuestVision(uint Id, uint Map, QuestMechanicPoint Anchor, uint Item, uint Focus, uint Npc)
    : CatalogQuestMechanic(Id, Map, Anchor);

internal static class CatalogQuestMechanics
{
    internal static CatalogQuestMechanic? Find(uint questId) => questId switch
    {
        754 => new QuestUseAt(754, 1, new(-2544.29f, -711.974f, -9.77772f), 5411, 2913),
        758 => new QuestUseAt(758, 1, new(-1823.93f, -237.873f, -10.3693f), 5415, 2911),
        760 => new QuestUseAt(760, 1, new(-753.649f, -149.057f, -29.6249f), 5416, 2909),
        772 => new QuestVision(772, 1, new(-2240.45f, -400.991f, -9.42564f), 4823, 2914, 2983),
        863 => new QuestEscort(863, 1, new(1109.15f, -3104.11f, 82.4108f), 3439),
        898 => new QuestEscort(898, 1, new(-2100.96f, -3656.17f, 61.9386f), 3465),
        5930 => new QuestDialogue(5930, 1, new(8068.29f, -2284.12f, 497.074f), 11956),
        6002 => new QuestSummon(6002, 1, new(-2500.09f, -1633.34f, 91.8455f), 15710, 177525, 12138, 12144),
        6127 => new QuestUseAt(6127, 1, new(317.657f, -2236.17f, 212.109f), 15842, 177745, RequireVisibleFocus: true),
        6129 => new QuestUseNearby(6129, 1, new(-990.866f, -2560.16f, 92.4236f), 15826, [12296],
            GameObject: false, Targeted: true,
            SearchPoints: [new(4.2843f, -2322.3f, 92.3706f), new(231.333f, -2619.72f, 92.0426f),
                new(358.173f, -2724.31f, 94.3818f), new(647.393f, -2686.95f, 95.4433f),
                new(574.142f, -2483.52f, 95.8737f), new(632.261f, -2252.25f, 92f),
                new(423.04f, -1888.46f, 93.4107f), new(228.093f, -1680.61f, 92.142f)]),
        11570 => new QuestEscort(11570, 571, new(4012.81f, 6396.15f, 28.8583f), 25208),
        11865 => new QuestUseNearby(11865, 571, new(3117.05f, 5249.89f, 60.5869f), 35127,
            [187982, 187995, 187996, 187997, 187998, 187999, 188000, 188001, 188002, 188003, 188004,
                188005, 188006, 188007, 188008], GameObject: true, Targeted: false,
            SearchPoints: [new(3124.71f, 5314.43f, 54.2319f)]),
        11876 => new QuestUseNearby(11876, 571, new(3715.34f, 5449.55f, 40.7221f), 35228, [25850],
            GameObject: false, Targeted: false,
            SearchPoints: [new(3805.92f, 5502.85f, 41.4027f), new(4056.84f, 5526.18f, 35.9343f)]),
        _ => null
    };

    internal static bool IsUnsupported(uint questId) => questId is
        12218 or 12851 or 12886 or 12919;
}

internal enum QuestAttemptState { Running, Complete, Deferred }

internal sealed class CatalogQuestAttempt(CatalogQuestMechanic mission, double now, double travelSeconds = 180)
{
    internal const double NoProgressSeconds = 40;
    private readonly double _endsAt = now + travelSeconds + 300;
    private double _progressBy = now + travelSeconds;
    private double _actAfter;
    private readonly Dictionary<ulong, double> _recentTargets = [];

    internal CatalogQuestMechanic Mission { get; } = mission;
    internal int Progress { get; private set; }
    internal int SearchIndex { get; set; }
    internal ulong EscortGuid { get; set; }
    internal ulong GossipGuid { get; set; }

    internal QuestAttemptState Observe(bool active, bool completed, bool failed, int progress, double time)
    {
        if (!active || failed) return QuestAttemptState.Deferred;
        if (completed) return QuestAttemptState.Complete;
        if (progress > Progress)
        {
            Progress = progress;
            _progressBy = time + NoProgressSeconds;
        }
        return time >= _endsAt || time >= _progressBy ? QuestAttemptState.Deferred : QuestAttemptState.Running;
    }

    internal bool CanAct(double time) => time >= _actAfter;
    internal bool CanUseTarget(ulong guid, double time) => _recentTargets.GetValueOrDefault(guid) <= time;

    internal void RecordAction(ulong target, double time, double retryAfter = NoProgressSeconds)
    {
        _actAfter = time + 3;
        _progressBy = Math.Min(_progressBy, time + NoProgressSeconds);
        if (target != 0) _recentTargets[target] = time + retryAfter;
    }

    internal void ObserveEscortMovement(double time) => _progressBy = time + NoProgressSeconds;
}
