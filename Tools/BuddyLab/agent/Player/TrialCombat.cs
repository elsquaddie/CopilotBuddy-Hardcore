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
    private bool EncounterOver=>Spec.Encounter==null || startedFight && !Fighting && missiles.Count==0 &&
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
            var actor=new Actor(++next,u.Entry,at,Spec.Level+u.RankDelta,Attacker:!u.Ambient,
                Hostile:true,Health:u.Health,Elite:u.Elite,Aggro:18);
            enemies.Add(new(actor,u.Health,u.Speed,u.Swing){NextHit=now+.6+random.NextDouble()*.5,Challenge=u});
        }
    }

    // Fork an isolated encounter from an observed decision boundary. Original
    // IDs are discarded. The archive has no remaining aura or swing timers.
    internal void RestoreFight(Snapshot s,double controlSeconds,int hotTicks)
    {
        var actors=s.Units.Where(u=>!u.Dead && (u.Hostile || u.Attacker)).ToArray();
        if(startedFight || enemies.Count!=0 || Spec.Encounter is not { } fight ||
            fight.Enemies.Length!=actors.Length || s.Level!=Spec.Level || s.Map!=Spec.Map ||
            s.Vitals is not {Gcd:false,Stunned:false} life || s.Casting || s.Dead || s.Moving ||
            !actors.Any(u=>u.Attacker) || controlSeconds<0 || hotTicks is <1 or >5)
            throw new InvalidDataException("Invalid encounter boundary");
        pos=physics.Map(s.Pos,s.Pos,s.Map).Ground(s.Pos);
        if(pos.Distance(s.Pos)>2) throw new InvalidDataException("Archive floor mismatch");
        hp=s.Hp*Spec.Hp/100.0;
        mana=life.Mana;
        mark=life.Mark;
        thorns=life.Thorns;
        if(life.Hot) recovery.Apply(Spec.Skills.Single(k=>k.Base==774).Rank,0,hotTicks);
        stompUntil=life.StompReady?0:120;
        recovery.Spent(0);
        startedFight=true;
        for(int i=0;i<actors.Length;i++)
        {
            var actor=actors[i];
            var spec=fight.Enemies[i];
            if(actor.Id==s.Target) target=next+1;
            int full=Math.Max(actor.Health,(int)Math.Round(actor.Health*100.0/Math.Max(1,actor.Hp)));
            if(full<=0) throw new InvalidDataException("Unknown enemy health");
            enemies.Add(new(actor with {Id=++next},full,spec.Speed,spec.Swing)
            {
                NextHit=.6+random.NextDouble()*.5,Challenge=spec,
                RootUntil=actor.Rooted?controlSeconds:0,StunnedUntil=actor.Stunned?controlSeconds:0
            });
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
            a.Op==Op.Cast && effect=="cast" && Spec.Skills.Any(k=>k.Rank==a.Spell && k.Base!=339)) kite=true;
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
