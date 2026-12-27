// GUIDs can reappear. An observed right is useful even when contact was missed,
// but it cannot by itself turn an unobserved fight into a confirmed kill.
internal sealed partial class FieldEpisodes
{
    private sealed class Life(Actor actor,int serial,long episode,double at,bool respawn)
    {
        internal readonly int Entry=actor.Entry,Number=serial;
        internal long Episode=episode;
        internal bool Contact,Dead,Right;
        internal Point LastPos=actor.Pos;
        internal double? Deadline;
        internal bool Overflow,FromClear,Attached,Settled;
        internal long Root,Revision,Node;
        internal int Parent;
        internal double Seen=at;
        internal readonly double FirstHit=respawn?at:double.NegativeInfinity;
        internal string? Attempt;
    }
    private readonly Dictionary<ulong,Life> lives=[];
    private readonly List<LifeProof> lifeEvents=[];
    private Life Identify(Actor actor,double at)
    {
        if(lives.TryGetValue(actor.Id,out var life) && life.Entry==actor.Entry && (!life.Dead || actor.Dead) &&
            !(life.Dead && actor.OwnLoot && at-life.Seen>105 &&
              life.LastPos.Distance(actor.Pos)>=LootEvidence.PositionTolerance))
        {
            life.Seen=at;
            life.LastPos=actor.Pos;
            return life;
        }
        if(lives.Count>=256 && life==null)
            lives.Remove(lives.Where(x=>!bodies.ContainsKey(x.Key)).MinBy(x=>x.Value.Seen).Key);
        var task=current?.Target==actor.Id?current:null;
        return lives[actor.Id]=new(actor,++generation,task?.Id??++serial,at,life!=null)
        {
            FromClear=task?.Why=="clear",Attached=task!=null,Root=anchor,Parent=task?.Parent??owner,Revision=revision
        };
    }
    // The world can show a respawn before the planner decides to engage it.
    // Its observation number stays stable, but the first real job owns its loot.
    private void AttachLife(Actor target,Job task)
    {
        if(!lives.TryGetValue(target.Id,out var life) || life.Entry!=target.Entry ||
            life.Dead || life.Contact || life.Attempt!=null) return;
        life.Episode=task.Id;
        life.FromClear=task.Why=="clear";
        life.Attached=true;
        life.Root=anchor;
        life.Parent=task.Parent;
        life.Revision=task.Revision;
    }
    private void TrackLives(Snapshot s,Receipt? sent)
    {
        foreach(var u in s.Units)
        {
            if(u.Id==0) continue;
            bool attack=sent is {Command.Op:Op.Cast or Op.Melee} && sent.Command.Id==u.Id;
            bool recent=s.RecentEnemyHit && s.HitBy==u.Id;
            bool direct=u.Attacker && !u.Dead ||
                s.Signals?.Any(e=>e.Target==u.Id && e.Kind=="damage")==true;
            if(!attack && !direct && !recent && !(u.Dead && u.OwnLoot) && !lives.ContainsKey(u.Id)) continue;
            var life=Identify(u,s.Time);
            bool contact=direct || recent && s.MobHitAt>=life.FirstHit;
            if(attack && life.Attempt==null && (sent!.Command.Identity?.Life==null || sent.Command.Identity.Life==life.Number))
                life.Attempt=DecisionV2.Id(sent.Seq);
            void Emit(string state)=>lifeEvents.Add(new(u.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                life.Number,life.Episode,state,life.Attempt,life.Contact,life.Dead,life.Right));
            if(!life.Contact && contact && !life.Dead){life.Contact=true;Emit("contact");}
            if(!life.Dead && u.Dead){life.Dead=true;Emit("death");}
            if(!life.Right && u.Dead && u.OwnLoot){life.Right=true;life.Deadline=s.Time+105;Emit("right");}
        }
    }

    private ActionPlan WithIdentity(Snapshot s,ActionPlan a)
    {
        // C is the recipient of a clearing cast. B owns the blocked loot.
        // One operation cannot reuse the latter's life as the former's.
        ulong id=a.Id;
        var body=Find(id);
        var life=lives.GetValueOrDefault(id);
        if(a.Op is Op.Cast or Op.Melee or Op.Focus && s.Units.FirstOrDefault(x=>x.Id==id && !x.Dead) is {} living)
            life=Identify(living,s.Time);
        var result=a with
        {
            Identity=new(owner,revision,body?.Episode??life?.Episode??current?.Id??0,body?.Life??life?.Number,
                a.LootGuard==0?null:Find(a.LootGuard)?.Life),
            LifeEvents=lifeEvents.Count==0?null:lifeEvents.ToArray()
        };
        return result;
    }
}
