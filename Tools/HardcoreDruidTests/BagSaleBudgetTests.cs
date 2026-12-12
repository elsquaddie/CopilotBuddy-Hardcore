using Bots.Hardcore;

internal static class BagSaleBudgetTests
{
    public static void Run(Action<bool, string> check)
    {
        var bags = new BagSaleBudget();
        bags.Observe(1, 215);
        check(bags.TryBeginSearch(0) && bags.TryBeginSearch(8) && bags.TryBeginSearch(16) &&
            !bags.TryBeginSearch(24), "one free slot and no merchant exhaust the search budget");
        bags.Defer(24);
        bags.Observe(1, 215);
        check(bags.Deferred && !bags.WaitForSpace && !bags.TryBeginSearch(300),
            "one free slot releases the quest tick without restarting the same search");
        bags.Observe(0, 215);
        check(bags.Deferred && bags.WaitForSpace && !bags.TryBeginSearch(301),
            "zero free slots wait explicitly after the same failure");
        bags.Observe(1, 215);
        check(!bags.Deferred && bags.TryBeginSearch(302), "a newly freed slot lets a deferred sale retry");
        check(bags.CanContinue(391.9) && !bags.CanContinue(392), "a running vendor visit has a deadline");
        bags.Defer(392);
        bags.Observe(1, 17);
        check(!bags.Deferred && bags.TryBeginSearch(393), "entering another zone reopens the vendor search");

        var field = new BagSaleBudget();
        field.Observe(0, 215);
        field.Defer(24);
        check(field.WaitForSpace && !field.TryResume(53.9, reachableMerchant: false) &&
            field.TryResume(54, reachableMerchant: false) && field.TryBeginSearch(54),
            "full bags in the field reopen a bounded merchant search without an outside event");
        field.Defer(70);
        check(field.TryResume(71, reachableMerchant: true) && !field.Deferred,
            "a verified live merchant wakes bag recovery immediately");
        field.Observe(1, 215);
        field.Defer(72);
        check(!field.TryResume(200, reachableMerchant: false) && !field.WaitForSpace &&
            field.TryResume(201, reachableMerchant: true),
            "one free slot leaves regular work running until a reachable seller appears");
        check(BagSaleBudget.SearchRadius(0) >= 650 && BagSaleBudget.SearchRadius(1) == 250 &&
            BagSaleBudget.VisitTimeout(650) > 160 && BagSaleBudget.VisitTimeout(20) == 60,
            "the full-bag fallback allows a verified trip back to town within a distance-based visit deadline");
    }
}
