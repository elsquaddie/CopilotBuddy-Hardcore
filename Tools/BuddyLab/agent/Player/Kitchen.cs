// Require an ingredient debit and product gain. Readiness handles eating.
internal sealed class Kitchen
{
    private bool checkedBook,failed;
    internal void FireDeclined()=>failed=true;
    internal bool Reviewed=>checkedBook || failed;
    internal bool Working=>product!=0 || fireUntil>0 || openUntil>0 && !checkedBook;
    private int crafted,product;
    private Snapshot? ingredients;
    private double openUntil,expectUntil,settle,fireUntil;

    public void Sent(Snapshot s,Receipt r)
    {
        if(!r.Issued) return;
        switch(r.Command.Op)
        {
            case Op.OpenKitchen:openUntil=r.At+3;settle=r.At+.8;break;
            case Op.CloseKitchen:checkedBook=true;settle=r.At+.6;break;
            case Op.Cook:product=r.Command.Item;expectUntil=r.At+ServiceEvidence.CraftSeconds;break;
            case Op.LightCampfire:fireUntil=r.At+12;break;
        }
    }
    public ActionPlan? Plan(Snapshot s,Travel travel,CampFrame town)
    {
        if(town.Kitchen is not { } k || !s.Calm || s.Guarding || s.Returning) return null;
        // An unowned book is neither our transaction nor a reason to stall
        // unrelated work. Never craft from it or ask the adapter to close it.
        if(k.Open && !k.Owned) return null;
        if(s.Time<settle) return new(Op.Wait,"сверяю книгу кулинарии");
        if(fireUntil>0)
        {
            bool warm=FieldKitchenSafety.Warm(s,k);
            if(!warm && s.Time<fireUntil) return new(Op.Wait,"жду появления костра");
            fireUntil=0;
            if(!warm) failed=true;
            if(!k.Open)
            {
                openUntil=0;
                if(!warm) checkedBook=true;
            }
        }
        if(product!=0)
        {
            bool added=ingredients!=null && TradeEvidence.Crafted(ingredients,s,product);
            if(!added && s.Time<expectUntil) return new(Op.Wait,"проверяю приготовленную порцию");
            if(!added) failed=true;
            else crafted++;
            product=0;
            ingredients=null;
        }
        if(!checkedBook && !k.Open && openUntil>0)
        {
            if(s.Time<openUntil) return new(Op.Wait,"жду открытия кулинарии");
            checkedBook=true;
        }
        if(!checkedBook && k.Open && k.Owned)
        {
            if(s.Casting || s.Vitals?.Gcd==true) return new(Op.Wait,"жду завершения действия у огня");
            if(s.Work!=null && (!FieldKitchenSafety.StopForCooking(s,k) || crafted==0 && !FieldKitchenSafety.Batch(s,k)))
                return new(Op.CloseKitchen,"отложить готовку до безопасной остановки с запасом продуктов");
            if(!failed && FieldKitchenSafety.CanLight(s,k))
                return new(Op.LightCampfire,"развести костёр для доступного рецепта");
            var dish=k.Dishes.Where(d=>d.Needs!=null ? FieldKitchenSafety.Cookable(s,d) :
                d.Available>0 && (d.Bonus || d.Trains) && d.Materials.All(m=>
                m>0 && town.Ingredients?.Contains(m)==true && s.Work?.Any(w=>w.Item==m)==false) &&
                (s.Slots>=2 || d.Owned>0)).OrderByDescending(d=>d.Bonus).ThenByDescending(d=>d.Trains)
                .ThenBy(d=>d.Materials.Length).FirstOrDefault();
            if(!failed && dish!=null && crafted<FieldKitchenSafety.Portions && FieldKitchenSafety.Warm(s,k))
            {
                ingredients=s;
                return new(Op.Cook,dish.Bonus?"приготовить еду с бонусом":"повысить кулинарию",Item:dish.Item);
            }
            return new(Op.CloseKitchen,"закрыть свою книгу кулинарии");
        }
        if(!checkedBook && !k.Open && town.Ingredients is {Length:>0} &&
            travel.Focus?.Job is null or Job.Cook)
        {
            if(s.Work!=null && travel.Focus==null && !FieldKitchenSafety.CanReview(s,k)) return null;
            if(FieldKitchenSafety.Warm(s,k) || FieldKitchenSafety.CanPrepare(s,k))
            {
                if(s.Moving || s.Vitals?.Gcd==true) return new(Op.Halt,"остановка для готовки");
                travel.Complete();
                return new(Op.OpenKitchen,"проверить рецепты и ингредиенты");
            }
            var fire=k.Fires.FirstOrDefault(p=>Math.Abs(p.Z-s.Pos.Z)<5 && p.Distance(s.Pos)<=60);
            if(fire!=default && travel.Allowed("cook",s.Time))
            {
                var edge=fire.Toward(s.Pos,5.5f);
                return travel.Go(s,[new(Job.Cook,0,edge,0,"cook",1.5f)]);
            }
        }
        return null;
    }
}
