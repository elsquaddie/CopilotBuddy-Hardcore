// Independent offline check. One movement transition must have just one owner.
internal static class HaltAttributionRegression
{
    public static void Run()
    {
        static int Count(int requests)
        {
            var ledger = new EffectLedger();
            var basis = new Snapshot(1, 100, new Point(0,0,0), Stage.Absent, Stage.Absent,
                [], new(), Moving:true);
            for (int i = 1; i <= requests; ++i)
            {
                var f = basis with { Seq = i, Time = 100 + .03*i };
                _ = ledger.Observe(f).ToArray();
                ledger.Start(new Receipt(i, new ActionPlan(Op.Halt, "offline"), "halt", f.Time), f);
            }
            var stopped = basis with { Seq = requests+1, Time = 100+.03*(requests+1), Moving=false };
            return ledger.Observe(stopped).Count(r => r.Result=="confirmed" && r.Evidence=="halted");
        }
        int control=Count(1), many=Count(71);
        Console.WriteLine($"halted: single={control}, 71 repeated={many}");
        if (control!=1) throw new InvalidDataException("Check fixture. Expected one valid stop.");
        if (many!=1) Environment.ExitCode=1;
    }
}
