// AzerothCore build 12340. Base effects for an unequipped druid without
// talents or gear. Keep fractional mana between observations.
internal sealed class TrialRecovery
{
    private double resume,next;
    private int ticks,amount;
    internal bool Active=>ticks>0;
    internal void Spent(double now)=>resume=now+5;
    internal double Mana(int level,double now,double dt)=>
        Math.Clamp(now-resume,0,dt)*CampaignStats.Regeneration(level);

    internal void Apply(int rank,double now,int remaining=5)
    {
        amount=CampaignStats.Periodic(rank);
        ticks=remaining;
        next=now+3;
    }

    internal int Ticks(double now)
    {
        int total=0;
        while(ticks>0 && now+1e-8>=next)
        {
            ticks--;
            next+=3;
            total+=amount;
        }
        return total;
    }
}
