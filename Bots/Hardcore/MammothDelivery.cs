namespace Bots.Hardcore;

internal enum MammothDeliveryAction { Wait, Capture, Travel, HandOver, Exit, Complete, Defer }

internal sealed class MammothDelivery(double startedAt)
{
    private ulong _captureGuid;
    private double _captureRetryAt;
    private int _captures;

    public bool Owns(ulong moverGuid) => moverGuid != 0 && moverGuid == _captureGuid;

    public void CaptureRequested(ulong targetGuid, double now)
    {
        _captureGuid = targetGuid;
        _captureRetryAt = now + 8;
        _captures++;
    }

    public MammothDeliveryAction Choose(double now, bool journalConfirmed, bool inVehicle, ulong moverGuid, bool canHandOver)
    {
        if (inVehicle && moverGuid == 0 && _captureGuid != 0 && now < _captureRetryAt) return MammothDeliveryAction.Wait;
        if (inVehicle && !Owns(moverGuid) || now - startedAt >= 270) return MammothDeliveryAction.Defer;
        if (journalConfirmed) return inVehicle ? MammothDeliveryAction.Exit : MammothDeliveryAction.Complete;
        if (now - startedAt >= 240) return inVehicle ? MammothDeliveryAction.Exit : MammothDeliveryAction.Defer;
        if (inVehicle) return canHandOver ? MammothDeliveryAction.HandOver : MammothDeliveryAction.Travel;
        if (now < _captureRetryAt) return MammothDeliveryAction.Wait;
        return _captures < 3 ? MammothDeliveryAction.Capture : MammothDeliveryAction.Defer;
    }
}
