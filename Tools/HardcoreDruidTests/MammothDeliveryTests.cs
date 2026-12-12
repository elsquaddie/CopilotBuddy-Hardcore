using Bots.Hardcore;

internal static class MammothDeliveryTests
{
    public static void Run(Action<bool, string> check)
    {
        var delivery = new MammothDelivery(0);
        check(delivery.Choose(1, journalConfirmed: false, inVehicle: false, moverGuid: 0, canHandOver: false) == MammothDeliveryAction.Capture,
            "mammoth delivery starts with a client-observed capture target");
        delivery.CaptureRequested(17, 1);
        check(delivery.Choose(2, false, false, 0, false) == MammothDeliveryAction.Wait &&
            delivery.Choose(2, false, true, 0, false) == MammothDeliveryAction.Wait &&
            delivery.Choose(2, false, true, 54, true) == MammothDeliveryAction.Defer &&
            delivery.Choose(2, false, true, 17, false) == MammothDeliveryAction.Travel,
            "mammoth delivery waits for capture and never commands an unrelated vehicle");
        check(delivery.Choose(3, false, true, 17, true) == MammothDeliveryAction.HandOver &&
            delivery.Choose(4, true, true, 17, false) == MammothDeliveryAction.Exit &&
            delivery.Choose(5, true, false, 0, false) == MammothDeliveryAction.Complete,
            "mammoth delivery needs both journal credit and exit from the vehicle");
        check(delivery.Choose(241, false, true, 17, true) == MammothDeliveryAction.Exit &&
            delivery.Choose(242, false, false, 0, false) == MammothDeliveryAction.Defer,
            "mammoth delivery gives up after its deadline without recording quest completion");
    }
}
