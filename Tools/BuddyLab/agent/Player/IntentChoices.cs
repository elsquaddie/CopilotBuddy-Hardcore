// Snapshot-only advice. The caller owns pauses, expiry and proof of any effect.
internal static class IntentChoices
{
    public static IntentChoice? Select(Snapshot s,IntentChoice? current,Func<IntentChoice,bool> allowed,
        bool preferLoot=false)
    {
        if(s.Dead || s.Hp<=0 || s.Blocked) return new(IntentKind.Stop);
        if(s.Units.Any(u=>u.Attacker && !u.Dead))
        {
            // Reuse the tactical ordering without sharing a live Druid's combat history.
            var view=current is {Kind:IntentKind.Defend,Target:>0} ? s with {Target=current.Target} : s;
            var attacker=new Druid().Threat(view);
            return attacker is {Id:>0} ? new(IntentKind.Defend,attacker.Id) : new(IntentKind.Wait);
        }
        if(s.Combat || s.Casting || s.Ui.Pane==Pane.Other) return new(IntentKind.Wait);
        // During the post-combat check, natural regeneration can clear the
        // need for rest before the director ever starts it. Do not retain the
        // recovery threshold over nearby loot once both agree it is safe.
        if(preferLoot && current?.Kind==IntentKind.Recover && !NeedsRest(s,null) &&
            s.Slots>0 && !s.Returning && !s.Guarding &&
            s.Bag is {Drinking:false,Eating:false} && s.Ui.Pane==Pane.None)
        {
            var near=s.Units.Where(u=>u.Dead && u.OwnLoot && u.Reach).Select(u=>(u.Id,u.Pos));
            if(Prefer(s,IntentKind.Loot,near,current,allowed) is { } ready) return ready;
        }
        if(NeedsRest(s,current)) return new(IntentKind.Recover);
        if(s.Ui.Pane==Pane.Loot)
        {
            // A window alone proves neither ownership nor successful collection.
            if(s.Slots>0 && s.Ui.LootId!=0 && current is {Kind:IntentKind.Cache or IntentKind.Loot} &&
                current.Target==s.Ui.LootId && allowed(current) &&
                (current.Kind==IntentKind.Cache || s.Units.Any(u=>u.Id==current.Target && u.Dead && u.OwnLoot)))
                return current;
            return new(IntentKind.Wait);
        }
        if(s.Ui.Pane!=Pane.None || s.Slots<1) return null;

        var bodies=s.Units.Where(u=>u.Dead && u.OwnLoot && (u.Reach || !s.Guarding && !s.Returning) &&
            s.Pos.Distance(u.Pos)<40).Select(u=>(u.Id,u.Pos));
        var loot=Prefer(s,IntentKind.Loot,bodies,current,allowed);
        if(loot!=null) return loot;

        // Director reserves the last free slot for quest work.
        if(s.Slots<=1 || s.Returning || s.Guarding || s.Camp?.Kitchen?.Open==true ||
            Discovery.NeedsBagSpace(s)) return null;
        var caches=(s.Resources??[]).Where(r=>r.Cache && s.Pos.Distance(r.Pos)<=45).Select(r=>(r.Id,r.Pos));
        return Prefer(s,IntentKind.Cache,caches,current,allowed);
    }

    private static bool NeedsRest(Snapshot s,IntentChoice? current)
    {
        if(current?.Kind==IntentKind.Recover) return s.Hp<95 || s.Mana<95;
        if(s.Hp<85 || s.Mana<75) return true;
        if(s.Vitals is not {Max:>0} life || s.Hp>=95 && s.Mana>=95) return false;
        int Cost(int id)=>life.Skills.FirstOrDefault(a=>a.Base==id)?.Cost??0;
        return life.Mana<Math.Min(Cost(5176)*5+Cost(5185)*2+Cost(8921),life.Max*.8);
    }

    private static IntentChoice? Prefer(Snapshot s,IntentKind kind,IEnumerable<(ulong Id,Point Pos)> options,
        IntentChoice? current,Func<IntentChoice,bool> allowed)
    {
        // Check the previous candidate again before giving it precedence.
        foreach(var item in options.Where(x=>x.Id!=0)
            .OrderByDescending(x=>current?.Kind==kind && current.Target==x.Id)
            .ThenBy(x=>s.Pos.Distance(x.Pos)).ThenBy(x=>x.Id))
        {
            var choice=new IntentChoice(kind,item.Id);
            if(allowed(choice) && !Passage.Unsafe(s,item.Pos) && !s.Units.Any(u=>u.Hostile && !u.Dead &&
                Math.Min(u.Pos.Flat(item.Pos),s.Ahead(u).Flat(item.Pos))<Passage.Buffer(u)))
                return choice;
        }
        return null;
    }
}
