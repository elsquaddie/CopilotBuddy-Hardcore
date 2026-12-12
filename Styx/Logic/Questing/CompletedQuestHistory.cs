using System.Collections.ObjectModel;

namespace Styx.Logic.Questing;

internal sealed class CompletedQuestHistory
{
    private DateTime _freshUntil, _retryAfter;
    public ReadOnlyCollection<uint> Ids { get; private set; } = Array.AsReadOnly(Array.Empty<uint>());

    public bool TryBeginRefresh(DateTime now)
    {
        if (now < _freshUntil || now < _retryAfter) return false;
        _retryAfter = now.AddSeconds(5);
        return true;
    }

    public void Confirm(DateTime now, IEnumerable<uint> ids)
    {
        Ids = Array.AsReadOnly(ids.Distinct().ToArray());
        _freshUntil = now.AddMinutes(1);
    }

    public void Invalidate() => _freshUntil = default;

    public void RefreshFailed(DateTime now) => _retryAfter = now.AddSeconds(5);

    public void Add(uint id)
    {
        if (id != 0 && !Ids.Contains(id)) Ids = Array.AsReadOnly(Ids.Append(id).ToArray());
    }
}
