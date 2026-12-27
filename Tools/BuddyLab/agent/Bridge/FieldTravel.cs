using Styx;
using Styx.Logic.Combat;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

// Companion indices can change after learning or sorting. Keep the spell as
// identity, and re-resolve the selected slot immediately before calling it.
internal sealed class FieldTravel
{
    private int mount,bonus,cast;
    private WoWSpell? travel,aquatic,cat;
    private int catSpeed;
    internal readonly FlightDesk Flights=new();
    internal bool Outdoors {get;set;}

    // Called from the existing slow spellbook refresh, never per movement tick.
    internal void Refresh(IReadOnlyList<WoWSpell> book)
    {
        travel=book.FirstOrDefault(s=>s.Id==783);
        aquatic=book.FirstOrDefault(s=>s.Id==1066);
        cat=book.FirstOrDefault(s=>s.Id==768);
        catSpeed=book.Any(s=>s.Id==24866)?30:book.Any(s=>s.Id==17002)?15:0;
        mount=bonus=cast=0;
        string ids=Lua.GetReturnVal<string>("""
            local ids={}
            for i=1,GetNumCompanions('MOUNT') do
                local _,_,spell=GetCompanionInfo('MOUNT',i)
                if spell then table.insert(ids,spell) end
            end
            return table.concat(ids,',')
            """,0)??"";
        foreach(string token in ids.Split(','))
        {
            if(!int.TryParse(token,out int id) || id<=0 || WoWSpell.FromId(id) is not { } spell) continue;
            var effects=spell.SpellEffects.Where(e=>e!=null).ToArray();
            if(!effects.Any(e=>(int)e.AuraType==78) ||
                effects.Any(e=>(int)e.AuraType is >=206 and <=212)) continue;
            int speed=(effects.FirstOrDefault(e=>(int)e.AuraType==32)?.BasePoints??-1)+1;
            if(speed<=bonus || speed>100 || spell.CastTime is 0 or >10000) continue;
            mount=id;
            cast=(int)spell.CastTime;
            bonus=speed;
        }
    }

    private WoWSpell? Preferred(bool swimming)=>swimming?aquatic:
        Outdoors && travel!=null?travel:catSpeed>0?cat:null;

    internal TravelState Read(LocalPlayer me)
    {
        bool swimming=me.IsSwimming;
        var preferred=Preferred(swimming);
        int active=me.Shapeshift switch
        {
            ShapeshiftForm.Travel=>783,ShapeshiftForm.Aqua=>1066,ShapeshiftForm.Cat=>768,_=>0
        };
        return new(Outdoors,!me.IsFalling && !swimming && !me.OnTaxi && !me.IsFlying,
            me.IsMounted && !me.OnTaxi,active!=0,mount>0 && me.CastingSpellId==mount,
            mount,bonus,cast,preferred?.Id??0,preferred?.PowerCost??0,swimming,catSpeed,active,Flights.Current(me));
    }

    internal string Execute(ActionPlan action,Snapshot s,LocalPlayer me,System.Action authorize)
    {
        var live=Read(me);
        if(!TravelState.Allowed(s with {Travel=live},action) || me.OnTaxi || me.IsFlying || me.IsFalling)
            return "held";
        if(action.Op==Op.Dismount)
        {
            authorize();
            if(live.Summoning) Lua.DoString("SpellStopCasting()");
            else if(live.Mounted) Lua.DoString("Dismount()");
            else if(live.Form) Lua.DoString("CancelShapeshiftForm()");
            else return "held";
            return nameof(Op.Dismount);
        }
        if(me.Combat || me.IsActuallyInCombat || me.IsCasting ||
            (action.Op==Op.Mount || action.Spell==783) && !me.IsOutdoors) return "held";
        if(action.Op==Op.TravelForm && Preferred(me.IsSwimming) is { } form && form.Id==action.Spell)
        {
            authorize();
            return SpellManager.Cast(form,me)?nameof(Op.TravelForm):"cast-rejected";
        }
        if(action.Op!=Op.Mount || me.IsMoving) return "held";
        authorize();
        int issued=Lua.GetReturnVal<int>($$"""
            if not IsMounted() and IsOutdoors() and not UnitAffectingCombat('player') then
                for i=1,GetNumCompanions('MOUNT') do
                    local _,_,spell=GetCompanionInfo('MOUNT',i)
                    if spell=={{mount}} then
                        local start,duration,enabled
                        if GetCompanionCooldown then
                            start,duration,enabled=GetCompanionCooldown('MOUNT',i)
                        else
                            start,duration,enabled=GetSpellCooldown(spell)
                        end
                        if enabled==1 and start and duration and (start==0 or start+duration<=GetTime()) then
                            CallCompanion('MOUNT',i)
                            return 1
                        end
                    end
                end
            end
            return 0
            """,0);
        return issued==1?nameof(Op.Mount):"mount-unavailable";
    }
}
