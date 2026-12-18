#pragma once

// Included inside BuddyHardcore by Mass.h.
namespace FieldMatch
{
enum Mismatch : uint32 { Activity = 1, PositionChanged = 2, Form = 4, Resources = 8, GlobalCooldown = 16, InitialOpponent = 32 };

inline bool DeferredDecision()
{
    static bool const enabled = bool(std::ifstream(std::string(Root) + "field-trial-midfight"));
    return FieldTrials() && enabled;
}

inline uint32 CurrentArm(MassPractice const& state)
{
    return DeferredDecision() && !state.fieldCritical ? 2 : state.arm;
}

inline ShapeshiftForm ExpectedForm(Player* p)
{
    static bool const travelTrial = bool(std::ifstream(std::string(Root) + "field-trial-travel-form"));
    return travelTrial && p->HasSpell(783) ? FORM_TRAVEL : FORM_NONE;
}

inline constexpr float StartDistance = .30f;

inline bool FacingStart(Player* p, MassPractice const& state)
{
    return std::abs(std::remainder(p->GetOrientation() - state.home.GetOrientation(), 6.28318531f)) <= .025f;
}

inline bool Busy(Player* p)
{
    return p->isMoving() || p->GetVictim() || p->IsBeingTeleported()
        || p->HasUnitState(UNIT_STATE_LOST_CONTROL) || !StableRoundGround(p);
}

inline bool PreparePosition(Player* p, MassPractice& state)
{
    if (Busy(p) || FacingStart(p, state))
        return false;
    p->SetFacingTo(state.home.GetOrientation());
    state.next = 500;
    return true;
}

inline bool PrepareForm(Player* p, PlayerbotAI* ai, MassPractice& state, ShapeshiftForm desired)
{
    if (Busy(p) || p->GetShapeshiftForm() == desired)
        return false;
    if (p->GetShapeshiftForm() != FORM_NONE)
        ai->RemoveShapeshift();
    else if (ai->CanCastSpell(783, p))
        ai->CastSpell(783, p);
    state.next = 500;
    return true;
}

inline uint32 HeroMismatch(Player* p, MassPractice const& state)
{
    uint32 mismatch = 0;
    if (Busy(p))
        mismatch |= Activity;
    if (p->GetExactDist(state.home) > StartDistance || !FacingStart(p, state))
        mismatch |= PositionChanged;
    if (p->GetShapeshiftForm() != ExpectedForm(p))
        mismatch |= Form;
    if (p->GetHealth() != p->GetMaxHealth() || p->GetPower(POWER_MANA) != p->GetMaxPower(POWER_MANA))
        mismatch |= Resources;
    auto const* gcd = sSpellMgr->GetSpellInfo(5176);
    if (gcd && p->GetSpellHistory()->HasGlobalCooldown(gcd))
        mismatch |= GlobalCooldown;
    return mismatch;
}

inline void PositionOf(std::ostream& out, Position const& point)
{
    out << '[' << std::lround(point.GetPositionX() * 100.f) << ',' << std::lround(point.GetPositionY() * 100.f)
        << ',' << std::lround(point.GetPositionZ() * 100.f) << ',' << std::lround(point.GetOrientation() * 1000.f) << ']';
}

inline void ResourcesOf(std::ostream& out, Unit const* unit)
{
    out << '[' << unit->GetHealth() << ',' << unit->GetMaxHealth();
    for (auto power : {POWER_MANA, POWER_RAGE, POWER_ENERGY})
        out << ',' << unit->GetPower(power) << ',' << unit->GetMaxPower(power);
    out << ',' << unsigned(unit->GetComboPoints()) << ']';
}

inline void AurasOf(std::ostream& out, Unit const* unit)
{
    std::vector<std::array<int64, 7>> effects;
    for (auto const& [id, app] : unit->GetAppliedAuras())
    {
        auto const* aura = app->GetBase();
        auto const caster = aura->GetCasterGUID();
        effects.push_back({id, caster == unit->GetGUID() ? 0 : int64(caster.GetRawValue()),
            aura->GetDuration(), aura->GetMaxDuration(), aura->GetStackAmount(), aura->GetCharges(), app->GetEffectMask()});
    }
    std::sort(effects.begin(), effects.end());
    out << '[';
    for (size_t i = 0; i < effects.size(); ++i)
    {
        auto const& a = effects[i];
        out << (i ? ",[" : "[") << a[0] << ',' << a[1] << ',' << a[2] << ',' << a[3]
            << ',' << a[4] << ',' << a[5] << ',' << a[6] << ']';
    }
    out << ']';
}

inline void ItemOf(std::ostream& out, Player* p, Item const* item)
{
    out << '[' << item->GetPos() << ',' << item->GetEntry() << ',' << item->GetCount()
        << ',' << item->GetItemRandomPropertyId() << ',' << item->GetUInt32Value(ITEM_FIELD_DURABILITY) << ",[";
    bool first = true;
    for (uint8 i = 0; i < MAX_ENCHANTMENT_SLOT; ++i)
    {
        auto slot = EnchantmentSlot(i);
        if (auto enchant = item->GetEnchantmentId(slot))
        {
            out << (first ? "[" : ",[") << unsigned(i) << ',' << enchant << ',' << item->GetEnchantmentDuration(slot)
                << ',' << item->GetEnchantmentCharges(slot) << ']';
            first = false;
        }
    }
    out << "],[";
    first = true;
    for (uint8 i = 0; i < MAX_ITEM_PROTO_SPELLS; ++i)
        if (auto const* spell = sSpellMgr->GetSpellInfo(item->GetTemplate()->Spells[i].SpellId))
        {
            out << (first ? "[" : ",[") << spell->Id << ',' << item->GetSpellCharges(i) << ','
                << p->GetSpellHistory()->GetRemainingCooldown(spell, item->GetEntry()) << ']';
            first = false;
        }
    out << "]]";
}

inline void ItemsOf(std::ostream& out, Player* p)
{
    auto emit = [&, first = true](Item const* item) mutable {
        if (item)
        {
            if (!first)
                out << ',';
            ItemOf(out, p, item);
            first = false;
        }
    };
    out << '[';
    for (uint8 slot = EQUIPMENT_SLOT_START; slot < INVENTORY_SLOT_ITEM_END; ++slot)
        emit(p->GetItemByPos(INVENTORY_SLOT_BAG_0, slot));
    for (uint8 slot = INVENTORY_SLOT_BAG_START; slot < INVENTORY_SLOT_BAG_END; ++slot)
        if (auto* bag = p->GetBagByPos(slot))
            for (uint8 index = 0; index < bag->GetBagSize(); ++index)
                emit(p->GetItemByPos(slot, index));
    out << ']';
}

inline void AbilitiesOf(std::ostream& out, Player* p)
{
    std::vector<uint32> spells;
    for (auto const& [id, entry] : p->GetSpellMap())
        if (p->HasSpell(id))
            spells.push_back(id);
    std::sort(spells.begin(), spells.end());
    out << '[';
    bool first = true;
    for (auto id : spells)
        if (auto const* info = sSpellMgr->GetSpellInfo(id))
        {
            auto const* history = p->GetSpellHistory();
            out << (first ? "[" : ",[") << id << ',' << history->GetRemainingCooldown(info) << ','
                << history->GetRemainingGlobalCooldown(info) << ',' << history->IsSchoolLocked(info->GetSchoolMask()) << ']';
            first = false;
        }
    out << ']';
}

inline void OpponentsOf(std::ostream& out, Player* p, MassPractice const& state)
{
    out << '[';
    for (uint32 i = 0; i < state.planned; ++i)
    {
        auto const& opponent = state.opponents[i];
        out << (i ? ",{" : "{") << "\"entry\":" << opponent.model.entry << ",\"level\":" << opponent.model.level
            << ",\"planned_position\":";
        PositionOf(out, state.positions[i]);
        out << ",\"killed\":" << opponent.killed;
        if (auto* npc = opponent.guid ? p->GetMap()->GetCreature(opponent.guid) : nullptr)
        {
            out << ",\"position\":";
            PositionOf(out, npc->GetPosition());
            out << ",\"resources\":";
            ResourcesOf(out, npc);
            out << ",\"auras\":";
            AurasOf(out, npc);
            out << ",\"phase\":" << npc->GetPhaseMask() << ",\"attackers\":" << npc->getAttackers().size()
                << ",\"targeting_hero\":" << (npc->GetVictim() == p) << ",\"los\":" << p->IsWithinLOSInMap(npc);
        }
        out << '}';
    }
    out << ']';
}

inline void PatrolsOf(std::ostream& out, Player* p, MassPractice const& state)
{
    auto near = Watch(p, 90.f);
    near.sort([](Creature const* a, Creature const* b) { return a->GetGUID() < b->GetGUID(); });
    out << '[';
    bool first = true;
    for (auto const* npc : near)
    {
        if (state.Includes(npc->GetGUID()))
            continue;
        out << (first ? "[" : ",[") << npc->GetGUID().GetRawValue() << ',' << npc->GetEntry() << ','
            << unsigned(npc->GetLevel()) << ',' << npc->GetPhaseMask() << ',' << npc->isMoving() << ',' << npc->IsInCombat() << ',';
        PositionOf(out, npc->GetPosition());
        out << ']';
        first = false;
    }
    out << ']';
}

inline void Save(Player* p, Member const& member, MassPractice const& state, char const* event,
                 uint32 serial, uint32 arm, uint32 seed, uint32 mismatch = 0)
{
    auto slot = uint32(member.index + 1);
    auto const& profile = Training::Profiles<Size>(Root)[member.index];
    std::ostringstream out;
    out << "{\"schema_version\":1,\"event\":\"" << event << "\",\"serial\":" << serial << ",\"slot\":" << slot
        << ",\"cohort\":" << (serial % 1000000u - 1) / 3 << ",\"arm\":" << arm << ",\"guid\":" << p->GetGUID().GetRawValue()
        << ",\"elapsed_ms\":" << state.elapsed << ",\"layout\":" << state.layout << ",\"map\":" << p->GetMapId()
        << ",\"phase\":" << p->GetPhaseMask() << ",\"level\":" << unsigned(p->GetLevel())
        << ",\"build\":\"" << profile.build << '"'
        << ",\"form\":" << unsigned(p->GetShapeshiftForm()) << ",\"expected_form\":" << unsigned(ExpectedForm(p))
        << ",\"mismatch\":" << mismatch << ",\"plan_seed\":" << seed << ",\"native_rng\":\"uncontrolled\""
        << ",\"deferred_decision\":" << DeferredDecision()
        << ",\"combat_state\":[" << p->GetLastPotionId() << ',' << state.fieldRetreat << ','
        << state.fieldWithdrawal << ',' << state.addReleased << ',' << p->getAttackers().size() << ']'
        << ",\"stats\":[" << p->GetArmor() << ',' << p->GetStat(STAT_STRENGTH) << ',' << p->GetStat(STAT_AGILITY)
        << ',' << p->GetStat(STAT_STAMINA) << ',' << p->GetStat(STAT_INTELLECT) << ',' << p->GetStat(STAT_SPIRIT)
        << ',' << unsigned(p->GetActiveSpec()) << ']'
        << ",\"preparation\":[" << MassFieldTreatment(state.series) << ',' << MassEliteHero(state.series) << ']'
        << ",\"position\":";
    PositionOf(out, p->GetPosition());
    out << ",\"resources\":";
    ResourcesOf(out, p);
    out << ",\"auras\":";
    AurasOf(out, p);
    out << ",\"items\":";
    ItemsOf(out, p);
    out << ",\"abilities\":";
    AbilitiesOf(out, p);
    out << ",\"opponents\":";
    OpponentsOf(out, p, state);
    out << ",\"patrols\":";
    PatrolsOf(out, p, state);
    if (!mismatch && DeferredDecision())
        DecisionContext::Write(out, p, member, state);
    out << "}\n";
    std::ofstream file(std::string(Root) + "field-match-" + std::to_string(slot) + ".jsonl", std::ios::app);
    file << out.str();
    file.close();
    if (!file)
        Record(p, "mass_match_snapshot_failed", serial, arm, mismatch, MassGuid(state), 0, nullptr, "mass");
}

inline bool VerifyPull(Player* p, Member const& member, MassPractice const& state,
                       std::array<TempSummon*, 3> const& units, uint32 initial, uint32 seed)
{
    uint32 mismatch = HeroMismatch(p, state);
    for (uint32 i = 0; i < initial; ++i)
    {
        auto* npc = units[i];
        if (npc->IsInCombat() || npc->GetHealth() != npc->GetMaxHealth()
            || npc->GetExactDist(state.positions[i]) > .05f || !p->IsWithinLOSInMap(npc))
            mismatch |= InitialOpponent;
    }
    if (mismatch)
    {
        uint32 const order = state.order + 1;
        Save(p, member, state, "rejected", uint32(member.index + 1) * 1000000 + order,
            MassArm(member, order), seed, mismatch);
    }
    return mismatch == 0;
}

inline void Checkpoint(Player* p, Member const& member, MassPractice const& state)
{
    auto seed = MassHash((state.order - 1) / 3 ^ MassHash(uint32(member.index) + 1));
    Save(p, member, state, "critical", state.serial, state.arm, seed);
}
}
