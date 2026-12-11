using System.Numerics;

namespace Bots.Hardcore;

internal readonly record struct SocialMob(ulong Guid, uint Entry, uint FactionTemplate, Vector2 Position, bool Hostile);
internal readonly record struct SocialAssistLink(uint Map, uint CallerEntry, uint HelperEntry);
internal sealed record SocialRisk(int Additional, IReadOnlyList<uint> Path);

internal static class SocialAggro
{
    // Local planning envelope. Actual social radius and pack scripts are server-side.
    private const float AssistDistance = 25;

    public static SocialRisk? Find(SocialMob target, IReadOnlyList<SocialMob> nearby, uint map,
        IReadOnlyList<SocialAssistLink> confirmed)
    {
        var queue = new Queue<SocialMob>();
        var parents = new Dictionary<ulong, SocialMob> { [target.Guid] = target };
        queue.Enqueue(target);
        var farthest = target;
        while (queue.TryDequeue(out var caller))
        {
            foreach (var helper in nearby)
            {
                if (parents.ContainsKey(helper.Guid) ||
                    Vector2.DistanceSquared(caller.Position, helper.Position) > AssistDistance * AssistDistance ||
                    !CanAssist(caller, helper, map, confirmed)) continue;
                parents.Add(helper.Guid, caller);
                queue.Enqueue(helper);
                farthest = helper;
            }
        }
        if (parents.Count == 1) return null;

        var path = new List<uint> { farthest.Entry };
        while (farthest.Guid != target.Guid)
        {
            farthest = parents[farthest.Guid];
            path.Add(farthest.Entry);
        }
        path.Reverse();
        return new(parents.Count - 1, path);
    }

    private static bool CanAssist(SocialMob caller, SocialMob helper, uint map,
        IReadOnlyList<SocialAssistLink> confirmed) =>
        (helper.Hostile && (caller.FactionTemplate == helper.FactionTemplate ||
            caller.FactionTemplate == 0 || helper.FactionTemplate == 0)) ||
        confirmed.Contains(new(map, caller.Entry, helper.Entry));
}
