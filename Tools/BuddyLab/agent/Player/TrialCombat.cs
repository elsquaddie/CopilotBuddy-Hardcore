// Deterministic, deliberately adversarial encounters. Units are fixtures, not
// inferred from a real player's combat log. A victory requires a witnessed end.
internal sealed record EncounterStats(int Evaded,int Extra,int Heals,int Roots,bool Interrupted,
    bool Retreated,bool Kited,bool AddDuringEscape);
internal sealed partial class TrialWorld
{
    private int Evaded,Unexpected,Heals,Roots;
    private bool Interrupted,startedFight,lateWave,retreated,kite;
    private ulong providerId;
    private double? escapedAt;
    private Point? kiteFrom;
    public EncounterStats? CombatStats=>Spec.Encounter==null?null:
        new(Evaded,Unexpected,Heals,Roots,Interrupted,retreated,kite,lateWave);
    private bool EncounterOver=>Spec.Encounter==null || startedFight && !Fighting &&
        (!Spec.Encounter.Enemies.Any(e=>e.OnRetreat) || lateWave);

    private void ActivateEncounter()
    {
        if(Spec.Encounter is not { } fight) return;
        bool late=startedFight;
        if(!late && fight.Dialog && ui.Pane!=Pane.Gossip) return;
        if(late && (escapedAt==null || now-escapedAt.Value<1 || lateWave || !fight.Enemies.Any(e=>e.OnRetreat))) return;
        if(late) lateWave=true;
        startedFight=true;
        foreach(var u in fight.Enemies.Where(e=>e.OnRetreat==late))
        {
            var at=pos with {X=pos.X+u.X,Y=pos.Y+u.Y};
            var actor=new Actor(++next,99003,at,Spec.Level+u.RankDelta,Attacker:!u.Ambient,
                Hostile:true,Health:u.Health,Elite:u.Elite,Aggro:18);
            enemies.Add(new(actor,u.Health,u.Speed,u.Swing){NextHit=now+.6+random.NextDouble()*.5,Challenge=u});
        }
    }

    public void RecordCombat(Snapshot s,ActionPlan a,bool retreat,string effect)
    {
        if(Spec.Encounter==null) return;
        retreated|=retreat;
        if(a.Op is Op.Escape or Op.Kite && effect is "walk" or "following")
        {
            if(retreat) escapedAt??=now;
            else kiteFrom??=s.Pos;
        }
        // Merely issuing a movement command is not a kite. Require both travel
        // and a subsequent successful attack on the same engagement.
        if(kiteFrom is { } origin && !retreat && s.Pos.Flat(origin)>3 &&
            a.Op==Op.Cast && effect=="cast" && a.Spell!=339) kite=true;
    }

    public string CheckEncounter()
    {
        var c=Spec.Encounter!;
        if(Unexpected>0) return "additional-aggro";
        if(Kills<c.MinKills || Evaded<c.MinEvaded) return "wrong-finish";
        if(c.ForbidRetreat && retreated) return "unnecessary-retreat";
        if(c.RequireEscape && escapedAt==null || c.RequireKite && !kite ||
            c.RequireRoots && Roots==0 || c.InterruptHeal && !Interrupted ||
            c.RequireStomp && !issued.ContainsKey(Op.Stomp) || c.Dialog && !issued.ContainsKey(Op.Close))
            return "maneuver-missing";
        return "survived";
    }
}
