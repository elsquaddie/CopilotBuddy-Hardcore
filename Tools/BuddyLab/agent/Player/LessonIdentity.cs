// Local test adapter only. Its rows have fixed data and are numbered in
// presentation order. A live menu must supply its own prices and row numbers.
internal static class SimulatedTrainer
{
    internal static LocalFrame Menu(LocalFrame frame,long version)
    {
        var owner=frame.Npcs.Single(n=>n.Id==frame.Menu);
        var menu=new TrainerMenu(owner.Id,owner.Entry,version);
        var courses=owner.Lessons.Select((row,i)=>row with {Menu=menu,Index=i+1}).ToArray();
        return frame with {Trainer=menu,Npcs=frame.Npcs.Select(n=>n==owner?n with {Lessons=courses}:n).ToArray()};
    }
}
