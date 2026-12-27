// Small, explicit offline scenario data. Neither the client DBC nor a
// measurement of the realm's skill gain rates is available in this corpus.
internal static class TradeGraphProfile
{
    internal sealed record Node(int Entry,int Lock,int Item,int Skill,int Required);
    internal sealed record DishSpec(int Item,int Spell,int Skill,int Yield,TradeAmount[] Inputs,bool Bonus,string Evidence);

    // The world tables identify the lock and loot. The profile supplies the
    // skill and red threshold because lock_dbc contains no records.
    internal static readonly Node[] Nodes=[new(1617,29,765,182,1),new(1618,29,2447,182,1)];

    internal const int Fishing=356;
    // CreatureData.h GetRequiredLootSkill and SharedDefines.h CreatureTypeFlags.
    internal static int CorpseSkill(int flags)=>(flags&0x100)!=0?182:(flags&0x200)!=0?186:(flags&0x8000)!=0?202:393;

    // FieldKitchenTests supplies the modeled recipe, not a complete Spell.dbc.
    // The food spell and rank must resolve independently in the SQL catalog.
    internal static readonly DishSpec[] Dishes=[
        new(5525,6499,185,1,[new(5503,1),new(159,1)],true,"FieldKitchenTests.Camp + M07 offline binding"),
        new(5474,6414,185,1,[new(5467,1)],true,"f31 20261221-124132 #39 + SQL book 5484, unit yield model")
    ];
}
