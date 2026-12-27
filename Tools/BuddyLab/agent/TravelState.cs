internal sealed record FlightOption(int Node,Point Destination,int Price,double Seconds,int Fare);
internal sealed record FlightView(ulong Master,int Node,Point Position,bool Reach,bool Open,bool Flying,FlightOption[] Links,
    bool CurrentVerified=false)
{
    internal const int ServiceFloor=10000;

    // The open map is the authority on reachable destinations and fares.
    // Local.Nodes tracks contacts and can be empty even at a verified desk.
    internal string? Refusal(Snapshot s,FlightOption link,int reserve=ServiceFloor)
    {
        if(!Open || !CurrentVerified || Flying || Master==0 || Node<=0) return "station_unverified";
        if(link.Node<=0 || link.Node==Node || !Links.Contains(link) ||
            Links.Count(l=>l.Node==link.Node)!=1) return "node_unknown";
        if(link.Fare<=0 || link.Fare>link.Price) return "fare_invalid";
        if(link.Seconds is not (>0 and <double.PositiveInfinity) ||
            !float.IsFinite(link.Destination.X+link.Destination.Y+link.Destination.Z)) return "flight_unknown";
        if(s.Camp is not { } camp || reserve<0 || s.Local is {Reserve:<0}) return "balance_unknown";
        int available=Math.Min(camp.Coins,s.Local?.Coins??camp.Coins);
        if(available<link.Fare) return "fare_unaffordable";
        int protectedCoins=Math.Max(ServiceFloor,Math.Max(reserve,s.Local?.Reserve??0));
        return available-link.Fare<protectedCoins?"reserve":null;
    }

    internal bool Allowed(Snapshot s,ActionPlan a)
    {
        if(Flying || a.Id!=Master || Master==0) return false;
        if(a.Op==Op.CloseFlight) return Open;
        if(!Reach || Node<=0 || s.Moving || s.Casting || s.Ui.Pane!=Pane.None ||
            s.Travel is not {Active:false,Summoning:false,Grounded:true,Swimming:false} || !s.Calm || s.Hp<85 ||
            s.LocalLoot || s.Returning || s.Guarding || s.Parking || s.LinkRecovering ||
            s.Bag is {Eating:true} or {Drinking:true} or {BindPrompt:true}) return false;
        if(a.Op==Op.OpenFlight) return !Open && a.Node==Node;
        return a.Op==Op.TakeFlight &&
            Links.Any(l=>l.Node==a.Node && l.Fare==a.Item && Refusal(s,l)==null);
    }
}

// Ground transport as observed by the game. A successful request alone must
// never switch the movement model. Mount identifiers are spell IDs, not slots.
internal sealed record TravelState(bool Outdoors,bool Grounded,bool Mounted,bool Form,bool Summoning,
    int MountSpell,int Bonus,int CastMs,int FormSpell,int FormCost,bool Swimming=false,int CatSpeed=0,int ActiveForm=0,FlightView? Taxi=null)
{
    internal bool Active=>Mounted || Form;
    internal static bool Danger(Snapshot s)=>s.Combat || s.Units.Any(u=>!u.Dead && u.Attacker);
    internal int ShiftBonus=>FormSpell switch
    {
        1066 when Swimming=>50,
        783 when !Swimming && Outdoors=>40,
        768 when !Swimming && CatSpeed is 15 or 30=>CatSpeed,
        _=>0
    };
    internal bool Safe(Snapshot s)=>(Swimming || Grounded && (Outdoors || FormSpell==768)) && !Active && !Summoning &&
        !s.Casting && !s.Blocked && !s.Dead && s.Form==0 && s.Ui.Pane==Pane.None &&
        s.Hp>=80 && s.Vitals is {Rooted:false,Stunned:false,Silenced:false,Gcd:false} &&
        s.Bag?.Drinking!=true && s.Bag?.Eating!=true && !Danger(s) &&
        !s.Units.Any(u=>u.Hostile && !u.Dead &&
            Math.Min(u.Pos.Flat(s.Pos),s.Ahead(u).Flat(s.Pos))<Passage.Buffer(u)+12);

    internal bool CanShift(Snapshot s)
    {
        if(ShiftBonus==0 || FormCost<=0 || s.Vitals is not { } life) return false;
        int heal=life.Skills.Where(k=>k.Base is 5185 or 8936).Select(k=>k.Cost).DefaultIfEmpty(0).Max();
        return life.Mana>=FormCost+Math.Max(heal,life.Max/4);
    }

    // Used both before dispatch and against the fresh frame in the adapter.
    internal static bool Allowed(Snapshot s,ActionPlan a)
    {
        var t=s.Travel;
        if(a.Op is Op.OpenFlight or Op.TakeFlight or Op.CloseFlight)
            return t?.Taxi?.Allowed(s,a)==true;
        if(t?.Taxi is {Flying:true} or {Open:true}) return a.Op is Op.Wait or Op.Stop or Op.Halt;
        if(a.Op==Op.Dismount) return t is {Active:true} or {Summoning:true};
        if(a.Op is Op.Mount or Op.TravelForm)
            return t!=null && t.Safe(s) && (a.Op==Op.Mount
                ? t.Grounded && !t.Swimming && t.Outdoors && !s.Moving && a.Spell>0 && a.Spell==t.MountSpell && t.Bonus is >0 and <=100
                : a.Spell==t.FormSpell && t.CanShift(s));
        if(t==null || !t.Active && !t.Summoning) return true;
        return a.Op is Op.Wait or Op.Halt or Op.Stop or Op.Done ||
            a.Op==Op.Walk && !t.Summoning && !Danger(s);
    }
}
