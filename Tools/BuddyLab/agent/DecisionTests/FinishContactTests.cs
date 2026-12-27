using System.Text.Json;

internal static class FinishContactTests
{
    internal static void Run(string file)
    {
        Pilot.UseLocalIndex();
        var frames=JsonSerializer.Deserialize<Snapshot[]>(File.ReadAllText(file))!;
        var d=AutoSafetyReplayTests.Player(frames[0]);
        var last=frames.Single(f=>f.Seq==26328);
        bool withdrawing=false;
        foreach(var f in frames.Where(f=>f.Seq<last.Seq))
        {
            var a=d.Step(f);
            if(a.Op==Op.Escape) withdrawing=true;
            if(f.Seq is 26086 or 26211 or 26327)
                Console.WriteLine($"{f.Seq}: hp={f.Hp} {a.Op} {a.Reason}");
        }
        var unit=last.Units.Single(u=>u.Attacker && !u.Dead);
        var shot=d.Step(last);
        Console.WriteLine($"26328: was withdrawing={withdrawing}, hp={last.Hp}, enemy={unit.Health}, {shot.Op} {shot.Spell} {shot.Reason}");
        if(!withdrawing || shot.Op!=Op.Cast || shot.Id!=unit.Id || shot.Spell!=8921 || !FieldSafety.Allowed(last,shot))
            throw new InvalidDataException("Did not take the verified instant finish after healing");
        var guard=new Druid();
        var other=unit with {Entry=unit.Entry+1,Id=unit.Id+1,Health=4,Hp=3};
        var next=last with {Units=[other],Target=other.Id};
        if(guard.LastImpact(next,other) is not {Op:Op.Cast} second || second.Id!=other.Id)
            throw new Exception("unrelated isolated pursuit");
        var vital=last.Vitals!;
        foreach(var bad in new[]{last with {Hp=37},last with {Target=0},last with {LinkRecovering=true},
            last with {Units=[unit,other]},last with {Vitals=vital with {Gcd=true}},
            last with {Vitals=vital with {Stunned=true}},last with {Vitals=vital with {Mana=29}},
            last with {Units=[unit with {Health=0}]},last with {Units=[unit with {Health=11}]},
            last with {Units=[unit with {Elite=true}]},last with {Units=[unit with {Dotted=true}]}})
            if(guard.LastImpact(bad,bad.Units.First(u=>u.Id==unit.Id))!=null) throw new Exception("unsafe endgame");
        guard.Sent(next,new(next.Seq,second,"cast",next.Time));
        if(guard.LastImpact(next with {Time=next.Time+.2},other)!=null) throw new Exception("repeat before effect");
        Console.WriteLine("PASS second pursuer, reserve, control, adds, stale link, range of damage and duplicate receipt");
    }
}
