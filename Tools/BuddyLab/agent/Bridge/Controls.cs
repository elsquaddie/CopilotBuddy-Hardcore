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
    public readonly Movement Motion;
    private readonly bool field;
    private readonly RunShutdown run;
    private readonly Func<bool>? cancelled;
    public Controls(bool field=false,RunShutdown? shutdown=null,Func<bool>? cancelled=null)
    {
        this.field=field;
        this.cancelled=cancelled;
        run=shutdown??new();
        Motion=new(field,run,cancelled);
    }
    private string? Veto()=>run.CanSend(cancelled)?null:run.Denial;
    private bool Denied=>Veto()!=null;
    private void Authorize()=>EffectVeto.Require(run,cancelled);
    private readonly CastHeading heading=new();
    private double nextCast, nextUse;
    private ulong ownLoot, npc;
    private bool ownBody;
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
                if(Denied) return run.Denial;
                if(!Equipment.PutOn(me,w,Authorize)) return "gear-changed";
                break;
            case Op.Drink when a.Item>0 && a.Item==bag.Drink && !bag.Drinking && s.Mana<80:
                var water=Styx.Logic.Inventory.Consumable.GetBestDrink(false);
                if(water?.Entry!=a.Item) return "drink-changed";
                if(Denied) return run.Denial;
                water.UseContainerItem();
                break;
            case Op.Eat when a.Item>0 && a.Item==bag.Food && !bag.Eating && s.Hp<88:
                var food=Meals.Best(me.Level);
                if(food?.Entry!=a.Item) return "food-changed";
                if(Denied) return run.Denial;
                food.UseContainerItem();
                break;
            case Op.Hearth when bag.CanHearth && a.Item==6948 && !HearthState.Moving(s) && !s.Casting &&
                (s.Time>=ReturningUntil || HearthState.Interrupted(s,s.Time-(ReturningUntil-16))) &&
                !s.Units.Any(u=>u.Hostile && !u.Dead && Math.Min(u.Pos.Flat(s.Pos),s.Ahead(u).Flat(s.Pos))<Passage.Buffer(u)+(a.Point==null?0:6)):
                if(Denied) return run.Denial;
                ReturningUntil=s.Time+16;
                Lua.DoString("UseItemByName(6948)");
                break;
            default:return "supplies-changed";
        }
        nextUse=s.Time+.65;
        obs.Refresh(s.Time,a.Op==Op.Equip);
        return a.Op.ToString();
    }
    public void Release(){heading.Clear();Motion.Release();}
    public void CancelField()
    {
        heading.Clear();
        try {Motion.CancelField();}
        finally {run.Release(OwnedInput.Attack,()=>Lua.DoString("StopAttack()"));}
    }

    public string Execute(ActionPlan a,Snapshot s,LocalPlayer me,Observation obs,bool onlyWalk,double plannedAt)
    {
        run.BeginCommand(plannedAt,a.TelemetryDefense);
        try {return ExecuteCurrent(a,s,me,obs,onlyWalk);}
        catch(EffectVeto veto){return veto.Message;}
    }
    private string ExecuteCurrent(ActionPlan a,Snapshot s,LocalPlayer me,Observation obs,bool onlyWalk)
    {
        if(Denied) return run.Denial;
        if(a.Op==Op.Halt)
        {
            bool owned=run.Owns(OwnedInput.Click|OwnedInput.Forward);
            Motion.CancelField();
            return owned?"halt":"held";
        }
        if(s.Blocked) { Release(); return "held"; }
        if(a.Op==Op.Wait && !onlyWalk && heading.Turn(s) is >0 and var id &&
            me.IsCasting && me.CastingSpellId==s.Vitals?.CastingId && !me.IsMoving &&
            ObjectManager.GetObjectByGuid<WoWUnit>(id) is {IsValid:true,Dead:false,Attackable:true,IsFriendly:false} aim &&
            Observation.Creature(aim))
        {
            if(Denied) return run.Denial;
            aim.Face();
            return "cast-face";
        }
        if(a.Op==Op.Wait && !onlyWalk && s.Calm && s.Ui.Pane==Pane.None && !s.Casting &&
            obs.Services.Recipes.CloseInspected(s.Time,Authorize)) return "book-closed";
        if(a.Op is Op.Wait or Op.Stop or Op.Done) return "idle";
        if(!s.Casting || a.Op==Op.CancelCast) heading.Clear();
        bool danger=s.Combat || s.Units.Any(u=>u.Attacker);
        if(field && a.Op is Op.OpenFlight or Op.TakeFlight or Op.CloseFlight)
        {
            var answer=obs.Transport.Flights.Execute(a,s,me,Authorize);
            obs.Refresh(s.Time);
            return answer;
        }
        if(field && a.Op is Op.Mount or Op.TravelForm or Op.Dismount)
        {
            if(a.Op==Op.Dismount) Motion.CancelField();
            if(Denied) return run.Denial;
            string result=obs.Transport.Execute(a,s,me,Authorize);
            obs.Refresh(s.Time);
            return result;
        }
        if(a.Op==Op.CancelCast && !onlyWalk && FieldSafety.CanCancel(s,a.Spell) &&
           me.IsCasting && me.CastingSpellId==a.Spell)
        { if(Denied) return run.Denial;Lua.DoString("SpellStopCasting()");return "cancel"; }
        if(s.Casting || s.Dead || s.Hp<1 || !Pilot.Supported(s.Map,s.Zone)) return "changed";
        if(a.Op==Op.CloseRange && field && !onlyWalk && a.Point is Point closer)
        {
            if(!FieldSafety.Allowed(s,a)) {Release();return "range-changed";}
            return Motion.Request(closer,s,me);
        }
        if(a.Op is Op.Escape or Op.Kite && !onlyWalk && danger && a.Point is Point exit)
        {
            float d=exit.Distance(s.Pos);
            if(!float.IsFinite(d) || d is <1 or >13.5f || !FieldSafety.CombatPane(s,a) || !Pilot.Inside(s.Map,exit) || !FieldSafety.EscapeStep(s,a,exit) ||
                a.Op==Op.Kite && (s.Hp<60 || !s.Units.Any(u=>u.Attacker && !u.Dead && u.Id==a.Id)))
            {Release();return "exit-changed";}
            return Motion.Request(exit,s,me);
        }
        if(a.Op==Op.Walk && a.Point is Point p)
        {
            float step=p.Distance(s.Pos);
            if(!float.IsFinite(step) || step>13.5f || !Pilot.Inside(s.Map,p) || danger || s.Ui.Pane!=Pane.None || s.Hp<60)
            { Release(); return "invalid-step"; }
            if(!FieldSafety.ClearWalk(s,a,p)) { Release(); return "threat-changed"; }
            return Motion.Request(p,s,me,a.JumpExit,a.WaterLevel);
        }
        if(!onlyWalk && a.Op==Op.Stomp && a.Spell==20549 && s.CanStomp && s.Time>=nextCast &&
            obs.Spell(a.Spell) is { } stomp)
        {
            if(Denied) return run.Denial;
            nextCast=s.Time+.45;
            return SpellManager.Cast(stomp,me)?"stomp":"cast-rejected";
        }
        if(field && !onlyWalk && a.Op is Op.Potion or Op.Bandage or Op.MakeBandage or Op.OpenAid or Op.CloseAid)
        {
            var result=obs.Medicine.Execute(s,a,Authorize);
            obs.Refresh(s.Time);
            return result;
        }
        if(onlyWalk || s.Moving && !(danger && a.Op==Op.Heal && s.Vitals?.Skills.Any(k=>k.Base==774 && k.Rank==a.Spell)==true)) return "held";
        if(s.Bag?.BindPrompt==true && a.Op!=Op.ConfirmHome) return "held";
        if(field && !danger && a.Op is Op.VisitMaster or Op.StudySkill or Op.LeaveMaster)
        {
            var result=obs.Weapons.Execute(a,s,me,Authorize);
            obs.Refresh(s.Time);
            return result;
        }
        if(a.Op is Op.OpenKitchen or Op.Cook or Op.CloseKitchen or Op.EatBuff or Op.LightCampfire)
        {
            if(!s.Calm || s.Ui.Pane!=Pane.None || s.Time<nextUse || s.Vitals?.Gcd!=false || !obs.Kitchen.Execute(a,s,me,Authorize))
                return "kitchen-held";
            obs.Refresh(s.Time);
            nextUse=s.Time+.45;
            return a.Op.ToString();
        }
        if(a.Op==Op.InspectBook && !danger && a.Book!=null && s.Time>=nextUse && s.Vitals?.Gcd==false)
        {
            if(!obs.Services.Recipes.Inspect(s,a.Book,Authorize)) return "book-held";
            nextUse=s.Time+1.5;
            obs.Refresh(s.Time);
            return "InspectBook";
        }
        if(a.Op==Op.StudyRecipe && a.Book!=null && !danger && s.Time>=nextUse && s.Vitals?.Gcd==false)
        {
            if(!obs.Services.Recipes.Learn(me,s,a.Book,Authorize)) return "recipe-changed";
            nextUse=s.Time+1.5;
            obs.Refresh(s.Time);
            return "StudyRecipe";
        }
        if(a.Op==Op.EquipBag && s.Calm && s.Ui.Pane==Pane.None && a.Pouch!=null && s.Time>=nextUse)
        {
            if(!StarterBag.Equip(me,s,a.Pouch,Authorize)) return "bag-changed";
            obs.Refresh(s.Time);
            nextUse=s.Time+.65;
            return "EquipBag";
        }
        if(a.Op is Op.BuyBag or Op.StockWater or Op.StockReagent or Op.BuyRecipe or Op.VisitVendor or Op.VisitTrainer or Op.VisitInn or Op.ConfirmHome or Op.ChooseService or Op.Sell or Op.Learn or Op.LeaveService)
            return danger || s.Time<nextUse?"held":obs.Services.Execute(a,s,me,obs,Authorize);
        var skill=s.Vitals?.Skills.FirstOrDefault(k=>k.Rank==a.Spell);
        if(a.Op==Op.Heal && skill!=null && s.Time>=nextCast && s.Vitals?.Gcd==false &&
            (FieldSafety.SelfHeal(s,skill.Base) || skill.Base is 467 or 1126 && !danger && s.Ui.Pane==Pane.None &&
                (skill.Base==467 ? !s.Vitals.Thorns : !s.Vitals.Mark)) &&
            obs.Spell(a.Spell) is { } restoration)
        {
            if(Denied) return run.Denial;
            nextCast=s.Time+.6;
            return SpellManager.Cast(restoration,me)?(skill.Base is 467 or 1126?"buff":"heal"):"cast-rejected";
        }
        if(!danger && s.Time>=nextUse)
        {
            if(field && a.Op is Op.Fish or Op.Reel && FieldSafety.Allowed(s,a) && Observation.Rod(me))
            {
                if(a.Op==Op.Fish)
                {
                    if(Denied) return run.Denial;
                    nextUse=s.Time+1;
                    Lua.DoString($"local name=GetSpellInfo({a.Spell}) if name then CastSpellByName(name) end");
                    return "fish";
                }
                if(ObjectManager.GetObjectByGuid<WoWGameObject>(a.Id) is {IsValid:true,CanFish:true,Distance:<35} bobber &&
                    bobber.CreatedByGuid==me.Guid && bobber.SubObj is WoWFishingBobber {IsBobbing:true})
                {
                    if(Denied) return run.Denial;
                    ownBody=false;
                    ownLoot=bobber.Guid;
                    bobber.Interact();
                    obs.Refresh(s.Time);
                    nextUse=s.Time+.45;
                    return "reel";
                }
                return "held";
            }
            if(field && a.Op==Op.UseQuestItem && FieldSafety.Allowed(s,a) &&
                ObjectManager.GetObjectByGuid<WoWUnit>(a.Id) is {IsValid:true,Dead:false,IsHostile:false,InLineOfSpellSight:true} recipient &&
                Pilot.ItemUses.Any(t=>t.Quest==a.Quest && t.Target==recipient.Entry && recipient.Distance<=t.Range) &&
                me.BagItems.FirstOrDefault(i=>i.IsValid && i.Entry==a.Item) is { } item)
            {
                if(Denied) return run.Denial;
                item.UseContainerItem();
                nextUse=s.Time+1.5;
                return "quest-item";
            }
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
                if(Denied) return run.Denial;
                ownBody=false;
                ownLoot=obj.Guid;
                npc=0;
                obj.Interact();
                obs.Refresh(s.Time);
                nextUse=s.Time+.45;
                return "gather";
            }
            if(a.Op==Op.Interact && s.Ui.Pane==Pane.None && Provider(s,a.Id) is { } source)
            {
                if(Denied) return run.Denial;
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
        if(u!=null && a.Op is Op.Cast or Op.Melee or Op.Focus &&
            (!u.IsValid || u.Guid!=a.Id || !s.Units.Any(x=>x.Id==a.Id && x.Entry==u.Entry && x.Level==u.Level && !x.Dead)))
            return "target-changed";
        if(a.Op==Op.Focus && u!=null && Observation.Attacking(u,me) && FieldSafety.CombatPane(s,a))
        {
            if(me.CurrentTargetGuid!=u.Guid) {if(Denied) return run.Denial;u.Target();}
            else if(!me.IsSafelyFacing(u)) {if(Denied) return run.Denial;u.Face();}
            return "focus";
        }
        if(a.Op is Op.Cast or Op.Melee && u!=null && !u.Dead && u.Attackable && !u.IsFriendly)
        {
            bool attacking=Observation.Attacking(u,me);
            if(a.Forecast!=null && (attacking || danger || me.Combat)) return "threat-changed";
            bool allowed=attacking ||
                (!danger && s.Ui.Pane==Pane.None && !s.Guarding && !s.Returning && !u.Combat && !u.TaggedByOther && !u.Elite &&
                 FieldSafety.Opening(s,a));
            if(!allowed || s.Time<nextCast || !FieldSafety.CombatPane(s,a)) return "held";
            if(a.Op==Op.Cast && skill?.InRange(u.Distance,!danger && a.GuardedSource==0)!=true) return "out-of-range";
            if(a.Op==Op.Cast && !u.InLineOfSpellSight) return "no_los";
            if(a.Op==Op.Melee && !u.IsWithinMeleeRange) return "range";
            nextCast=s.Time+.1;
            // Control the second attacker without changing the primary target.
            if(a.Op==Op.Cast && skill?.Base==339 && danger && Observation.Attacking(u,me))
            {
                if(u.HasAura(skill.Rank) || u.Stunned || !FieldSafety.Allowed(s,a) ||
                    s.Vitals?.Gcd!=false || obs.Spell(a.Spell) is not { } roots) return "held";
                if(!CastHeading.Aligned(s,Observation.At(u.Location)) || !me.IsSafelyFacing(u))
                {if(Denied) return run.Denial;u.Face();return "face";}
                if(Denied) return run.Denial;
                if(!SpellManager.Cast(roots,u)) return "cast-rejected";
                heading.Start(s,a,true);
                return "cast";
            }
            if(me.CurrentTargetGuid!=u.Guid) { if(Denied) return run.Denial;u.Target(); return "target"; }
            if(!me.IsSafelyFacing(u) || a.Op==Op.Cast && !CastHeading.Aligned(s,Observation.At(u.Location)))
            {if(Denied) return run.Denial;u.Face();return "face";}
            if(!danger && a.Forecast?.Exit is {Length:3} path && !Movement.CanWithdraw(s.Pos,path[0],me))
                return "exit-blocked";
            if(a.Op==Op.Cast && skill?.Base is 5176 or 8921 &&
                s.Vitals?.Gcd==false && obs.Spell(a.Spell) is { } offense)
            {
                if(a.Forecast!=null && (me.Combat || u.Combat || u.TaggedByOther || Observation.Attacking(u,me))) return "threat-changed";
                if(Denied) return run.Denial;
                if(!SpellManager.Cast(offense,u)) return "cast-rejected";
                heading.Start(s,a,false);
                return "cast";
            }
            if(a.Op==Op.Melee && u.IsWithinMeleeRange && me.CurrentTargetGuid==u.Guid)
            {
                if(!run.BeginInput(OwnedInput.Attack,cancelled)) return run.Denial;
                Lua.DoString("StartAttack()");
                nextCast=s.Time+1.2;
                return "melee";
            }
            return "range";
        }
        if(danger || s.Time<nextUse) return "held";
        var ui=s.Ui;
        if(field && a.Op is Op.MergeWater or Op.MakeRoom)
        {
            if(a.Id!=0 && (a.Id!=ownLoot || LootFrame.Instance.LootingObjectGuid!=ownLoot)) return "bag-changed";
            if(Denied) return run.Denial;
            bool done=obs.Services.Pack(me,s,a,Authorize);
            obs.Refresh(s.Time);
            nextUse=s.Time+.35;
            return done?a.Op.ToString():"bag-changed";
        }
        if(a.Op==Op.Interact && (u==null || !u.WithinInteractRange || ui.Pane!=Pane.None)) return "out-of-range";
        if(a.Op==Op.Interact && u!=null)
        {
            if(!u.Dead || !u.CanLoot || !u.KilledByMe || !s.Units.Any(body=>body.Id==a.Id && s.CanLoot(body))) return "excluded";
            if(Denied) return run.Denial;
            ownBody=true;
            ownLoot=a.Id;
            npc=0;
            u.Interact();
            obs.Refresh(s.Time);
            nextUse=s.Time+.2;
            return "interact";
        }
        if(a.Op is Op.TakeLoot or Op.LeaveLoot && ownLoot!=0 && ownLoot==a.Id && ui.Pane==Pane.Loot &&
            ui.LootId==ownLoot && LootFrame.Instance.LootingObjectGuid==ownLoot)
        {
            if(a.Op==Op.TakeLoot && ownBody &&
                (ObjectManager.GetObjectByGuid<WoWUnit>(a.Id) is not
                    {IsValid:true,Dead:true,CanLoot:true,KilledByMe:true,WithinInteractRange:true} ||
                 !s.Units.Any(body=>body.Id==a.Id && body.Dead && body.OwnLoot && body.Reach)))
                return "loot-changed";
            if(Denied) return run.Denial;
            if(a.Op==Op.LeaveLoot) Lua.DoString("CloseLoot()");
            else if(a.Item>0)
                Lua.DoString($"""
                    for i=1,GetNumLootItems() do
                        if tonumber(string.match(GetLootSlotLink(i) or '','item:(%d+)'))=={a.Item} then LootSlot(i) break end
                    end
                    """);
            else LootFrame.Instance.LootAll();
            obs.Refresh(s.Time);
            nextUse=s.Time+.5;
            return a.Op==Op.LeaveLoot?nameof(Op.LeaveLoot):"loot";
        }
        if(npc==0 || Provider(s,npc)==null) return "no-dialog";
        int dialog=a.Quest;
        bool turn=s.CanTurnIn(dialog);
        if(a.Op!=Op.Close && !turn && !s.CanAccept(dialog)) return "changed";
        var q=QuestFrame.Instance;
        var g=GossipFrame.Instance;
        if(Denied) return run.Denial;
        nextUse=s.Time+.28;
        obs.Refresh(s.Time);
        switch(a.Op)
        {
            case Op.SelectOffer when !turn && obs.SelectQuest(dialog,false,Authorize): return "offer";
            case Op.SelectTurnIn when turn && obs.SelectQuest(dialog,true,Authorize): return "turn-in";
            case Op.Accept when !turn && ui.Quest==dialog && ui.Pane==Pane.Offer && s.Status(dialog)==Stage.Absent:
                q.AcceptQuest(); return "accept";
            case Op.Continue when turn && ui.Quest==dialog && ui.Pane==Pane.Progress:
                if(Lua.GetReturnVal<int>("return QuestFrameCompleteButton:IsEnabled() and 1 or 0",0)!=1) return "incomplete";
                if(Denied) return run.Denial;
                q.ClickContinue(); return "continue";
            case Op.Claim when turn && ui.Quest==dialog && ui.Pane==Pane.Reward && q.CurrentShownQuestId==dialog:
                var options=Observation.Rewards();
                if(options.Length!=ui.Rewards || (options.Length!=0 &&
                    !RewardSelection.Stable(ui,ui with {Choices=options},a))) return "choice-changed";
                if(Denied) return run.Denial;
                Lua.DoString(options.Length==0?"GetQuestReward()":"GetQuestReward("+a.Reward+")");
                obs.Refresh(s.Time,true); return "claim";
            case Op.Close when ui.Pane==Pane.Gossip && !ui.Greeting: g.Close(); return "close";
            case Op.Close when ui.Quest==dialog || ui.Greeting: q.Close(); return "close";
            default: return "no-match";
        }
    }
}
