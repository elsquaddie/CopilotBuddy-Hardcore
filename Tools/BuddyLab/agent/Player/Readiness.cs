// One meal controller for the field and the village. A dispatched use is not an aura.
internal sealed class Readiness
{
    private double waitUntil,retryAt;
    private int pending,before;
    private bool lookingForShelter;
    private readonly List<(Point pos,double time)> trail=[];
    private int map=-1;

    public void Observe(Snapshot s)
    {
        if(s.Map!=map || trail.Count>0 && s.Pos.Distance(trail[^1].pos)>180)
        {
            map=s.Map;
            trail.Clear();
        }
        trail.RemoveAll(p=>s.Time-p.time>70);
        if(s.Calm && s.Ui.Pane==Pane.None)
        {
            lookingForShelter=false;
            if(trail.Count==0 || s.Pos.Flat(trail[^1].pos)>4) trail.Add((s.Pos,s.Time));
            else trail[^1]=(trail[^1].pos,s.Time);
            if(trail.Count>35) trail.RemoveAt(0);
        }
        if(s.Camp?.Kitchen is {Fed:true}) {pending=0;retryAt=0;}
        if(pending!=0 && s.Time>=waitUntil)
        {
            // A consumed portion without a confirmed aura must not drain the whole stack.
            retryAt=s.Time+90;
            pending=0;
        }
    }

    public void Sent(Snapshot s,Receipt r)
    {
        if(r.Command.Op!=Op.EatBuff || !r.Issued) return;
        pending=r.Command.Item;
        waitUntil=r.At+17;
    }

    public ActionPlan? Meal(Snapshot s)
    {
        if(s.Guarding || s.Returning || s.Ui.Pane!=Pane.None || s.Camp?.Kitchen?.Open==true) return null;
        if(pending!=0 && s.Calm)
        {
            bool taken=s.Camp?.Kitchen is { } k && (k.Food!=pending || k.Count<before);
            return new(Op.Wait,taken?"порция израсходована, жду сытость":"проверяю расход порции и эффект");
        }
        if(!s.SpareMeal || !s.Calm || s.Time<retryAt || s.Bag==null) return null;
        if(s.Moving) return new(Op.Halt,"безопасное место, остановка ради сытости");
        if(s.Vitals?.Gcd!=false || s.Bag.Drinking || s.Bag.Eating) return new(Op.Wait,"жду возможности поесть");
        before=s.Camp!.Kitchen!.Count;
        return new(Op.EatBuff,"восстановить сытость, сохранить последнюю порцию",Item:s.Camp.Kitchen.Food);
    }

    public ActionPlan? Break(Snapshot s,Travel travel,bool urgent)
    {
        if(s.Calm || s.Hp<60 || s.Guarding || s.Returning || s.Camp?.Kitchen?.Open==true) return null;
        // The last calm point can be inches from the aggro boundary. Aim deeper
        // into the trail and use a different point if a patrol has since moved.
        var goals=trail.AsEnumerable().Reverse().Where(p=>p.pos.Flat(s.Pos) is >=7 and <=125 &&
                !s.Units.Any(u=>!u.Dead && u.Hostile && Math.Min(p.pos.Flat(u.Pos),p.pos.Flat(s.Ahead(u)))<Math.Max(51,Passage.Buffer(u)+17)))
            .Select(p=>new Goal(Job.Rest,0,p.pos,0,$"rest/{(int)p.pos.X}/{(int)p.pos.Y}",1))
            .Where(g=>travel.Allowed(g.Key,s.Time)).Take(4).ToArray();
        if(goals.Length!=0) return travel.Go(s,goals);
        if(!urgent && !lookingForShelter) return null;
        lookingForShelter=true;
        var options=Vendors.Shelter(s,s.Pos).Where(g=>s.Pos.Flat(g.Target)>8)
            .Select(g=>g with {Job=Job.Rest,Key="rest/"+g.Key});
        return travel.Go(s,options);
    }
}
