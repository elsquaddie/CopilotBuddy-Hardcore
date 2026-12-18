#pragma once

// Included inside BuddyHardcore by the training overlay.
namespace FieldMedicine
{
inline constexpr uint32 RecentlyBandaged = 11196;

struct Bandage { uint32 item, spell, skill; };
inline constexpr std::array Bandages{
    Bandage{1251, 746, 1}, Bandage{2581, 1159, 20}, Bandage{3530, 3267, 50},
    Bandage{3531, 3268, 75}, Bandage{6450, 7926, 100}, Bandage{6451, 7927, 125},
    Bandage{8544, 10838, 150}
};

enum class Kind { Bandage, Lifeblood };
struct Recovery
{
    Kind kind = Kind::Bandage;
    uint32 item = 0, spell = 0, count = 0, before = 0, maximum = 0, age = 0;
    uint32 lastHealth = 0, lastPotion = 0, lastHealTick = 0, observedHealing = 0;
    bool confirmed = false;
};

struct State
{
    Recovery recovery;
    Bandage const* bandage = nullptr;
    uint32 recipe = 0, product = 0, inventory = 0, brewing = 0;
    bool supplied = false, waitingTick = false;
    uint32 lifeblood = 0, potion = 0, potions = 0, lastPotion = 0, retry = 0;
    bool prepared = false, fighting = false, bandageBlocked = false;
};

inline void Log(Player* p, char const* event, uint32 id, uint32 before = 0, uint32 after = 0, uint32 aux = 0)
{
    Record(p, event, id, before, after, p->GetGUID().GetCounter(), aux, nullptr, "field_medicine");
}

inline uint32 Supply(Player* p, uint32 item, uint32 count, uint32 spell)
{
    uint32 before = p->GetItemCount(item);
    if (before >= count)
        return before;
    ItemPosCountVec slots;
    if (p->CanStoreNewItem(NULL_BAG, NULL_SLOT, slots, item, count - before) != EQUIP_ERR_OK)
        return before;
    p->StoreNewItem(slots, item, true);
    uint32 after = p->GetItemCount(item);
    if (after > before)
        Log(p, "field_supply_granted", item, before, after, spell);
    return after;
}

inline void PrepareSkill(Player* p, uint16 skill, uint32 apprentice, uint32 journeyman)
{
    auto before = p->GetPureSkillValue(skill);
    uint16 tier = p->GetLevel() >= 10 ? 2 : 1;
    uint16 cap = tier * 75;
    uint16 practice = std::min<uint16>(cap, p->GetLevel() * 5);
    if (before < practice && sSpellMgr->GetSpellInfo(apprentice) && sSpellMgr->GetSpellInfo(journeyman))
    {
        if (!p->HasSpell(apprentice))
            p->learnSpell(apprentice);
        if (tier == 2 && !p->HasSpell(journeyman))
            p->learnSpell(journeyman);
        p->SetSkill(skill, tier, practice, std::max<uint16>(cap, p->GetPureMaxSkillValue(skill)));
    }
    Log(p, "field_skill_profile", skill, before, p->GetPureSkillValue(skill), p->GetPureMaxSkillValue(skill));
}

inline float GearValue(ItemTemplate const& item, Training::Role role)
{
    float value = item.Armor * (role == Training::Role::Bear ? .10f : .035f);
    for (auto const& stat : item.ItemStat)
        switch (stat.ItemStatType)
        {
            case ITEM_MOD_STAMINA: value += 1.5f * stat.ItemStatValue; break;
            case ITEM_MOD_AGILITY:
            case ITEM_MOD_STRENGTH: value += (role == Training::Role::Caster ? .4f : 1.2f) * stat.ItemStatValue; break;
            case ITEM_MOD_INTELLECT:
            case ITEM_MOD_SPIRIT: value += (role == Training::Role::Caster ? 1.3f : .4f) * stat.ItemStatValue; break;
            default: value += .5f * stat.ItemStatValue; break;
        }
    return value;
}

inline bool PreserveGear(Item* equipped)
{
    if (!equipped)
        return false;
    auto const* item = equipped->GetTemplate();
    if (!item || item->ItemSet || item->ScalingStatDistribution || equipped->GetItemRandomPropertyId())
        return true;
    for (uint8 slot = 0; slot < MAX_ENCHANTMENT_SLOT; ++slot)
        if (equipped->GetEnchantmentId(EnchantmentSlot(slot)))
            return true;
    return false;
}

inline void EquipCraft(Player* p, Training::Role role)
{
    constexpr std::array<uint32, 22> crafts{4237, 2300, 4239, 2310, 2312, 4242, 4243, 2307, 2315, 4244,
        2314, 4250, 4251, 4253, 4252, 4254, 4255, 4257, 4258, 4256, 4307, 4308};
    uint32 best = 0, previous = 0;
    uint16 destination = 0;
    float increase = 1.0f;
    for (auto entry : crafts)
    {
        auto const* item = sObjectMgr->GetItemTemplate(entry);
        uint16 dest = 0;
        if (!item || p->CanEquipNewItem(NULL_SLOT, dest, entry, true) != EQUIP_ERR_OK)
            continue;
        auto* old = p->GetItemByPos(dest);
        if (PreserveGear(old))
            continue;
        float gain = GearValue(*item, role) - (old ? GearValue(*old->GetTemplate(), role) : 0.f);
        if (gain > increase)
        {
            increase = gain;
            best = entry;
            previous = old ? old->GetEntry() : 0;
            destination = dest;
        }
    }
    if (!best || !Supply(p, best, 1, 0))
        return;
    auto* upgrade = p->GetItemByEntry(best);
    if (!upgrade)
        return;
    auto guid = upgrade->GetGUID();
    p->SwapItem(upgrade->GetPos(), destination);
    auto* equipped = p->GetItemByPos(destination);
    bool confirmed = equipped && equipped->GetGUID() == guid;
    Log(p, confirmed ? "field_craft_equipped" : "field_craft_blocked", best, previous,
        equipped ? equipped->GetEntry() : 0, destination & 0xff);
}

inline void Prepare(Player* p, Member& member)
{
    auto& state = Local<State>(member);
    if (state.prepared || p->getClass() != CLASS_DRUID || !StableRoundGround(p)
        || p->IsInCombat() || p->GetVictim() || !p->getAttackers().empty())
        return;
    state.prepared = true;
    PrepareSkill(p, SKILL_FIRST_AID, 3273, 3274);
    PrepareSkill(p, SKILL_HERBALISM, 2366, 2368);
    PrepareSkill(p, SKILL_ALCHEMY, 2259, 3101);
    for (auto i = Bandages.rbegin(); i != Bandages.rend(); ++i)
    {
        auto const* proto = sObjectMgr->GetItemTemplate(i->item);
        if (proto && p->GetPureSkillValue(SKILL_FIRST_AID) >= i->skill
            && proto->Spells[0].SpellId == int32(i->spell) && p->CanUseItem(proto) == EQUIP_ERR_OK)
        {
            state.bandage = &*i;
            Supply(p, i->item, 4, i->spell);
            break;
        }
    }
    uint32 herbalism = p->GetPureSkillValue(SKILL_HERBALISM);
    state.lifeblood = herbalism >= 150 ? 55480 : herbalism >= 75 ? 55428 : 0;
    if (state.lifeblood && !p->HasSpell(state.lifeblood))
        state.lifeblood = herbalism >= 75 && p->HasSpell(55428) ? 55428 : 0;
    if (auto const* potion = EliteSupplies::Choose(p, EliteSupplies::Kind::Potion))
    {
        state.potion = potion->item;
        state.potions = p->GetItemCount(potion->item);
    }
    EquipCraft(p, Training::Profiles<Size>(Root)[member.index].role);
}

inline bool Ready(Player* p, uint32 spell, uint32 item = 0)
{
    auto const* info = sSpellMgr->GetSpellInfo(spell);
    return info && !p->IsNonMeleeSpellCast(false) && p->GetSpellHistory()->IsReady(info, item)
        && p->CanExecutePendingSpellCastRequest(info, item);
}

inline bool BeginBrew(Player* p, State& state)
{
    auto skill = p->GetPureSkillValue(SKILL_ALCHEMY);
    if (!skill)
        return false;
    // Trainer breakpoints for healing potions. The lab provides the ingredients.
    uint32 spell = skill >= 155 ? 7181 : skill >= 110 ? 3447 : skill >= 55 ? 2337 : 2330;
    auto const* info = sSpellMgr->GetSpellInfo(spell);
    if (!info || info->GetEffects()[0].Effect != SPELL_EFFECT_CREATE_ITEM)
        return false;
    auto product = info->GetEffects()[0].ItemType;
    auto const* item = sObjectMgr->GetItemTemplate(product);
    if (!item || p->CanUseItem(item) != EQUIP_ERR_OK)
        return false;
    if (!p->HasSpell(spell))
        p->learnSpell(spell);
    if (!p->HasSpell(spell) || !Ready(p, spell))
        return false;
    for (size_t i = 0; i < info->Reagent.size(); ++i)
        if (info->Reagent[i] > 0 && Supply(p, uint32(info->Reagent[i]), info->ReagentCount[i], spell) < info->ReagentCount[i])
            return false;
    state.inventory = p->GetItemCount(product);
    state.product = product;
    state.recipe = spell;
    Log(p, "field_brew_request", spell, state.inventory, skill, product);
    p->CastSpell(p, spell, false);
    return true;
}

inline bool AwaitStock(Player* p, Member& member, uint32 elapsed)
{
    auto& state = Local<State>(member);
    if (state.supplied)
        return false;
    if (!state.prepared || p->IsInCombat() || p->isMoving())
        return true;
    if (!state.recipe && BeginBrew(p, state))
        return true;
    if (state.recipe)
    {
        state.brewing += elapsed;
        auto count = p->GetItemCount(state.product);
        if (count <= state.inventory && state.brewing < 9000)
            return true;
        Log(p, count > state.inventory ? "field_brew_created" : "field_brew_unconfirmed",
            state.recipe, state.inventory, count, state.product);
    }
    if (auto const* potion = EliteSupplies::Choose(p, EliteSupplies::Kind::Potion))
        state.potions = Supply(p, potion->item, 4, potion->spell);
    Log(p, "field_profile_ready", state.bandage ? state.bandage->item : 0, state.potions, state.lifeblood, state.potion);
    state.supplied = true;
    return false;
}

inline bool Potion(Player* p, Member& member, State& state, bool fighting)
{
    uint32 used = p->GetLastPotionId();
    bool newlyUsed = used && used != state.lastPotion;
    if (!used)
    {
        if (fighting && !state.fighting && state.potion)
            state.potions = p->GetItemCount(state.potion);
        state.lastPotion = 0;
    }
    else if (used == state.potion && newlyUsed)
    {
        uint32 after = p->GetItemCount(used);
        if (after < state.potions)
        {
            Log(p, "field_potion_consumed", used, state.potions, after);
            uint32 before = Local<Encounter>(member).hp;
            if (p->GetHealth() > before)
                Log(p, "field_heal_observed", used, before, p->GetHealth());
        }
        state.potions = after;
    }
    state.lastPotion = used;
    state.fighting = fighting;
    return newlyUsed;
}

inline bool BandageWindow(Player* p, bool safe)
{
    // StableRoundGround also forbids our own active channel. Check other casts
    // only on entry (Ready) and continue monitoring physical safety every tick.
    return safe && p->IsAlive() && !p->isMoving() && !p->IsFalling() && !p->GetTransport()
        && !p->IsInFlight() && !p->IsInWater()
        && !p->HasAuraType(SPELL_AURA_PERIODIC_DAMAGE) && !p->HasAuraType(SPELL_AURA_PERIODIC_DAMAGE_PERCENT);
}

inline bool StartBandage(Player* p, State& state)
{
    auto const& bandage = *state.bandage;
    auto* item = p->GetItemByEntry(bandage.item);
    if (!item || p->CanUseItem(item) != EQUIP_ERR_OK || !Ready(p, bandage.spell, bandage.item))
        return false;
    uint32 count = p->GetItemCount(bandage.item);
    state.recovery = {Kind::Bandage, bandage.item, bandage.spell, count, p->GetHealth(), p->GetMaxHealth()};
    WorldPacket request(CMSG_USE_ITEM);
    request << item->GetBagSlot() << item->GetSlot() << uint8(0) << bandage.spell
            << item->GetGUID() << uint32(0) << uint8(0);
    request << uint32(TARGET_FLAG_UNIT) << p->GetGUID().WriteAsPacked();
    p->GetSession()->HandleUseItemOpcode(request);
    return true;
}

inline bool Observe(Player* p, State& state, uint32 elapsed, bool safe)
{
    auto& effect = state.recovery;
    effect.age += elapsed;
    uint32 id = effect.item ? effect.item : effect.spell;
    uint32 health = p->GetHealth();
    bool bandage = effect.kind == Kind::Bandage;
    auto const* periodic = p->GetAuraEffect(effect.spell, EFFECT_0, p->GetGUID());
    bool aura = periodic && periodic->GetAuraType() == SPELL_AURA_PERIODIC_HEAL;
    auto* channel = p->GetCurrentSpell(CURRENT_CHANNELED_SPELL);
    bool channeling = bandage && channel && channel->GetSpellInfo()->Id == effect.spell;
    if (bandage && !safe && channeling)
    {
        p->InterruptSpell(CURRENT_CHANNELED_SPELL, true, true, true);
        Log(p, "field_bandage_interrupted", id, effect.before, health, effect.spell);
        effect = {};
        return false;
    }
    if (!effect.confirmed && aura && (!bandage || (p->HasAura(RecentlyBandaged) && p->GetItemCount(id) < effect.count)))
    {
        effect.confirmed = true;
        Log(p, "field_action_active", id, effect.before, health, effect.spell);
    }
    uint32 potion = p->GetLastPotionId();
    if (effect.confirmed && effect.lastHealth && aura && periodic->GetTickNumber() > effect.lastHealTick
        && health > effect.lastHealth
        && p->GetMaxHealth() == effect.maximum && potion == effect.lastPotion)
        effect.observedHealing += health - effect.lastHealth;
    if (aura)
        effect.lastHealTick = periodic->GetTickNumber();
    effect.lastHealth = health;
    effect.lastPotion = potion;
    if (effect.age >= 10500 || (!effect.confirmed && effect.age >= 1500) || (effect.confirmed && !aura && !channeling))
    {
        if (effect.observedHealing)
            Log(p, "field_heal_observed", id, effect.before, health, effect.spell);
        else
            Log(p, "field_heal_unconfirmed", id, effect.before, health, effect.spell);
        effect = {};
        return false;
    }
    return bandage && safe && (channeling || aura || effect.age < 500);
}

inline bool RecentHerbalHeal(Player* p, Member& member)
{
    auto const& effect = Local<State>(member).recovery;
    return effect.kind == Kind::Lifeblood && effect.confirmed && effect.age < 2000
        && p->HasAura(effect.spell, p->GetGUID());
}

inline bool Emergency(Player* p, Encounter const& fight)
{
    auto count = p->getAttackers().size();
    if (count >= 3 || p->GetHealthPct() <= (count == 2 ? 60.f : 45.f)
        || p->GetHealthPct() - fight.incoming * 3.f < 38.f)
        return true;
    // Last damage sample is taken before Protect updates its history.
    if (fight.hp > p->GetHealth() && fight.hp - p->GetHealth() >= p->GetMaxHealth() / 10)
        return true;
    for (auto* enemy : p->getAttackers())
        if (Druid::HostileCast(p, enemy) || (enemy->ToCreature() && enemy->ToCreature()->isElite()))
            return true;
    return false;
}

inline bool OwnHealDue(Player* p, int32 within)
{
    for (auto* heal : p->GetAuraEffectsByType(SPELL_AURA_PERIODIC_HEAL))
        if (heal->GetCasterGUID() == p->GetGUID() && heal->GetAmount() > 0
            && heal->GetPeriodicTimer() >= 0 && heal->GetPeriodicTimer() <= within
            && heal->GetBase()->GetDuration() >= heal->GetPeriodicTimer())
            return true;
    return false;
}

inline bool WaitForHealTick(Player* p, Member& member)
{
    auto& state = Local<State>(member);
    auto const& fight = Local<Encounter>(member);
    bool safeTick = !BattleMode::Healing(member) || (p->GetHealthPct() - fight.incoming * 1.25f >= 43.f
        && !p->HasUnitState(UNIT_STATE_CONTROLLED));
    bool wait = safeTick && !p->GetLastPotionId() && !fight.potion && !fight.retry
        && p->GetHealthPct() <= (p->getAttackers().size() >= 2 ? 70.f : 53.f)
        && !Emergency(p, fight) && OwnHealDue(p, 650);
    if (wait && !state.waitingTick)
        Log(p, "field_potion_wait_tick", state.potion, p->GetHealth(), p->GetMaxHealth());
    state.waitingTick = wait;
    return wait;
}

inline bool Tick(Player* p, PlayerbotAI* ai, Member& member, uint32 elapsed, bool safeWindow)
{
    auto& state = Local<State>(member);
    if (!state.prepared)
        return false;
    bool fighting = p->IsInCombat() || !p->getAttackers().empty();
    bool potion = Potion(p, member, state, fighting);
    bool safe = BandageWindow(p, safeWindow);
    if (safe && fighting && BattleMode::Healing(member))
        for (auto* enemy : p->getAttackers())
            if (Druid::HostileCast(p, enemy) || enemy->IsWithinMeleeRange(p) ||
                !enemy->HasAuraType(SPELL_AURA_MOD_ROOT))
                safe = false;
    state.retry -= std::min(state.retry, elapsed);
    auto const& fight = Local<Encounter>(member);
    bool itemTick = potion || fight.potionRequested;
    if (state.recovery.spell)
        return Observe(p, state, elapsed, safe) || itemTick;
    if (itemTick)
        return true;
    if (state.retry || !p->IsAlive() || p->GetHealthPct() > 80.f)
        return false;
    if (fighting && !Emergency(p, fight) && OwnHealDue(p, 2000))
    {
        state.retry = 200;
        return false;
    }
    state.retry = 1250;
    if (fighting && state.lifeblood && p->GetHealthPct() <= 65.f && Ready(p, state.lifeblood)
        && ai->CastSpell(state.lifeblood, p))
    {
        state.recovery = {Kind::Lifeblood, 0, state.lifeblood, 0, p->GetHealth(), p->GetMaxHealth()};
        Log(p, "field_action_use", state.lifeblood, p->GetHealth(), p->GetPureSkillValue(SKILL_HERBALISM), state.lifeblood);
        return true;
    }
    if (!safe || !state.bandage)
        return false;
    if (auto const* debuff = p->GetAura(RecentlyBandaged))
    {
        if (!state.bandageBlocked)
            Log(p, "field_bandage_blocked", state.bandage->item, p->GetPureSkillValue(SKILL_FIRST_AID),
                std::max(0, debuff->GetDuration()), RecentlyBandaged);
        state.bandageBlocked = true;
        return false;
    }
    state.bandageBlocked = false;
    if (!StartBandage(p, state))
        return false;
    Log(p, "field_action_use", state.bandage->item, p->GetHealth(), p->GetPureSkillValue(SKILL_FIRST_AID), state.bandage->spell);
    return true;
}
}
