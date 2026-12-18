#pragma once

// Included inside BuddyHardcore by the training overlay.
enum class EliteSupplyStatus { Ready, Waiting, Unavailable };

namespace EliteSupplies
{
enum class Kind { Potion, Battle, Guardian, Stamina, Armor, Food };

struct Supply
{
    Kind kind;
    uint32 item, spell, aura;
};

// Ranks are ordered weakest to strongest. Required levels come from the item template.
inline constexpr std::array Catalog{
    Supply{Kind::Potion, 118, 439, 0},
    Supply{Kind::Potion, 858, 440, 0},
    Supply{Kind::Potion, 929, 441, 0},
    Supply{Kind::Potion, 1710, 2024, 0},
    Supply{Kind::Battle, 2457, 2374, 2374},
    Supply{Kind::Battle, 3390, 3160, 3160},
    Supply{Kind::Battle, 8949, 11328, 11328},
    Supply{Kind::Guardian, 2458, 2378, 2378},
    Supply{Kind::Guardian, 3825, 3593, 3593},
    Supply{Kind::Stamina, 1180, 8099, 8099},
    Supply{Kind::Stamina, 1711, 8100, 8100},
    Supply{Kind::Stamina, 4422, 8101, 8101},
    Supply{Kind::Armor, 3013, 8091, 8091},
    Supply{Kind::Armor, 1478, 8094, 8094},
    Supply{Kind::Armor, 4421, 8095, 8095},
    Supply{Kind::Food, 2680, 5004, 19705},
    Supply{Kind::Food, 2683, 5005, 19706},
    Supply{Kind::Food, 5479, 5006, 19708},
    Supply{Kind::Food, 3728, 5007, 19709}
};

struct Pending
{
    Supply const* supply = nullptr;
    uint32 count = 0, health = 0, issued = 0;
};

struct State
{
    Pending pending;
    Supply const* selectedPotion = nullptr;
    uint32 age = 0, nextPoll = 0, timeout = 25000, potion = 0, potions = 0, medicineUsed = 0;
    bool ready = false;
};

inline void Log(Player* p, char const* event, uint32 item, uint32 before, uint32 after, uint32 spell = 0)
{
    Record(p, event, item, before, after, p->GetGUID().GetCounter(), spell, nullptr, "mass_elite");
}

inline Supply const* Choose(Player* p, Kind kind)
{
    for (auto i = Catalog.rbegin(); i != Catalog.rend(); ++i)
    {
        if (i->kind != kind)
            continue;
        auto const* item = sObjectMgr->GetItemTemplate(i->item);
        if (item && item->Class == ITEM_CLASS_CONSUMABLE && item->Spells[0].SpellId == int32(i->spell)
            && p->CanUseItem(item) == EQUIP_ERR_OK && sSpellMgr->GetSpellInfo(i->spell))
            return &*i;
    }
    return nullptr;
}

inline uint32 AuraGroup(Kind kind)
{
    switch (kind)
    {
        case Kind::Battle: return SPELL_GROUP_ELIXIR_BATTLE;
        case Kind::Guardian: return SPELL_GROUP_ELIXIR_GUARDIAN;
        case Kind::Food: return 1001;   // Well Fed
        case Kind::Stamina: return 1069;
        case Kind::Armor: return 1071;
        default: return 0;
    }
}

inline bool Lasting(Aura const* aura)
{
    return aura && (aura->GetDuration() < 0 || aura->GetDuration() >= 30000);
}

inline uint32 ActiveAura(Player* p, Supply const& supply)
{
    if (Lasting(p->GetAura(supply.aura)))
        return supply.aura;
    // An already active effect in this native stacking group is usable.
    // Keep it and report its actual spell instead of trying to replace it.
    auto group = SpellGroup(AuraGroup(supply.kind));
    for (auto const& [spell, application] : p->GetAppliedAuras())
        if (Lasting(application->GetBase()) && sSpellMgr->IsSpellMemberOfSpellGroup(spell, group))
            return spell;
    return 0;
}

inline uint32 HaveSupply(Player* p, Supply const& supply)
{
    uint32 before = p->GetItemCount(supply.item);
    if (before)
        return before;
    ItemPosCountVec slots;
    if (p->CanStoreNewItem(NULL_BAG, NULL_SLOT, slots, supply.item, 1) != EQUIP_ERR_OK)
        return 0;
    p->StoreNewItem(slots, supply.item, true);
    uint32 after = p->GetItemCount(supply.item);
    if (after)
        Log(p, "elite_supply_granted", supply.item, before, after, supply.spell);
    return after;
}

inline bool CastSupply(Player* p, Supply const& supply)
{
    auto* item = p->GetItemByEntry(supply.item);
    auto const* spell = sSpellMgr->GetSpellInfo(supply.spell);
    if (!item || p->CanUseItem(item) != EQUIP_ERR_OK || !spell
        // The spell queue opens before a shared item category actually becomes usable.
        || !p->GetSpellHistory()->IsReady(spell, supply.item)
        || p->IsNonMeleeSpellCast(false) || !p->CanExecutePendingSpellCastRequest(spell, supply.item))
        return false;
    WorldPacket request(CMSG_USE_ITEM);
    request << item->GetBagSlot() << item->GetSlot() << uint8(0) << supply.spell
            << item->GetGUID() << uint32(0) << uint8(0);
    request << uint32(TARGET_FLAG_UNIT) << p->GetGUID().WriteAsPacked();
    p->GetSession()->HandleUseItemOpcode(request);
    return true;
}

inline EliteSupplyStatus Fail(Player* p, State& state, uint32 item, uint32 before = 0, uint32 spell = 0)
{
    Log(p, "elite_supply_unconfirmed", item, before, p->GetItemCount(item), spell);
    state = {};
    return EliteSupplyStatus::Unavailable;
}

inline EliteSupplyStatus Observe(Player* p, State& state)
{
    auto const& pending = state.pending;
    auto const& supply = *pending.supply;
    uint32 after = p->GetItemCount(supply.item);
    if (after < pending.count && Lasting(p->GetAura(supply.aura)))
    {
        Log(p, "elite_supply_effect", supply.item, pending.health, p->GetHealth(), supply.aura);
        state.pending = {};
    }
    else if (after == pending.count && state.age - pending.issued >= 2500)
    {
        // Recheck readiness and auras before retrying. Never repeat a consumed dose.
        Log(p, "elite_supply_unconfirmed", supply.item, pending.count, after, supply.aura);
        state.pending = {};
    }
    else if (state.age - pending.issued >= (supply.kind == Kind::Food ? 14000u : 2500u))
        return Fail(p, state, supply.item, pending.count, supply.aura);
    return EliteSupplyStatus::Waiting;
}
}

inline EliteSupplyStatus ElitePrepare(Player* p, PlayerbotAI*, Member& member, uint32 elapsed, bool caster)
{
    using namespace EliteSupplies;
    auto& state = Local<State>(member);
    if (!StableRoundGround(p) || p->IsInCombat() || p->GetVictim() || !p->getAttackers().empty())
        return Fail(p, state, state.pending.supply ? state.pending.supply->item : 0);
    if (!state.selectedPotion)
        state.selectedPotion = Choose(p, Kind::Potion);
    auto const* potion = state.selectedPotion;
    if (!potion)
        return Fail(p, state, 0);
    auto const* potionSpell = sSpellMgr->GetSpellInfo(potion->spell);
    auto* history = p->GetSpellHistory();
    if (!state.age)
    {
        uint32 cooldown = history->GetRemainingCooldown(potionSpell, potion->item);
        state.timeout = std::max(25000u, std::min(60000u, cooldown) + 5000);
    }
    state.age += std::min(elapsed, state.timeout);
    if (state.age >= state.timeout)
        return Fail(p, state, state.pending.supply ? state.pending.supply->item : potion->item,
                    state.pending.count, state.pending.supply ? state.pending.supply->aura : potion->spell);
    if (state.age < state.nextPoll)
        return EliteSupplyStatus::Waiting;
    state.nextPoll = state.age + 150;
    if (state.pending.supply)
        return Observe(p, state);
    if (p->isMoving() || p->IsNonMeleeSpellCast(false))
        return EliteSupplyStatus::Waiting;

    // DB group 1087 is exclusive. Two scrolls would cancel each other indefinitely.
    std::array const buffs{Kind::Battle, Kind::Guardian, caster ? Kind::Stamina : Kind::Armor, Kind::Food};
    std::array<std::pair<Supply const*, uint32>, std::tuple_size_v<decltype(buffs)>> active;
    for (size_t i = 0; i < buffs.size(); ++i)
    {
        auto const* supply = Choose(p, buffs[i]);
        if (!supply)
            return Fail(p, state, 0);
        uint32 aura = ActiveAura(p, *supply);
        if (aura)
        {
            active[i] = {supply, aura};
            continue;
        }
        state.ready = false;
        if (p->GetShapeshiftForm() != FORM_NONE)
        {
            p->RemoveAurasByType(SPELL_AURA_MOD_SHAPESHIFT);
            return EliteSupplyStatus::Waiting;
        }
        uint32 count = HaveSupply(p, *supply);
        if (!count)
            return Fail(p, state, supply->item, 0, supply->spell);
        uint32 hp = p->GetHealth();
        if (CastSupply(p, *supply))
        {
            state.pending = {supply, count, hp, state.age};
            Log(p, "elite_supply_use", supply->item, count, supply->spell, supply->aura);
        }
        return EliteSupplyStatus::Waiting;
    }

    uint32 potions = HaveSupply(p, *potion);
    if (!potions)
        return Fail(p, state, potion->item, 0, potion->spell);
    if (p->GetLastPotionId() || !history->IsReady(potionSpell, potion->item))
        return EliteSupplyStatus::Waiting;
    state.age = 0;
    state.nextPoll = 0;
    state.potion = potion->item;
    state.potions = potions;
    state.medicineUsed = 0;
    if (!state.ready)
    {
        for (auto const& [supply, aura] : active)
            Log(p, "elite_supply_active", supply->item, 0, 0, aura);
        Log(p, "elite_supply_ready", potion->item, potions, buffs.size(), potion->spell);
        state.ready = true;
    }
    return EliteSupplyStatus::Ready;
}

// Observe Protect's native healing-potion action. It remains the sole requester.
inline bool EliteCombatSupply(Player* p, PlayerbotAI*, Member& member)
{
    using namespace EliteSupplies;
    auto& state = Local<State>(member);
    state.ready = false;
    uint32 used = p->GetLastPotionId();
    if (!state.potion || !used || state.medicineUsed == used)
        return false;
    state.medicineUsed = used;
    uint32 after = p->GetItemCount(used);
    if (used != state.potion || after >= state.potions)
    {
        Log(p, "elite_supply_potion_unattributed", used, state.potions, after);
        return false;
    }
    uint32 beforeHp = Local<Encounter>(member).hp;
    Log(p, "elite_supply_potion_consumed", used, state.potions, after);
    if (p->GetHealth() > beforeHp)
        Log(p, "elite_supply_effect", used, beforeHp, p->GetHealth());
    return true;
}

inline void EliteCleanup(Player* p, Member& member)
{
    auto& state = Local<EliteSupplies::State>(member);
    if (auto const* supply = state.pending.supply)
        EliteSupplies::Fail(p, state, supply->item, state.pending.count, supply->aura);
    state = {};
}
