// Self-contained food stop for the local field profile. No trainer,
// binding, selling, outfit changes or opportunistic purchases.
internal sealed class FieldKitchen
{
    private readonly Readiness ready=new();
    private readonly Travel travel=new(false);
    private readonly HashSet<ulong> visited=[];
    private Kitchen kitchen=new();
    private Point? origin;
    private int map=-1;
    private ulong merchant;
    private long receipt=-1;
    private double settle,deadline;
    private bool choose,closing,failed,restocked;
    private Quote? quote,pending;
    private sealed record Quote(ActionPlan Order,Snapshot Before);

    private static ActionPlan Wait(string reason)=>new(Op.Wait,reason);
    private int dropped;
    private double declinedUntil;

    private void Receive(Snapshot s)
    {
        if(s.Last is not { } r || r.Seq<=receipt) return;
        receipt=r.Seq;
        if(!r.Issued)
        {
            if(r.Command.Op is Op.OpenKitchen or Op.CloseKitchen or Op.Cook or Op.EatBuff or Op.LightCampfire or
                Op.StockReagent or Op.StockWater or Op.VisitVendor or Op.ChooseService or Op.LeaveService)
            {
                // A declined command did not change the world. Re-read the
                // menu and only retry within a bounded interaction.
                declinedUntil=s.Time+.6;
                if(++dropped>=3) failed=true;
            }
            return;
        }
        if(r.Command.Op is not (Op.Wait or Op.Halt)) dropped=0;
        ready.Sent(s,r);
        kitchen.Sent(s,r);
        switch(r.Command.Op)
        {
            case Op.VisitVendor:
                merchant=r.Command.Id;
                visited.Add(merchant);
                deadline=r.At+4;
                settle=r.At+.4;
                break;
            case Op.ChooseService when r.Command.Id==merchant:
                choose=true;
                deadline=r.At+3;
                settle=r.At+.6;
                break;
            case Op.StockReagent or Op.StockWater when r.Command.Id==merchant:
                if(quote?.Order!=r.Command) {failed=true;break;}
                pending=quote;
                quote=null;
                deadline=r.At+4;
                break;
            case Op.LeaveService when r.Command.Id==merchant:
                closing=true;
                deadline=r.At+2;
                break;
        }
    }

    private ActionPlan? Verify(Snapshot s)
    {
        if(pending is not { } buy) return null;
        if(ServiceEvidence.Read(buy.Before,s,buy.Order)!=null)
        {
            restocked|=buy.Order.Op==Op.StockReagent;
            pending=null;
            settle=s.Time+.25;
            return Wait("покупка подтверждена по сумкам и деньгам");
        }
        if(s.Time<deadline) return Wait("сверяю покупку и сдачу");
        failed=true;
        pending=null;
        return Wait("нет подтверждения покупки, повтор запрещён");
    }

    private ActionPlan Leave(string reason)=>new(Op.LeaveService,reason,Id:merchant);

    private ActionPlan? Shop(Snapshot s,CampFrame town,KitchenState book)
    {
        if(Verify(s) is { } proof) return proof;
        if(s.Ui.Pane==Pane.None && (closing || s.Time>=deadline))
        {
            merchant=0;
            closing=choose=false;
            if(restocked) kitchen=new Kitchen();
            restocked=false;
            return Wait("торговля завершена");
        }
        if(closing) return s.Time<deadline?Wait("жду закрытия торговли"):new(Op.Stop,"торговое окно не закрылось");
        if(s.Time<settle || s.Ui.Pane==Pane.None) return Wait("жду ответа торговца");
        if(!town.Shops.Any(v=>v.Id==merchant && v.Vendor && v.Reach))
            return new(Op.Stop,"продавец вышел из зоны взаимодействия");
        if(s.Ui.Pane==Pane.Gossip && !s.Ui.Greeting)
            return !choose?new(Op.ChooseService,"открыть торговлю",Id:merchant):
                s.Time<deadline?Wait("жду ассортимент"):Leave("торговля недоступна");
        if(s.Ui.Pane!=Pane.Merchant) return new(Op.Stop,"неожиданное окно у торговца");
        if(failed) return Leave("покупка отложена после неподтверждённого действия");
        if(!town.Loaded || town.Reagents==null)
            return s.Time<deadline?Wait("проверяю наличие расходников"):Leave("нет списка товаров");

        if(KitchenOrder.Choose(s,merchant) is { } stock) return Order(s,stock);
        if(WaterPack.Choose(s) is { } drink)
            return Order(s,new(Op.StockWater,"пополнить питьё",Id:merchant,Item:drink.Item,Pack:drink));
        return Leave("проверены расходники и питьё");
    }

    private ActionPlan Order(Snapshot s,ActionPlan action)
    {
        quote=new(action,s);
        return action;
    }

    private ActionPlan? Plan(Snapshot s,CampFrame town,KitchenState book)
    {
        if(s.Time<declinedUntil) return Wait("сверяю состояние после отклонения команды");
        if(dropped>=3 && s.Ui.Pane!=Pane.None) return new(Op.Stop,"нет подтверждённого управления торговым окном");
        if(merchant!=0) return Shop(s,town,book);
        if(s.Ui.Pane!=Pane.None || book.Open && !book.Owned) return null;
        if(!kitchen.Working && !book.Open && ready.Meal(s) is { } meal) return meal;
        if(failed) return book.Open && book.Owned?
            new(Op.Stop,"нет подтверждённого управления окном кулинарии"):null;
        bool atCamp=town.Shops.Any(v=>v.Vendor && v.Pos.Distance(s.Pos)<=75);
        if((atCamp || kitchen.Working || book.Owned || FieldKitchenSafety.CanPrepare(s,book)) && town.Skills?.Contains(185)==true &&
            (kitchen.Working || book.Owned || town.Ingredients?.Any(i=>!FieldKitchenSafety.Staple(i))==true) &&
            kitchen.Plan(s,travel,town) is { } cook) return cook;
        if(book.Open) return Wait("жду закрытия книги кулинарии");
        bool shortage=kitchen.Reviewed && book.Dishes.Any(d=>FieldKitchenSafety.Missing(s,d)!=null);
        bool water=s.Bag!.Water is >=0 and <=WaterPack.Target-5;
        if(!atCamp || (!shortage && !water) || town.Coins<1 || s.Slots<1) return null;
        var vendor=town.Shops.Where(v=>v.Vendor && v.Pos.Distance(s.Pos)<=75 && !visited.Contains(v.Id))
            .OrderByDescending(v=>v.Inn).ThenBy(v=>v.Pos.Distance(s.Pos)).FirstOrDefault();
        if(vendor==null) return null;
        if(!vendor.Reach)
            return travel.Go(s,[new(Job.Vendor,0,vendor.Pos,vendor.Id,"supplies"+vendor.Id,3.5f)]);
        travel.Complete();
        return s.Moving?new(Op.Halt,"остановка у торговца"):new(Op.VisitVendor,"уточнить цены и наличие",Id:vendor.Id);
    }

    internal ActionPlan? Step(Snapshot s)
    {
        Receive(s);
        ready.Observe(s);
        if(!s.Calm || s.Guarding || s.Returning || s.Camp is not {Kitchen:{ } k} town ||
            s.Bag==null || s.Work==null) return null;
        if(merchant==0 && (map!=s.Map || origin==null || origin.Value.Distance(s.Pos)>150))
        {
            map=s.Map;
            origin=s.Pos;
            visited.Clear();
            travel.Complete();
            kitchen=new Kitchen();
            failed=false;
            dropped=0;
        }
        if(s.Bag.Eating || s.Bag.Drinking)
        {
            // Regeneration auras can persist for many seconds after full bars.
            // Only the expected meal buff justifies sitting beyond recovery.
            if(ready.AwaitingBuff) return Wait("жду подтверждения сытости");
            return s.Bag.Eating && s.Hp<95 || s.Bag.Drinking && s.Mana<95
                ? Wait("восстанавливаю силы") : null;
        }
        if(s.Casting || s.Vitals?.Gcd!=false)
            return merchant!=0 || k.Owned || ready.AwaitingBuff?Wait("жду окончания действия"):null;
        var a=Plan(s,town,k);
        if(a?.Op==Op.Stop && merchant==0)
        {
            travel.Complete();
            failed=true;
            return null;
        }
        return a;
    }
}
