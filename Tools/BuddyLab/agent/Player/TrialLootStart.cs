// A previously killed unit is an initial condition only. TrialActions still
// owns the interaction, loot roll, journal credit and removal.
internal sealed partial class TrialWorld
{
    internal void StartWithBody(int entry)
    {
        if(now!=0 || Kills!=0 || issued.Count!=0 || !accepted.Any()) throw new InvalidDataException("Trial already running");
        var body=enemies.Single(x=>x.State.Entry==entry);
        body.State=body.State with {Health=0,Hostile=false,Dead=true,Free=false,OwnLoot=true};
    }
}
