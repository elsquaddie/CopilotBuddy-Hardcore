// Same observation and original order on both builds. No unobserved consequences.
internal static class AdmissionArchive
{
    internal static void Run()
    {
        Pilot.UseLocalIndex();
        foreach(var (date,seq) in new[]{("20261220-062542",6424),("20261221-055246",24126)})
        {
            var path=Path.Combine(Paths.Root,"datasets","agent",$"field-{date}.jsonl");
            var rows=FieldReview.Lines(path).Where(line=>line.Contains($"\"Seq\":{seq},")).Select(FieldRow.Read)
                .Where(r=>r.Mode=="f31" && (r.Frame.Seq==seq || r.Reply?.Seq==seq)).Take(2).ToArray();
            var s=rows.Single(x=>x.Frame.Seq==seq).Frame;
            var shot=rows.Single(x=>x.Reply?.Seq==seq).Reply!.Action;
            if(rows[0].Session!=rows[1].Session || shot.Op!=Op.Cast) throw new InvalidDataException("changed recording");
            var mob=s.Units.Single(u=>u.Id==shot.Id);
            Console.WriteLine($"{date} seq={seq} target={mob.Entry} level={s.Level}->{mob.Level} neighbors={s.Neighbors(mob)} original={shot.Forecast?.Neighbors} attack={s.CanEngage(mob)} position={s.CanPosition(mob)} opening={FieldSafety.Opening(s,shot)} allowed={FieldSafety.Allowed(s,shot)} recovering={FieldSafety.Allowed(s with {LinkRecovering=true},shot)}");
            foreach(var u in s.Units.Where(u=>u.Hostile && !u.Dead && u.Id!=mob.Id).OrderBy(u=>s.Pos.Flat(u.Pos)).Take(3))
                Console.WriteLine($"  {u.Entry} level={u.Level} player={s.Pos.Flat(u.Pos):f2} projected={s.Pos.Flat(s.Ahead(u)):f2} target={mob.Pos.Flat(u.Pos):f2} buffer={Passage.Buffer(u)} helpRadius={Assistance.Radius(mob,u)} risk={Assistance.Risk(s,mob,u,23)} included={s.Helpers(mob).Any(v=>v.Id==u.Id)}");
        }
    }
}
