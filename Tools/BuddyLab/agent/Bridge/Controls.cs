using Styx;
using Styx.Logic.Combat;
using Styx.Logic.Inventory.Frames.Gossip;
using Styx.Logic.Inventory.Frames.LootFrame;
using Styx.Logic.Inventory.Frames.Quest;
using Styx.Logic.Pathing;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

internal sealed class Controls
{
    public readonly Movement Motion=new();
    private double nextCast, nextUse;
    private ulong ownLoot, npc;
    public double ReturningUntil {get; private set;}
    private static WoWObject? Provider(Snapshot s,ulong id)
    {
        if(s.Sources?.FirstOrDefault(x=>x.Id==id && x.Reach) is not { } source) return null;
        WoWObject? found=source.Object ? ObjectManager.GetObjectByGuid<WoWGameObject>(id)
            : ObjectManager.GetObjectByGuid<WoWUnit>(id);
        if(found is not { IsValid:true,WithinInteractRange:true } || found.Entry!=source.Entry) return null;
        return found switch
        {
            WoWGameObject {IsQuestGiver:true} o=>o,
            WoWUnit { IsQuestGiver:true,IsHostile:false,Dead:false } u when Observation.Creature(u)=>u,
            _=>null
        };
    }
    private string UseSupplies(ActionPlan a,Snapshot s,Observation obs,LocalPlayer me)
    {
        if(s.Bag is not { } bag || s.Ui.Pane!=Pane.None || s.Vitals?.Gcd==true) return "held";
        if(a.Op is Op.Drink or Op.Eat && s.Units.Any(u=>!u.Dead && u.Hostile &&
            Math.Min(u.Pos.Flat(s.Pos),s.Ahead(u).Flat(s.Pos))<Passage.Buffer(u)+5)) return "unsafe-rest";
        switch(a.Op)
        {
            case Op.Equip when bag.Wear is { } w && w.Item==a.Item:
                if(!Equipment.PutOn(me,w)) return "gear-changed";
                break;
            case Op.Drink when a.Item>0 && a.Item==bag.Drink && !bag.Drinking && s.Mana<80:
                var water=Styx.Logic.Inventory.Consumable.GetBestDrink(false);
                if(water?.Entry!=a.Item) return "drink-changed";
                water.UseContainerItem();
                break;
            case Op.Eat when a.Item>0 && a.Item==bag.Food && !bag.Eating && s.Hp<88:
                var food=Meals.Best(me.Level);
                if(food?.Entry!=a.Item) return "food-changed";
                food.UseContainerItem();
                break;
            case Op.Hearth when bag.CanHearth && a.Item==6948 && s.Time>=ReturningUntil &&
                !s.Units.Any(u=>u.Hostile && !u.Dead && Math.Min(u.Pos.Flat(s.Pos),s.Ahead(u).Flat(s.Pos))<Passage.Buffer(u)+(a.Point==null?0:6)):
                ReturningUntil=s.Time+16;
                Lua.DoString("UseItemByName(6948)");
                break;
            default:return "supplies-changed";
        }
        nextUse=s.Time+.65;
        obs.Refresh(s.Time,a.Op==Op.Equip);
        return a.Op.ToString();
    }
    public void Release()=>Motion.Release();

    public string Execute(ActionPlan a,Snapshot s,LocalPlayer me,Observation obs,bool onlyWalk)
    {
        if(s.Blocked || a.Op==Op.Halt) { Release(); return "halt"; }
        if(a.Op is Op.Wait or Op.Stop or Op.Done) return "idle";
        bool danger=s.Combat || s.Units.Any(u=>u.Attacker);
        if(s.Casting && a.Op==Op.CancelCast && !onlyWalk && danger &&
           (s.Hp<80 || s.Units.Count(x=>x.Attacker && !x.Dead)>1) &&
           s.Vitals?.CastingId==a.Spell && s.Vitals.Skills.Any(k=>k.Rank==a.Spell && k.Base==5176))
        { Lua.DoString("SpellStopCasting()");return "cancel"; }
        if(s.Casting || s.Dead || s.Hp<1 || !Pilot.Supported(s.Map,s.Zone)) return "changed";
        if(!onlyWalk && danger && a.Op==Op.Close && npc!=0 && a.Id==npc && a.Quest==s.Ui.Quest &&
            Provider(s,npc)!=null && s.Ui.Pane is Pane.Gossip or Pane.Offer or Pane.Progress or Pane.Reward)
        {
            if(s.Ui.Pane==Pane.Gossip && !s.Ui.Greeting) GossipFrame.Instance.Close();
            else QuestFrame.Instance.Close();
            obs.Refresh(s.Time);
            npc=0;
            return "close";
        }
        if(a.Op is Op.Escape or Op.Kite && !onlyWalk && danger && a.Point is Point exit)
        {
            float d=exit.Distance(s.Pos);
            if(!float.IsFinite(d) || d is <1 or >13.5f || s.Ui.Pane!=Pane.None || !Pilot.Inside(s.Map,exit) || !s.SafeEscape(exit) ||
                a.Op==Op.Kite && (s.Hp<60 || !s.Units.Any(u=>u.Attacker && !u.Dead && u.Id==a.Id)))
            {Release();return "exit-changed";}
            return Motion.Request(exit,s,me);
        }
        if(a.Op==Op.Walk && a.Point is Point p)
        {
            float step=p.Distance(s.Pos);
            if(!float.IsFinite(step) || step>13.5f || !Pilot.Inside(s.Map,p) || danger || s.Ui.Pane!=Pane.None || s.Hp<60)
            { Release(); return "invalid-step"; }
            if(Passage.Unsafe(s,p)) { Release(); return "threat-changed"; }
            return Motion.Request(p,s,me,a.JumpExit);
        }
        if(!onlyWalk && a.Op==Op.Stomp && a.Spell==20549 && s.CanStomp && s.Time>=nextCast &&
            obs.Spell(a.Spell) is { } stomp)
        {
            nextCast=s.Time+.45;
            return SpellManager.Cast(stomp,me)?"stomp":"cast-rejected";
        }
        if(onlyWalk || s.Moving && !(danger && a.Op==Op.Heal && s.Vitals?.Skills.Any(k=>k.Base==774 && k.Rank==a.Spell)==true)) return "held";
        if(s.Bag?.BindPrompt==true && a.Op!=Op.ConfirmHome) return "held";
        if(a.Op is Op.OpenKitchen or Op.Cook or Op.CloseKitchen or Op.EatBuff)
        {
            if(!s.Calm || s.Ui.Pane!=Pane.None || s.Time<nextUse || s.Vitals?.Gcd!=false || !obs.Kitchen.Execute(a,s,me))
                return "kitchen-held";
            obs.Refresh(s.Time);
            nextUse=s.Time+.45;
            return a.Op.ToString();
        }
        if(a.Op==Op.InspectBook && !danger && a.Book!=null && s.Time>=nextUse && s.Vitals?.Gcd==false)
        {
            if(!obs.Services.Recipes.Inspect(s,a.Book)) return "book-held";
            nextUse=s.Time+1.5;
            obs.Refresh(s.Time);
            return "InspectBook";
        }
        if(a.Op==Op.StudyRecipe && a.Book!=null && !danger && s.Time>=nextUse && s.Vitals?.Gcd==false)
        {
            if(!obs.Services.Recipes.Learn(me,s,a.Book)) return "recipe-changed";
            nextUse=s.Time+1.5;
            obs.Refresh(s.Time);
            return "StudyRecipe";
        }
        if(a.Op==Op.EquipBag && s.Calm && s.Ui.Pane==Pane.None && a.Pouch!=null && s.Time>=nextUse)
        {
            if(!StarterBag.Equip(me,s,a.Pouch)) return "bag-changed";
            obs.Refresh(s.Time);
            nextUse=s.Time+.65;
            return "EquipBag";
        }
        if(a.Op is Op.BuyBag or Op.StockWater or Op.BuyRecipe or Op.VisitVendor or Op.VisitTrainer or Op.VisitInn or Op.ConfirmHome or Op.ChooseService or Op.Sell or Op.Learn or Op.LeaveService)
            return danger || s.Time<nextUse?"held":obs.Services.Execute(a,s,me,obs);
        var skill=s.Vitals?.Skills.FirstOrDefault(k=>k.Rank==a.Spell);
        if(a.Op==Op.Heal && skill!=null && s.Time>=nextCast && s.Vitals?.Gcd==false &&
            (skill.Base is 5185 or 774 or 8936 && s.Hp<85 || skill.Base is 467 or 1126 && !danger && s.Ui.Pane==Pane.None &&
                (skill.Base==467 ? !s.Vitals.Thorns : !s.Vitals.Mark)) &&
            obs.Spell(a.Spell) is { } restoration)
        {
            nextCast=s.Time+.6;
            return SpellManager.Cast(restoration,me)?(skill.Base is 467 or 1126?"buff":"heal"):"cast-rejected";
        }
        if(!danger && s.Time>=nextUse)
        {
            if(a.Op is Op.Equip or Op.Drink or Op.Eat or Op.Hearth) return UseSupplies(a,s,obs,me);
            if(a.Op==Op.Gather && s.Ui.Pane==Pane.None && s.Slots>0 && a.Id!=0 &&
                s.Resources?.FirstOrDefault(r=>r.Id==a.Id && r.Reach) is { } site &&
                !Passage.Unsafe(s,site.Pos) && !s.Units.Any(u=>u.Hostile && !u.Dead &&
                    Math.Min(u.Pos.Flat(site.Pos),s.Ahead(u).Flat(site.Pos))<Passage.Buffer(u)) &&
                (s.Wants(a.Quest,site.Entry,true) || a.Quest==0 && site.Cache && Observation.Cache(site.Entry) &&
                    !s.Guarding && !s.Returning && s.Hp>=85) &&
                ObjectManager.GetObjectByGuid<WoWGameObject>(a.Id) is
                {IsValid:true,IsChest:true,InUse:false,WithinInteractRange:true} obj && obj.Entry==site.Entry)
            {
                ownLoot=obj.Guid;
                npc=0;
                obj.Interact();
                obs.Refresh(s.Time);
                nextUse=s.Time+.45;
                return "gather";
            }
            if(a.Op==Op.Interact && s.Ui.Pane==Pane.None && Provider(s,a.Id) is { } source)
            {
                npc=a.Id;
                ownLoot=0;
                source.Interact();
                obs.Refresh(s.Time);
                nextUse=s.Time+.2;
                return "provider";
            }
        }
        if(a.Op==Op.Heal) return "held";
        var u=a.Id==0 || a.Op is not (Op.Interact or Op.Cast or Op.Melee or Op.Focus)?null:ObjectManager.GetObjectByGuid<WoWUnit>(a.Id);
        if(u!=null && !Observation.Creature(u)) return "excluded";
        if(a.Op==Op.Focus && u!=null && Observation.Attacking(u,me) && s.Ui.Pane==Pane.None)
        {
            if(me.CurrentTargetGuid!=u.Guid) u.Target();
            else if(!me.IsSafelyFacing(u)) u.Face();
            return "focus";
        }
        if(a.Op is Op.Cast or Op.Melee && u!=null && !u.Dead && u.Attackable && !u.IsFriendly)
        {
            bool allowed=Observation.Attacking(u,me) ||
                (!danger && !s.Guarding && !s.Returning && s.Wants(a.Quest,(int)u.Entry) && !u.Combat && !u.TaggedByOther &&
                 !u.Elite && s.Units.Any(x=>x.Id==a.Id && s.CanEngage(x) &&
                    a.Forecast?.Fits(s,x)==true));
            if(!allowed || s.Time<nextCast || s.Ui.Pane!=Pane.None) return "held";
            if(a.Op==Op.Cast && skill?.InRange(u.Distance,!danger)!=true) return "out-of-range";
            if(a.Op==Op.Cast && !u.InLineOfSpellSight) return "no_los";
            if(a.Op==Op.Melee && !u.IsWithinMeleeRange) return "range";
            nextCast=s.Time+.1;
            // Control the second attacker without changing the primary target.
            if(a.Op==Op.Cast && skill?.Base==339 && danger && Observation.Attacking(u,me))
            {
                if(u.Rooted || u.Stunned || u.IsWithinMeleeRange ||
                    s.Vitals?.Gcd!=false || obs.Spell(a.Spell) is not { } roots) return "held";
                if(!me.IsSafelyFacing(u)) {u.Face();return "face";}
                return SpellManager.Cast(roots,u)?"cast":"cast-rejected";
            }
            if(me.CurrentTargetGuid!=u.Guid) { u.Target(); return "target"; }
            if(!me.IsSafelyFacing(u)) { u.Face(); return "face"; }
            if(!danger && a.Forecast?.Exit is {Length:3} path && !Movement.CanWithdraw(s.Pos,path[0],me))
                return "exit-blocked";
            if(a.Op==Op.Cast && skill?.Base is 5176 or 8921 &&
                s.Vitals?.Gcd==false && obs.Spell(a.Spell) is { } offense)
                return SpellManager.Cast(offense,u)?"cast":"cast-rejected";
            if(a.Op==Op.Melee && u.IsWithinMeleeRange && me.CurrentTargetGuid==u.Guid)
            {
                Lua.DoString("StartAttack()");
                nextCast=s.Time+1.2;
                return "melee";
            }
            return "range";
        }
        if(danger || s.Time<nextUse) return "held";
        var ui=s.Ui;
        if(a.Op==Op.Interact && (u==null || !u.WithinInteractRange || ui.Pane!=Pane.None)) return "out-of-range";
        if(a.Op==Op.Interact && u!=null)
        {
            if(!u.Dead || !u.CanLoot || !u.KilledByMe) return "excluded";
            ownLoot=a.Id;
            npc=0;
            u.Interact();
            obs.Refresh(s.Time);
            nextUse=s.Time+.2;
            return "interact";
        }
        if(a.Op==Op.TakeLoot && ownLoot!=0 && ownLoot==a.Id && ui.Pane==Pane.Loot && ui.LootId==ownLoot)
        {
            LootFrame.Instance.LootAll();
            obs.Refresh(s.Time);
            nextUse=s.Time+.5;
            return "loot";
        }
        if(npc==0 || Provider(s,npc)==null) return "no-dialog";
        int dialog=a.Quest;
        bool turn=s.CanTurnIn(dialog);
        if(a.Op!=Op.Close && !turn && !s.CanAccept(dialog)) return "changed";
        var q=QuestFrame.Instance;
        var g=GossipFrame.Instance;
        nextUse=s.Time+.28;
        obs.Refresh(s.Time);
        switch(a.Op)
        {
            case Op.SelectOffer when !turn && obs.SelectQuest(dialog,false): return "offer";
            case Op.SelectTurnIn when turn && obs.SelectQuest(dialog,true): return "turn-in";
            case Op.Accept when !turn && ui.Quest==dialog && ui.Pane==Pane.Offer && s.Status(dialog)==Stage.Absent:
                q.AcceptQuest(); return "accept";
            case Op.Continue when turn && ui.Quest==dialog && ui.Pane==Pane.Progress:
                if(Lua.GetReturnVal<int>("return QuestFrameCompleteButton:IsEnabled() and 1 or 0",0)!=1) return "incomplete";
                q.ClickContinue(); return "continue";
            case Op.Claim when turn && ui.Quest==dialog && ui.Pane==Pane.Reward && q.CurrentShownQuestId==dialog:
                var options=Observation.Rewards();
                if(options.Length!=ui.Rewards || (options.Length!=0 &&
                    !options.Any(c=>c.Index==a.Reward && c.Item==a.Item && c.Usable))) return "choice-changed";
                Lua.DoString(options.Length==0?"GetQuestReward()":"GetQuestReward("+a.Reward+")");
                obs.Refresh(s.Time,true); return "claim";
            case Op.Close when ui.Pane==Pane.Gossip && !ui.Greeting: g.Close(); return "close";
            case Op.Close when ui.Quest==dialog || ui.Greeting: q.Close(); return "close";
            default: return "no-match";
        }
    }
}
