using Styx.Logic;
using Styx.Logic.Pathing;
using Styx.Logic.POI;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private double _taxiBoardBy, _nextTaxiAttempt;
    private bool _wasOnTaxi;

    private bool TryQueueLevelingTaxi(WoWPoint destination)
    {
        var me = _scene.Me;
        double now = _scene.Now;
        if (!UsePlayerbotsQuestPlanner || BotPoi.Current.Type != PoiType.None || now < _nextTaxiAttempt ||
            me.Location.Distance2D(destination) < 400 || me.MovementInfo.RunSpeed <= 0 || !FlightPaths.CanTakeFlightPaths)
            return false;

        _nextTaxiAttempt = now + 30;
        if (!FlightPaths.ShouldTakeFlightpath(me.Location, destination, me.MovementInfo.RunSpeed) ||
            !FlightPaths.SetFlightPathUsage(me.Location, destination, out _, out _) || BotPoi.Current.Type != PoiType.Fly)
            return false;

        _taxiBoardBy = now + 90;
        ResetTravel();
        Status("heading to a known flight master for the leveling route");
        return true;
    }

    private bool ObserveLevelingTaxi()
    {
        if (_scene.Me.OnTaxi)
        {
            _wasOnTaxi = true;
            Status("on taxi; waiting for arrival before resuming leveling");
            return true;
        }
        if (_wasOnTaxi)
        {
            _wasOnTaxi = false;
            _taxiBoardBy = 0;
            FlightPaths.Reset();
            ResetTravel();
            Status("taxi arrived; resuming the leveling route");
            return true;
        }
        if (_taxiBoardBy > 0 && (_scene.Now >= _taxiBoardBy || BotPoi.Current.Type != PoiType.Fly))
        {
            _taxiBoardBy = 0;
            _nextTaxiAttempt = _scene.Now + 180;
            FlightPaths.Reset();
            ResetTravel();
            Status("taxi did not depart; returning to ground route selection");
        }
        return false;
    }
}
