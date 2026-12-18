"""Emit local build 12340 aura classifications for the passive F2 observer."""
from f2_travel import dbc


def control(row):
    # DBCStructure.h SpellEntry::EffectApplyAuraName and SpellAuraDefines.h
    effects = row[95:98]
    return int(26 in effects) | (int(12 in effects) << 1)


def catalog(rows):
    records = {}
    for row in rows:
        flags = control(row)
        if not flags:
            continue
        spell = row[0]
        if not 0 < spell <= 16777215 or spell in records:
            raise ValueError("Unexpected aura ID")
        records[spell] = flags
    if not records:
        raise ValueError("Missing control auras")
    return sorted(records.items())


if __name__ == "__main__":
    spells = catalog(dbc("Spell", 234))
    print("local _, addon = ...")
    print("addon.Control = {")
    for spell, flags in spells:
        print(f"[{spell}]={flags},")
    print("}")
