// A travel cooldown can expire on the way to the next site. A refusal that
// persists even at full resources stays attached to this occupant until the
// world changes or another kill supplies new evidence to the combat forecast.
internal sealed class CampaignVeto
{
    private readonly Dictionary<Spawn,ulong> rejected=[];

    public void Rejected(Spawn spawn,Actor target,Forecast estimate,int maxMana)
    {
        if(BattleForecast.ExcessiveLoss(100,estimate) || (long)estimate.Mana+estimate.Reserve>maxMana)
            rejected[spawn]=target.Id;
    }

    // Gaining experience elsewhere cannot make an already gray unit rewarding.
    private readonly Dictionary<Spawn,ulong> gray=[];

    public bool Unrewarding(Spawn spawn,Actor mob,int level)
    {
        if(CampaignExperience.KillXp(level,mob.Level)>0) return false;
        gray[spawn]=mob.Id;
        return true;
    }

    public bool Blocked(Spawn spawn,Actor[] visible)
    {
        if(!gray.TryGetValue(spawn,out var id) && !rejected.TryGetValue(spawn,out id)) return false;
        if(!visible.Any(a=>!a.Dead && a.Pos==spawn.Pos && a.Entry==spawn.Entry && a.Id!=id)) return true;
        gray.Remove(spawn);
        rejected.Remove(spawn);
        return false;
    }

    public void Progress()=>rejected.Clear();
}
