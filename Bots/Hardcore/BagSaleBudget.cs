namespace Bots.Hardcore;

internal sealed class BagSaleBudget
{
    private const int MaxSearches = 3;
    private const double Timeout = 90;
    private const double RetryDelay = 30;
    private double? _deadline;
    private double _retryAt;
    private int _searches;
    private uint _freeSlots, _zone;

    public bool Deferred { get; private set; }
    public bool WaitForSpace => Deferred && _freeSlots == 0;

    public void Observe(uint freeSlots, uint zone)
    {
        if (freeSlots >= 2 || freeSlots > _freeSlots || zone != _zone) Reset();
        _freeSlots = freeSlots;
        _zone = zone;
    }

    public bool CanContinue(double now) => !Deferred && (_deadline == null || now < _deadline);

    public bool TryBeginSearch(double now)
    {
        if (!CanContinue(now) || _searches >= MaxSearches) return false;
        _deadline ??= now + Timeout;
        _searches++;
        return true;
    }

    public static int SearchRadius(uint freeSlots) => freeSlots == 0 ? 1200 : 250;

    public static double VisitTimeout(double distance) => Math.Clamp(25 + distance / 4, 60, 325);

    public bool TryResume(double now, bool reachableMerchant)
    {
        if (!Deferred || !reachableMerchant && (!WaitForSpace || now < _retryAt)) return false;
        Reset();
        return true;
    }

    public void Defer(double now)
    {
        Deferred = true;
        _retryAt = now + RetryDelay;
    }

    public void Reset()
    {
        _deadline = null;
        _retryAt = 0;
        _searches = 0;
        Deferred = false;
    }
}
