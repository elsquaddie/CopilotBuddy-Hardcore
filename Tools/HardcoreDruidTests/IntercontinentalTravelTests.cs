using System.Numerics;
using Bots.Hardcore;

internal static class IntercontinentalTravelTests
{
    public static void Run(Action<bool, string> check)
    {
        var durotar = new Vector3(1331, -4649, 54);
        var tirisfal = new Vector3(2064, 288, 97);
        var warsong = new Vector3(2818, 6177, 122);
        var south = new Vector3(-12441, 215, 31);

        var north = IntercontinentalRoutes.Plan(1, 0, 15, durotar, tirisfal);
        var southern = IntercontinentalRoutes.Plan(1, 0, 28, durotar, south);
        check(north is [{ Entry: 164871 }] && southern is [{ Entry: 175080 }],
            "Horde travel chooses the right ship for the destination on the same continent");

        check(IntercontinentalRoutes.Plan(1, 530, 57, durotar).Length == 0 &&
            IntercontinentalRoutes.Plan(1, 530, 58, durotar) is [_, { Entry: 4354 }] &&
            IntercontinentalRoutes.Plan(530, 0, 58, new(-248, 921, 84)) is [{ Entry: 4352 }],
            "the Dark Portal route opens at the Outland bracket and includes the client area trigger in each direction");

        check(IntercontinentalRoutes.Plan(1, 571, 67, durotar).Length == 0 &&
            IntercontinentalRoutes.Plan(1, 571, 68, durotar, warsong) is [{ Entry: 186238 }] &&
            IntercontinentalRoutes.Plan(571, 1, 68, warsong, durotar) is [{ Entry: 186238 }] &&
            IntercontinentalRoutes.Plan(530, 571, 68, new(-1900, 5450, -12)).LastOrDefault()?.DestinationMap == 571,
            "Northrend can be reached from Classic and from Outland and has a return route");

        check(IntercontinentalRoutes.Plan(1, 0, 15, durotar, tirisfal, leg => leg.Entry != 164871)
                is [{ Entry: not 164871 }],
            "a deferred zeppelin route leaves an eligible alternate");

        var ship = north[0];
        var crossing = new IntercontinentalCrossing(ship);
        crossing.MarkBoarding(100);
        check(crossing.Observe(1, durotar, 99) == IntercontinentalArrival.Unexpected &&
            crossing.Observe(1, durotar, 100) == IntercontinentalArrival.Riding &&
            crossing.Observe(0, tirisfal, 100) == IntercontinentalArrival.Riding &&
            crossing.Observe(0, tirisfal, 0) == IntercontinentalArrival.Unexpected,
            "a map change and an uncommanded detachment cannot complete a ship crossing");
        crossing.MarkDisembarking();
        check(crossing.Observe(0, tirisfal + new Vector3(80, 0, 0), 0) == IntercontinentalArrival.Unexpected &&
            crossing.Observe(0, tirisfal, 0) == IntercontinentalArrival.Arrived,
            "ship arrival requires a verified dock and disembarkation");

        var portal = IntercontinentalRoutes.Plan(0, 530, 58, new(-11901, -3209, -14))[0];
        var trigger = new IntercontinentalCrossing(portal);
        check(trigger.Observe(530, portal.Arrival, 0) == IntercontinentalArrival.Unexpected,
            "an unsolicited portal arrival cannot confirm a travel leg");
        trigger.MarkPortalEntered();
        check(trigger.Observe(0, portal.Approach, 0) == IntercontinentalArrival.Waiting &&
            trigger.Observe(530, portal.Arrival + new Vector3(100, 0, 0), 0) == IntercontinentalArrival.Unexpected &&
            trigger.Observe(530, portal.Arrival, 0) == IntercontinentalArrival.Arrived,
            "a portal crossing needs a client map and position change near its destination");
    }
}
