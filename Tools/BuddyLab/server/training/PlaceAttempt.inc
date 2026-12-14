    bool duel = Training::DuelSlot(Root, slot.index);
    auto const& profile = Training::Profiles<Size>(Root)[slot.index];
    auto const& duelProfile = Training::Duel(Root);
    uint32 map = duel ? duelProfile.map : profile.map;
    float x = duel ? duelProfile.x : profile.x;
    float y = duel ? duelProfile.y : profile.y;
    float z = duel ? duelProfile.z : profile.z;
    unsigned race = duel ? RACE_TROLL : RACE_TAUREN;
    unsigned playerClass = duel ? CLASS_MAGE : CLASS_DRUID;
    CharacterDatabase.DirectExecute(
        "UPDATE characters SET map={}, position_x={}, position_y={}, position_z={}, orientation=0 "
        "WHERE guid={} AND level=1 AND online=0 AND race={} AND class={}",
        map, x, y, z, id, race, playerClass);
    if (!CharacterDatabase.Query(
        "SELECT guid FROM characters WHERE guid={} AND level=1 AND online=0 AND map={} AND race={} AND class={} "
        "AND ABS(position_x-{})<0.02 AND ABS(position_y-{})<0.02 AND ABS(position_z-{})<0.02",
        id, map, race, playerClass, x, y, z))
        return false;
