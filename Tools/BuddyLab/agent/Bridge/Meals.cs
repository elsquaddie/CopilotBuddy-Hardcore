using Styx.Logic.Combat;
using Styx.Logic.Inventory;
using Styx.WoWInternals.WoWObjects;

internal static class Meals
{
    public static bool Bonus(int id)
    {
        if(id==5004) return true; // Shared starter food effect, including cooked eggs and spiced meats.
        if(WoWSpell.FromId(id)?.Description is not { } description) return false;
        string text=description.ToLowerInvariant();
        return text.Contains("сытост") || text.Contains("well fed");
    }
    private static readonly Lazy<Dictionary<int,int>> foods=new(()=>Cooking.Data<Dictionary<int,int>>("food"));
    public static bool Ordinary(WoWItem item)
    {
        if(item.ItemSpells.Count!=1 || item.ItemSpells[0].ActualSpell is not { } spell || Bonus(spell.Id)) return false;
        if(spell.Id is 433 or 434 or 435 or 1127 or 1129 or 1131 &&
            foods.Value.GetValueOrDefault((int)item.Entry)==spell.Id) return true;
        if(spell.Name!=WoWSpell.FromId(433)?.Name || string.IsNullOrWhiteSpace(spell.Description)) return false;
        // Many foods award Well Fed from the *same* Food spell after ten seconds.
        var text=spell.Description.ToLowerInvariant();
        return !new[]{"сытост","сыт","бонус","повыс","увелич","если вы едите","как минимум 10",
            "well fed","if you","bonus","increase","at least"}.Any(text.Contains);
    }
    public static WoWItem? Best(int level)=>Consumable.GetFood()
        .Where(i=>i.IsValid && i.ItemInfo.RequiredLevel<=level && Ordinary(i))
        .GroupBy(i=>i.Entry)
        .OrderByDescending(g=>g.Sum(i=>(long)i.StackCount)>=3)
        .ThenByDescending(g=>g.First().ItemInfo.RequiredLevel)
        .ThenByDescending(g=>g.First().ItemSpells[0].ActualSpell?.Level??0)
        .ThenByDescending(g=>g.Sum(i=>(long)i.StackCount)).ThenBy(g=>g.Key)
        .Select(g=>g.First()).FirstOrDefault()??Fallback(level);
    private static WoWItem? Fallback(int level)
    {
        var food=Consumable.GetBestFood(false);
        return food is {IsValid:true} && food.ItemInfo.RequiredLevel<=level && food.ItemSpells.Count==1 && food.ItemSpells[0].ActualSpell is { } spell &&
            !Bonus(spell.Id) && spell.Id is 433 or 434 or 435 or 1127 or 1129 or 1131?food:null;
    }
}
