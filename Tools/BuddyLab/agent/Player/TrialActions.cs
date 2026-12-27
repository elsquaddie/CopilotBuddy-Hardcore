internal sealed partial class TrialWorld
{
    public string Apply(Snapshot s,ActionPlan a)
    {
        if(Village?.Casting==true && a.Op==Op.Wait) return "idle";
        receipt=null;
        if(a.Op is Op.Wait or Op.Done or Op.Stop) return "idle";
        // The client releases its movement request but does not hard-stop
        // click-to-move. Already issued short destinations can still finish.
        if(a.Op==Op.Halt)
        {
            if(movement?.State=="stalled" || now<blockUntil) destination=null;
            return "halt";
        }
        string effect;
        if(Spec.DropCommand && !Dropped && a.Op is Op.Accept or Op.Cast or Op.Gather)
        {
            Dropped=true;
            effect="stale";
        }
        else effect=Dispatch(s,a);
        receipt=new(s.Seq,a,effect,now);
        if(receipt.Issued) issued[a.Op]=issued.GetValueOrDefault(a.Op)+1;
        else Denied++;
        return effect;
    }

    private string Dispatch(Snapshot s,ActionPlan a)
    {
        if(a.Trade!=null || a.Op==Op.HarvestTrade)
            return Workshop?.Dispatch(s,a,ref ui,ref coins)??"unsupported";
        var unit=enemies.Find(u=>u.State.Id==a.Id);
        switch(a.Op)
        {
            case Op.Walk or Op.Escape or Op.Kite or Op.CloseRange when a.Point is { } point:
                if(!float.IsFinite(point.X+point.Y+point.Z) || point.Distance(pos)>13.5 ||
                   (!ServiceArea(point) && !(Tour?.Contains(s.Map,point)??Pilot.Inside(s.Map,point))) || ui.Pane!=Pane.None ||
                   (a.Op==Op.Walk ? Fighting || !FieldSafety.ClearWalk(s,a,point) :
                     a.Op==Op.CloseRange ? !FieldSafety.Allowed(s,a) : !Fighting || !s.SafeEscape(point)))
                {destination=null;return "invalid-step";}
                if(Spec.Block && !Blocked && accepted.Count>0){blockUntil=now+3.5;Blocked=true;}
                if(destination==null){lastMotion=now;lastPosition=pos;}
                if(destination!=null && now-lastRequest<.085) return "following";
                lastRequest=now;
                destination=point;
                return "walk";
            case Op.Focus when unit?.State is {Dead:false,Attacker:true}:
                target=a.Id;return "focus";
            case Op.CancelCast when casting!=null:
                casting=null;return "cancel";
            case Op.Stomp when s.CanStomp && now>=stompUntil:
                foreach(var foe in enemies.Where(x=>x.State.Attacker && x.State.Pos.Distance(pos)<8)) foe.StunnedUntil=now+2;
                stompUntil=now+120;return "stomp";
            case Op.Cast or Op.Heal:
                return Cast(s,a,unit);
            case Op.Melee when unit?.State is {Attacker:true,Dead:false} && unit.State.Pos.Distance(pos)<=4.5 && now>=gcd:
                Strike(unit,Math.Max(2,Spec.Hit/3));gcd=now+2;return "melee";
        }
        if(Fighting && a.Op==Op.Close && a.Id!=0 && a.Id==providerId &&
            ui.Pane is Pane.Gossip or Pane.Offer or Pane.Progress or Pane.Reward)
        {ui=new();providerId=0;return "close";}
        if(Fighting || s.Moving || s.Casting) return "held";
        if(a.Op is Op.DiscoverFlight or Op.VisitMaster or Op.StudySkill or Op.LeaveMaster)
            return UseService(s,a);
        if(Journey?.Dispatch(s,a,Inventory!,ref ui,ref coins,ref slots,ref water) is { } trade) return trade;
        if(Village?.Dispatch(s,a,ref ui,ref coins,ref water,ref slots) is { } service) return service;
        if(Spec.Market!=null && a.Op is Op.VisitVendor or Op.Sell or Op.BuyBag or Op.EquipBag or Op.Equip)
            return Inventory!.Trade(s,a,ref ui,ref coins,ref slots);
        switch(a.Op)
        {
            case Op.Drink when water>0 && now>=drinkUntil && a.Item==s.Bag!.Drink:
                drinkUntil=now+Math.Min(10,(Spec.Mana-mana)/(.095*Spec.Mana));water--;
                if(Journey!=null && water==0) slots++;
                return "Drink";
            case Op.Eat when now>=foodUntil && a.Item==s.Bag!.Food:
                foodUntil=now+Math.Min(9,(Spec.Hp-hp)/(.12*Spec.Hp));return "Eat";
            case Op.VisitVendor when Spec.Merchant && a.Id==1 && Near(camp):
                ui=new(Pane.Merchant);return "VisitVendor";
            case Op.Sell when ui.Pane==Pane.Merchant && junk && a.Sale?.Guid==7:
                slots++;junk=false;coins+=15;return "Sell";
            case Op.LeaveService when ui.Pane==Pane.Merchant:
                ui=new();return "LeaveService";
            case Op.Interact when ui.Pane==Pane.None && unit?.State is {Dead:true,OwnLoot:true} corpse && Near(corpse.Pos):
                ui=new(Pane.Loot,LootId:a.Id);return "interact";
            case Op.Gather when ui.Pane==Pane.None && slots>0 &&
                resources.Find(r=>r.Id==a.Id && Near(r.Pos)) is { } node && (s.Wants(a.Quest,node.Entry,true) ||
                    a.Quest==0 && node.Cache && Tour!=null && s.Hp>=85 && !Passage.Unsafe(s,node.Pos)):
                ui=new(Pane.Loot,LootId:a.Id);return "gather";
            case Op.TakeLoot when ui.Pane==Pane.Loot && ui.LootId==a.Id && slots>0:
                if(unit?.State is {Dead:true,OwnLoot:true} dead)
                {
                    Credit(dead.Entry,true);
                    if(Journey==null && CorpseCopper>0) coins=checked(coins+CorpseCopper);
                    Journey?.Loot(dead,Inventory!,random,ref coins,ref slots);
                    enemies.Remove(unit);
                }
                else if(resources.Find(r=>r.Id==a.Id) is { } site)
                {
                    if(site.Cache)
                    {
                        if(Tour==null || !Tour.Loot(site,ref slots,ref water,random)) return "loot-changed";
                    }
                    else {Credit(site.Entry,true,true);ScheduleRespawn(site.Id);}
                    resources.Remove(site);
                }
                else return "loot-changed";
                ui=new();return "loot";
            default: return Talk(a);
        }
    }

    private string Cast(Snapshot s,ActionPlan a,Unit? unit)
    {
        var spell=Spec.Skills.FirstOrDefault(k=>k.Rank==a.Spell);
        if(spell==null){BadCommands++;return "unknown";}
        if(casting!=null || now<gcd || mana<spell.Cost || s.Moving && spell.CastMs>0) return "held";
        if(a.Op==Op.Cast)
        {
            if(ui.Pane!=Pane.None || s.Moving) return "held";
            var observed=s.Units.FirstOrDefault(x=>x.Id==a.Id);
            if(unit==null || observed==null || observed.Dead || !observed.Sight ||
                !spell.InRange(observed.Pos.Distance(pos),!Fighting && a.GuardedSource==0)) return "out-of-range";
            bool allowed=Fighting ? observed.Attacker && a.Forecast==null :
                FieldSafety.Admission(s,a,Journey?.Plan.Authorized(a.Id)==true?a.Id:0)==PullAdmission.Open;
            if(!allowed)
            {
                BadCommands++;
                return "unsafe";
            }
            if(spell.Base==339)
            {
                if(!Fighting || !FieldSafety.Allowed(s,a) || observed.RootImmune || s.Travel?.Outdoors==false) return "held";
            }
            else target=a.Id;
        }
        if(a.Op==Op.Heal && spell.Base is 5185 or 774) Heals++;
        if(spell.Base==5185) FirstHealSent??=now;
        gcd=now+1.5;
        drinkUntil=foodUntil=0;
        if(spell.CastMs>0) casting=(spell,a.Id,now+spell.CastMs/1000.0+(spell.Base==5185?HealLag:0));
        else Complete(spell,a.Id);
        return a.Op==Op.Cast?"cast":spell.Base is 1126 or 467?"buff":"heal";
    }

    private string Talk(ActionPlan a)
    {
        int q=a.Quest;
        switch(a.Op)
        {
            case Op.Interact when ui.Pane==Pane.None:
                var c=people.Find(p=>p.id==a.Id).contact;
                if(c==null || !Near(c.Pos)) return "provider-changed";
                providerId=a.Id;
                ui=new(Pane.Gossip,Offers:Offers(c).ToArray(),TurnIns:Returns(c).ToArray());return "provider";
            case Op.SelectOffer when ui.Pane==Pane.Gossip && ui.Offers?.Contains(q)==true:
                ui=new(Pane.Offer,q);return "offer";
            case Op.Accept when ui.Pane==Pane.Offer && ui.Quest==q && !paid.Contains(q) && accepted.Add(q):
                ui=new();return "accept";
            case Op.SelectTurnIn when ui.Pane==Pane.Gossip && ui.TurnIns?.Contains(q)==true:
                ui=new(Pane.Progress,q);return "turn-in";
            case Op.Continue when ui.Pane==Pane.Progress && ui.Quest==q && Ready(q):
                var choices=Spec.Rewards?.GetValueOrDefault(q)??[];
                ui=new(Pane.Reward,q,Rewards:choices.Length,Choices:choices);return "continue";
            case Op.Claim when ui.Pane==Pane.Reward && ui.Quest==q && Ready(q):
                if(ui.Rewards>0 && ui.Choices?.Any(r=>r.Usable && r.Index==a.Reward && r.Item==a.Item)!=true)
                {BadCommands++;return "reward-changed";}
                accepted.Remove(q);
                rewards.Enqueue((now+.15+random.NextDouble()*.45,q));
                ui=new();return "claim";
            case Op.Close:
                ui=new();return "close";
            default:return "held";
        }
    }
}
