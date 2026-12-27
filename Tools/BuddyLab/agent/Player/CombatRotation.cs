// Time in seconds, health in percentage points, spend in spellbook mana.
// This orders alternatives after admission. It never makes a pull safer.
internal readonly record struct CombatRotation(Snapshot Frame,Actor Enemy,double Incoming,double Decline)
{
    internal static double Delay(Snapshot s)=>s.Last is {Issued:true,AgeMs:>=0 and <=250} r &&
        s.Time-r.At is >=0 and <=1?r.AgeMs.Value/1000d:.15;

    // Includes a small reaction margin between the next two commands.
    internal static double UntilHeal(Snapshot s,Ability? heal)=>
        (heal?.CastMs??1500)/1000d+Delay(s)+.2;

    internal double After(double seconds)=>Frame.Hp-Incoming*seconds;
    internal double UntilAttack(Ability? spell)=>spell==null?2:
        BattleForecast.CastTime(spell,Delay(Frame));

    private int Hit(Ability? wrath)=>wrath==null?0:CampaignStats.MinimumHit(Frame.Level,wrath.Rank);
    internal bool InstantFinish(Ability moon,Ability? wrath)
    {
        int hit=Hit(wrath);
        // No credit for future ticks in an emergency. If actual points are
        // unknown or a single impact is doubtful, keep the ordinary heal.
        return Enemy is {Health:>0,Dotted:false,Elite:false} && Enemy.Health<=hit/4 &&
            moon.CastMs==0 && After(Delay(Frame)+.2)>Forecast.SafetyReserve &&
            After(UntilAttack(moon))>Forecast.SafetyReserve;
    }

    // A melee enemy closes while spells are cast. An early kill at range
    // leaves a longer walk to the body. Reserve mana is never spent here.
    private double Cycle(double seconds,double spend,int reserve)
    {
        double gap=Math.Max(0,Frame.Pos.Distance(Enemy.Pos)-4);
        double pickup=Enemy.KnownMelee && !Enemy.Rooted?Math.Max(0,gap-7*seconds):gap;
        var v=Frame.Vitals!;
        double shortage=Math.Max(0,reserve+spend-v.Mana);
        double drink=shortage/Math.Max(1,.095*v.Max);
        return seconds+EncounterCost.LootSeconds(pickup)+drink;
    }

    internal bool PreferMoon(Ability moon,Ability? wrath,int reserve)
    {
        if(Enemy.Dotted || Enemy.Hp<65 || Frame.Mana<=45) return false;
        if(wrath==null) return true;
        int hit=Hit(wrath);
        if(hit==0 || Enemy.Health<=0) return false;
        double cadence=UntilAttack(wrath),gcd=UntilAttack(moon);
        double attacks=(double)Enemy.Health/hit;
        double lifetime=Math.Min(attacks*cadence,Decline>.5?Enemy.Hp/Decline:double.PositiveInfinity);
        if(lifetime<6+Delay(Frame)) return false;
        // Conservative fractional-hit approximation. Credit only ticks
        // that still fit after the expected acceleration of the kill.
        int ticks=Math.Min(4,(int)((lifetime-Delay(Frame))/3));
        double saved=.5+.25*ticks;
        if(lifetime+gcd-saved*cadence<ticks*3+Delay(Frame)) saved-=.25;
        double remaining=Math.Max(0,attacks-saved);
        return Cycle(gcd+remaining*cadence,moon.Cost+remaining*wrath.Cost,reserve)<=
            Cycle(attacks*cadence,attacks*wrath.Cost,reserve);
    }
}
