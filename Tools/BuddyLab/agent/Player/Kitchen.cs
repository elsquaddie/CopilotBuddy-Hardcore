// A craft is complete only when the number of portions grows. Wait for
// Well Fed independently of full health and interrupt immediately on attack.
internal sealed class Kitchen
{
    private bool checkedBook,ate,failed;
    private int crafted,product,previous;
    private double openUntil,expectUntil,buffUntil,settle;

    public void Sent(Snapshot s,Receipt r)
    {
        if(!r.Issued) return;
        switch(r.Command.Op)
        {
            case Op.OpenKitchen:openUntil=r.At+3;settle=r.At+.8;break;
            case Op.CloseKitchen:checkedBook=true;settle=r.At+.6;break;
            case Op.Cook:product=r.Command.Item;expectUntil=r.At+8;break;
            case Op.EatBuff:ate=true;buffUntil=r.At+16;break;
        }
    }
    public ActionPlan? Plan(Snapshot s,Travel travel,CampFrame town)
    {
        if(town.Kitchen is not { } k || !s.Calm || s.Guarding || s.Returning) return null;
        if(k.Open && !k.Owned && !checkedBook) return new(Op.Wait,"ручное окно кулинарии");
        if(s.Time<settle) return new(Op.Wait,"сверяю книгу кулинарии");
        if(ate)
        {
            if(k.Fed) return null;
            return s.Time<buffUntil?new(Op.Wait,"жду эффекта сытости"):new(Op.Stop,"сытость не подтверждена, еду не повторяю");
        }
        if(product!=0)
        {
            var added=k.Dishes.FirstOrDefault(d=>d.Item==product)?.Owned>previous;
            if(!added && s.Time<expectUntil) return new(Op.Wait,"проверяю приготовленную порцию");
            if(!added) failed=true;
            else crafted++;
            product=0;
        }
        if(!checkedBook && !k.Open && openUntil>0)
        {
            if(s.Time<openUntil) return new(Op.Wait,"жду открытия кулинарии");
            checkedBook=true;
        }
        if(!checkedBook && k.Open && k.Owned)
        {
            var dish=k.Dishes.Where(d=>d.Available>0 && (d.Bonus || d.Trains) && d.Materials.All(m=>
                m>0 && town.Ingredients?.Contains(m)==true && s.Work?.Any(w=>w.Item==m)==false) &&
                (s.Slots>=2 || d.Owned>0)).OrderByDescending(d=>d.Bonus).ThenByDescending(d=>d.Trains)
                .ThenBy(d=>d.Materials.Length).FirstOrDefault();
            if(!failed && dish!=null && crafted<5 && k.Fires.Any(p=>p.Distance(s.Pos)<=8))
            {
                previous=dish.Owned;
                return new(Op.Cook,dish.Bonus?"приготовить еду с бонусом":"повысить кулинарию",Item:dish.Item);
            }
            return new(Op.CloseKitchen,"закрыть свою книгу кулинарии");
        }
        if(!checkedBook && town.Ingredients is {Length:>0} && k.Fires.Length>0 &&
            (travel.Focus==null || travel.Focus.Job==Job.Cook))
        {
            var fire=k.Fires.FirstOrDefault(p=>Math.Abs(p.Z-s.Pos.Z)<5 && p.Distance(s.Pos)<=60);
            if(fire!=default)
            {
                if(fire.Distance(s.Pos)>7.5f)
                {
                    var edge=fire.Toward(s.Pos,5.5f);
                    if(travel.Allowed("cook",s.Time)) return travel.Go(s,[new(Job.Cook,0,edge,0,"cook",1.5f)]);
                }
                else
                {
                    if(s.Moving || s.Vitals?.Gcd==true) return new(Op.Halt,"остановка у огня");
                    travel.Complete();
                    return new(Op.OpenKitchen,"проверить рецепты и ингредиенты");
                }
            }
        }
        if(!k.Fed && k.Food!=0 && k.Count>1 && !k.Open && !s.Moving && s.Vitals?.Gcd==false && s.Bag is {Eating:false,Drinking:false})
            return new(Op.EatBuff,"поесть ради сытости",Item:k.Food);
        return null;
    }
}
