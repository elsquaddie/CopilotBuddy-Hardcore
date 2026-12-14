#pragma once

// Included inside BuddyHardcore, after the shared practice helpers.
enum class DuelArm : uint32 { Normal = 1, Stand = 2 };
enum class DuelOutcome : uint32 { Kill = 1, Death, Escape, Interrupted, Timeout, NoContact };

struct MageDuel
{
    enum class Phase { Fresh, Prepared, Active, Done };
    Phase phase = Phase::Fresh;
    DuelArm arm = DuelArm::Normal;
    uint32 sequence = 0, elapsed = 0, prepareAge = 0, separation = 0, cleanup = 0;
    uint32 enemyCounter = 0;
    ObjectGuid enemy;
    DuelOutcome outcome = DuelOutcome::Interrupted;
    bool contact = false, exactKiller = false, restoreChecked = false;
};

inline bool DuelSuppressFlee(Player* p)
{
    auto* member = p && p->getClass() == CLASS_MAGE ? Find(p) : nullptr;
    if (!member)
        return false;
    auto const& duel = Local<MageDuel>(*member);
    return duel.phase == MageDuel::Phase::Active && duel.arm == DuelArm::Stand;
}

inline std::string DuelMarker(Player* p)
{
    return std::string(Root) + "duel-bout-" + std::to_string(p->GetGUID().GetCounter());
}

inline bool SaveDuelMarker(Player* p, MageDuel const& duel, bool closed)
{
    auto file = DuelMarker(p);
    auto temporary = file + ".next";
    std::ofstream output(temporary);
    output << duel.sequence << ' ' << uint32(duel.arm) << ' ' << duel.enemyCounter << ' ' << closed
           << ' ' << uint32(duel.outcome) << ' ' << duel.elapsed << ' ' << duel.contact << '\n';
    output.close();
    return output && std::rename(temporary.c_str(), file.c_str()) == 0;
}

inline uint32 ReserveDuelSequence()
{
    static std::mutex lock;
    std::lock_guard<std::mutex> guard(lock);
    auto file = std::string(Root) + "duel-sequence";
    uint32 sequence = 0;
    std::ifstream(file) >> sequence;
    auto pending = file + ".next";
    std::ofstream output(pending);
    output << ++sequence << '\n';
    output.close();
    return output && std::rename(pending.c_str(), file.c_str()) == 0 ? sequence : 0;
}

inline bool NativeDuelTemplate(Training::DuelSpec const& profile)
{
    auto const* model = sObjectMgr->GetCreatureTemplate(profile.enemy);
    return model && model->rank == CREATURE_ELITE_NORMAL && model->minlevel <= profile.enemyLevel
        && model->maxlevel >= profile.enemyLevel && !model->npcflag && !model->VehicleId;
}

inline void StoreDuelCounts(Member& member, MageDuel const& duel)
{
    auto& practice = Local<Practice>(member);
    practice.fights = duel.contact || duel.outcome == DuelOutcome::Kill || duel.outcome == DuelOutcome::Death ? 1u : 0u;
    practice.kills = duel.outcome == DuelOutcome::Kill ? 1u : 0u;
}

inline void EndDuel(Player* p, Member& member, DuelOutcome outcome)
{
    auto& duel = Local<MageDuel>(member);
    if (duel.phase != MageDuel::Phase::Active)
        return;
    duel.phase = MageDuel::Phase::Done;
    duel.outcome = outcome;
    StoreDuelCounts(member, duel);
    if (!SaveDuelMarker(p, duel, true))
        Record(p, "duel_marker_failed", duel.sequence);
    Record(p, "duel_end", duel.sequence, uint32(outcome), duel.elapsed,
           duel.enemyCounter, p->GetPower(POWER_MANA), nullptr, "mage_duel");
}

inline void DuelKill(Player* p, Member& member, Creature const* killed)
{
    auto const& duel = Local<MageDuel>(member);
    if (killed && duel.enemy == killed->GetGUID())
        EndDuel(p, member, DuelOutcome::Kill);
}

inline void DuelKiller(Player* p, Member& member, Creature const* killer)
{
    if (!p || p->getClass() != CLASS_MAGE)
        return;
    auto& duel = Local<MageDuel>(member);
    duel.exactKiller = killer && duel.enemy == killer->GetGUID();
}

inline void DuelDeath(Player* p, Member& member)
{
    auto const& duel = Local<MageDuel>(member);
    EndDuel(p, member, duel.exactKiller ? DuelOutcome::Death : DuelOutcome::Interrupted);
}

inline void DuelLogout(Player* p, Member& member)
{
    EndDuel(p, member, DuelOutcome::Interrupted);
}

inline bool EquipDuelProfile(Player* p, std::vector<uint32> const& gear)
{
    for (uint8 slot = EQUIPMENT_SLOT_START; slot < EQUIPMENT_SLOT_END; ++slot)
    {
        auto* item = p->GetItemByPos(INVENTORY_SLOT_BAG_0, slot);
        if (!item)
            continue;
        ItemPosCountVec dest;
        if (p->CanStoreItem(NULL_BAG, NULL_SLOT, dest, item) != EQUIP_ERR_OK || dest.size() != 1)
            return false;
        p->SwapItem(item->GetPos(), dest.front().pos);
        if (p->GetItemByPos(INVENTORY_SLOT_BAG_0, slot))
            return false;
    }
    for (uint32 entry : gear)
    {
        uint16 dest = 0;
        if (p->CanEquipNewItem(NULL_SLOT, dest, entry, false) != EQUIP_ERR_OK || !p->EquipNewItem(dest, entry, true))
            return false;
    }
    return true;
}

inline bool PrepareDuel(Player* p, PlayerbotAI* ai, Member& member)
{
    auto const& profile = Training::Duel(Root);
    if (p->getRace() != RACE_TROLL || p->getClass() != CLASS_MAGE || p->GetLevel() != 1
        || !profile.level || !NativeDuelTemplate(profile) || p->GetMapId() != profile.map
        || p->GetExactDist(profile.x, profile.y, profile.z) > 5.f)
        return false;
    p->SetPlayerFlag(PLAYER_FLAGS_NO_XP_GAIN);
    p->GiveLevel(profile.level);
    p->InitStatsForLevel(true);
    p->InitTalentForLevel();
    for (auto id : profile.spells)
    {
        if (!sSpellMgr->GetSpellInfo(id))
            return false;
        p->learnSpell(id, false);
        if (!p->HasSpell(id))
            return false;
    }
    if (p->GetLevel() != profile.level || !EquipDuelProfile(p, profile.gear))
        return false;
    for (auto const& [id, requested] : profile.skills)
    {
        uint16 cap = p->GetPureMaxSkillValue(id);
        if (!cap)
        {
            Record(p, "duel_skill_unavailable", id, requested);
            return false;
        }
        uint16 value = std::min(requested, cap);
        p->SetSkill(id, p->GetSkillStep(id), value, cap);
        auto applied = p->GetPureSkillValue(id);
        Record(p, "duel_skill", id, applied, cap);
        if (applied != value)
            return false;
    }
    ConfigurePractice(p, ai, Training::Role::Caster);
    auto& practice = Local<Practice>(member);
    practice.state = Practice::State::Ready;
    practice.started = std::time(nullptr);
    p->SetFullHealth();
    p->SetPower(POWER_MANA, p->GetMaxPower(POWER_MANA));
    p->SaveToDB(false, false);
    Record(p, "duel_ready", p->GetLevel(), p->GetHealth(), p->GetPower(POWER_MANA));
    Record(p, "duel_defense", p->GetPureSkillValue(SKILL_DEFENSE), p->GetPureMaxSkillValue(SKILL_DEFENSE), p->GetArmor());
    return true;
}

inline std::optional<Position> FindDuelGround(Player* p)
{
    auto nearby = Watch(p, 65.f);
    if (RoundThreat(p, nearby) || !RoundExitClear(p, nearby, LocationOf(p)))
        return std::nullopt;
    auto start = LocationOf(p);
    PathGenerator ground(p);
    for (unsigned i = 0; i < 8; ++i)
    {
        float angle = p->GetOrientation() + i * .78539816f;
        auto end = start + G3D::Vector3(4.f * std::cos(angle), 4.f * std::sin(angle), 0.f);
        auto mid = (start + end) * .5f;
        if (!GroundEdge(p, ground, start, mid) || !GroundEdge(p, ground, mid, end)
            || !RoundExitClear(p, nearby, end) || Additional(p, nearby, {start, mid, end}))
            continue;
        return Position(end.x, end.y, end.z, angle + 3.14159265f);
    }
    return std::nullopt;
}

inline bool OtherDuelPlayer(Player* p, Position const& at, float radius)
{
    auto const& players = p->GetMap()->GetPlayers();
    for (auto it = players.begin(); it != players.end(); ++it)
        if (auto* live = it->GetSource(); live != p && live->IsInWorld() && live->GetExactDist(at) < radius)
            return true;
    return false;
}

inline std::optional<Position> FindDuelStaging(Player* p, Position const& arena)
{
    if (OtherDuelPlayer(p, arena, 50.f))
        return std::nullopt;
    auto nearby = Watch(p, 125.f);
    auto start = LocationOf(p);
    for (unsigned i = 0; i < 12; ++i)
    {
        float angle = p->GetOrientation() + i * .52359878f;
        float x = start.x + 62.f * std::cos(angle);
        float y = start.y + 62.f * std::sin(angle);
        float z = p->GetMap()->GetHeight(p->GetPhaseMask(), x, y, start.z + 8.f, true, 20.f);
        if (!std::isfinite(z) || std::abs(z - start.z) > 12.f || p->GetMap()->HasEnoughWater(p, x, y, z)
            || !RoundExitClear(p, nearby, {x, y, z}))
            continue;
        Position site(x, y, z, angle);
        if (!OtherDuelPlayer(p, site, 50.f))
            return site;
    }
    return std::nullopt;
}

inline TempSummon* SpawnDuelEnemy(Player* p, Position at)
{
    auto const& profile = Training::Duel(Root);
    if (!NativeDuelTemplate(profile))
        return nullptr;
    auto stage = FindDuelStaging(p, at);
    if (!stage)
        return nullptr;
    // Native rolls occur before the summon is returned and AI may react
    // immediately. Stage beyond aggro range and never erase a live fight.
    for (uint32 i = 0; i < 8; ++i)
    {
        auto* enemy = p->GetMap()->SummonCreature(profile.enemy, *stage, nullptr, 30000);
        if (!enemy)
            return nullptr;
        enemy->SetTempSummonType(TEMPSUMMON_TIMED_DESPAWN_OUT_OF_COMBAT);
        if (enemy->IsInCombat())
            return nullptr;
        if (enemy->GetLevel() == profile.enemyLevel && enemy->AI() && p->IsValidAttackTarget(enemy))
        {
            enemy->SetHomePosition(at);
            enemy->NearTeleportTo(at);
            return enemy;
        }
        enemy->UnSummon();
    }
    return nullptr;
}

inline void BeginDuel(Player* p, PlayerbotAI* ai, Member& member, MageDuel& duel, Creature* enemy)
{
    duel.sequence = ReserveDuelSequence();
    duel.arm = duel.sequence % 2 ? DuelArm::Normal : DuelArm::Stand;
    duel.enemy = enemy->GetGUID();
    duel.enemyCounter = duel.enemy.GetCounter();
    if (!duel.sequence || !SaveDuelMarker(p, duel, false))
    {
        enemy->DespawnOrUnsummon();
        duel.phase = MageDuel::Phase::Done;
        Record(p, "duel_marker_failed", duel.sequence);
        return;
    }
    duel.phase = MageDuel::Phase::Active;
    Local<Trail>(member) = Trail{};
    Record(p, "duel_begin", duel.sequence, uint32(duel.arm), p->GetHealth(),
           duel.enemyCounter, p->GetPower(POWER_MANA), nullptr, "mage_duel");
    Record(p, "duel_opponent", enemy->GetEntry(), enemy->GetLevel(), uint32(p->GetExactDist(enemy)),
           duel.enemyCounter, enemy->GetHealth(), nullptr, "mage_duel");
    enemy->AI()->AttackStart(p);
    PracticeAttack(ai).Pull(enemy);
}

inline bool IsolatedDuel(Player* p, Creature* enemy)
{
    auto otherAttacker = [enemy](Unit* attacker) { return attacker != enemy; };
    auto otherHunter = [p](Unit* attacker) { return attacker != p; };
    return std::none_of(p->getAttackers().begin(), p->getAttackers().end(), otherAttacker)
        && std::none_of(enemy->getAttackers().begin(), enemy->getAttackers().end(), otherHunter)
        && (!enemy->GetVictim() || enemy->GetVictim() == p);
}

inline bool AdvanceDuel(Player* p, PlayerbotAI* ai, Member& member, uint32 elapsed)
{
    auto& duel = Local<MageDuel>(member);
    auto& trail = Local<Trail>(member);
    duel.elapsed += elapsed;
    auto* enemy = p->GetMap()->GetCreature(duel.enemy);
    bool engaged = p->IsInCombat() || !p->getAttackers().empty();
    if (engaged)
        LabCombatStep(true);
    Protect(p, ai, member, elapsed, engaged);
    if (!enemy || !enemy->IsAlive() || !IsolatedDuel(p, enemy))
        EndDuel(p, member, DuelOutcome::Interrupted); // A kill requires the exact kill hook.
    else
    {
        duel.contact |= engaged && (p->getAttackers().count(enemy) || enemy->GetVictim() == p);
        if (duel.contact && !engaged)
        {
            duel.separation += elapsed;
            if (duel.separation >= 1500)
                EndDuel(p, member, p->GetExactDist(enemy) > 12.f
                    ? DuelOutcome::Escape : DuelOutcome::Interrupted);
        }
        else
            duel.separation = 0;
        if (duel.elapsed >= 90000 || (!duel.contact && duel.elapsed >= 8000))
            EndDuel(p, member, duel.contact ? DuelOutcome::Timeout : DuelOutcome::NoContact);
    }
    if (duel.phase != MageDuel::Phase::Active)
        return true;
    if (duel.arm == DuelArm::Normal)
        return TravelSafety(p, ai, member, elapsed, engaged || p->GetVictim());
    trail.Update(p, elapsed);
    return false; // The stock combat AI retains the fight in this arm.
}

inline bool FinishDuel(Player* p, PlayerbotAI* ai, Member& member, uint32 elapsed)
{
    auto& duel = Local<MageDuel>(member);
    auto* enemy = duel.enemy ? p->GetMap()->GetCreature(duel.enemy) : nullptr;
    if (enemy && enemy->IsAlive() && IsolatedDuel(p, enemy))
        enemy->DespawnOrUnsummon();
    bool engaged = p->IsInCombat() || !p->getAttackers().empty();
    Protect(p, ai, member, elapsed, engaged);
    if (engaged || !StableRoundGround(p) || RoundThreat(p, Watch(p, 60.f)))
        return TravelSafety(p, ai, member, elapsed, engaged || p->GetVictim());
    if (duel.cleanup == 0)
    {
        ClearPracticeTargets(p, ai);
        duel.cleanup = 1;
        return true;
    }
    return FinishRound(p, member, Local<Practice>(member), duel.elapsed / 1000);
}

inline bool DuelTick(Player* p, PlayerbotAI* ai, Member& member, uint32 elapsed)
{
    if (!p->IsInWorld() || p->IsBeingTeleported())
        return false;
    auto& duel = Local<MageDuel>(member);
    if (!duel.restoreChecked)
    {
        duel.restoreChecked = true;
        uint32 arm = 0, outcome = uint32(DuelOutcome::Interrupted);
        bool closed = false;
        std::ifstream marker(DuelMarker(p));
        if (marker >> duel.sequence >> arm >> duel.enemyCounter >> closed)
        {
            marker >> outcome >> duel.elapsed >> duel.contact;
            duel.arm = arm == uint32(DuelArm::Stand) ? DuelArm::Stand : DuelArm::Normal;
            duel.phase = closed ? MageDuel::Phase::Done : MageDuel::Phase::Active;
            if (closed)
            {
                duel.outcome = DuelOutcome(outcome);
                StoreDuelCounts(member, duel);
            }
            else
            {
                Record(p, "duel_restart_interrupted", duel.sequence, arm, duel.enemyCounter);
                EndDuel(p, member, DuelOutcome::Interrupted);
            }
        }
    }
    if (!Training::DuelSlot(Root, member.index))
    {
        EndDuel(p, member, DuelOutcome::Interrupted);
        duel.phase = MageDuel::Phase::Done;
    }
    if (duel.phase == MageDuel::Phase::Done)
        return FinishDuel(p, ai, member, elapsed);
    if (duel.phase == MageDuel::Phase::Active)
        return AdvanceDuel(p, ai, member, elapsed);
    if (!StableRoundGround(p))
        return FinishDuel(p, ai, member, elapsed);
    if (duel.phase == MageDuel::Phase::Fresh)
    {
        if (!PrepareDuel(p, ai, member))
        {
            duel.phase = MageDuel::Phase::Done;
            Record(p, "duel_setup_failed", p->GetLevel(), p->getRace(), p->GetMapId());
            return true;
        }
        duel.phase = MageDuel::Phase::Prepared;
    }
    duel.prepareAge += elapsed;
    if (duel.prepareAge >= 12000)
    {
        duel.phase = MageDuel::Phase::Done;
        Record(p, "duel_setup_failed", p->GetLevel(), 0, p->GetMapId());
        return true;
    }
    if (duel.prepareAge < 1000 || duel.prepareAge % 500 >= elapsed)
        return true;
    if (!p->isMoving() && p->GetHealth() == p->GetMaxHealth()
        && p->GetPower(POWER_MANA) == p->GetMaxPower(POWER_MANA))
        if (auto at = FindDuelGround(p))
            if (auto* enemy = SpawnDuelEnemy(p, *at))
                BeginDuel(p, ai, member, duel, enemy);
    return true;
}
