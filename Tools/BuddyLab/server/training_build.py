"""Specialize the private hardcore overlay for repeatable training."""
from pathlib import Path

from hardcore_patch import change, write_if_changed


TRAINING = Path(__file__).resolve().parent / 'training'
MEMBER_GUARD = '    if (BuddyHardcore::Find(bot)) return;\n'
FACTORY = 'Bot/Factory/PlayerbotFactory.cpp'
MAINTENANCE = 'Ai/Base/Actions/AutoMaintenanceOnLevelupAction.cpp'
MANAGER = 'Bot/RandomPlayerbotMgr.cpp'
SCRIPT = 'Script/Playerbots.cpp'
MOVEMENT = 'Ai/Base/Actions/MovementActions.cpp'


def write_training_headers(output):
    for path in TRAINING.glob('*.h'):
        write_if_changed(output / path.name, path.read_text())
    path = output / 'Hardcore.h'
    original = (TRAINING.parent / 'hardcore/Hardcore.h').read_text()
    text = change(original, '/opt/buddylab/playerbots/runtime/core/hardcore/',
                  '/opt/buddylab/druid-training/core/hardcore/')
    text = change(text, 'unsigned Goal = 30;', 'unsigned Goal = 31;')
    text = change(text, 'size_t Size = 10;', 'size_t Size = 25;')
    text = change(text, '#include <string>',
                  '#include <string>\n#include <span>\n#include "DuelProfile.h"\n#include "TrainingProfile.h"')
    text = change(text, '    std::array<Member, Size> slots;\n    Roster()', '''    std::array<Member, Size> storage;
    std::span<Member> slots;
    Roster() : slots(storage.data(), Training::Profiles<Size>(Root).size())''')
    text = change(text, '            slot.retired = std::ifstream(Retired(slot.guid)).good();\n        }', '''            slot.retired = std::ifstream(Retired(slot.guid)).good();
        }
        std::string extra;
        if (input >> extra)
            throw std::runtime_error("Extra training roster entry");''')
    text = change(text, '    bool completed = false;', '''    bool completed = false;
    bool rotationFailed = false;
    uint32 rotationFailures = 0;
    std::time_t pendingUntil = 0;
    struct RoundExit { uint32 fights, kills, elapsed, exhaustion, idle; } roundExit{};
    std::atomic<bool> roundEnded{false};
    std::atomic<bool> setupFailed{false};''')
    text = change(text, '            slot.retired =', '''            slot.roundEnded = std::ifstream(Training::RoundPath(Root, id)).good();
            std::ifstream blocked(Training::BlockedPath(Root, id));
            std::string reason;
            // Only a clean, uncommitted creation failure may be retried on restart.
            // Never retry an ambiguous pending replacement or invalid setup.
            slot.rotationFailed = blocked.good();
            if (std::getline(blocked, reason) && reason == "creation failed"
                && (slot.roundEnded || std::ifstream(Retired(id)).good()))
                slot.rotationFailed = false;
            slot.retired =''')
    text = change(text, '    out <<', '''    auto* slot = Find(p);
    auto const& profile = Training::Profiles<Size>(Root).at(slot->index);
    out <<''')
    text = change(text, 'uint32 after = 0)\n{',
                  'uint32 after = 0, uint64 targetGuid = 0, uint32 hostiles = 0,\n'
                  '                   Training::AbilitySnapshot const* abilities = nullptr, char const* controlSource = nullptr)\n{')
    text = change(text, '        << ",\\\"hp\\\":"', r'''        << ",\"slot\":" << slot->index + 1
        << ",\"build\":\"" << (p->getClass() == CLASS_MAGE ? "mage-duel" : profile.build.c_str())
        << "\",\"role\":\"" << (p->getClass() == CLASS_MAGE ? "caster" : Training::RoleName(profile.role)) << "\""
        << ",\"max_hp\":" << p->GetMaxHealth() << ",\"mana\":" << p->GetPower(POWER_MANA)
        << ",\"max_mana\":" << p->GetMaxPower(POWER_MANA)
        << ",\"form\":" << unsigned(p->GetShapeshiftForm())
        << ",\"hp\":"''')
    text = change(text, r'''        << ",\"z\":" << p->GetPositionZ() << "}\n" << std::flush;''', r'''
        << ",\"z\":" << p->GetPositionZ();
    if (targetGuid)
        out << ",\"target_guid\":" << targetGuid << ",\"hostiles\":" << hostiles;
    if (controlSource)
        out << ",\"control_source\":\"" << controlSource << "\"";
    if (abilities)
    {
        out << ",\"abilities\":{";
        for (size_t i = 0; i < Training::Abilities.size(); ++i)
            out << (i ? ",\"" : "\"") << Training::Abilities[i].key << "\":" << (*abilities)[i];
        out << '}';
    }
    out << "}\n" << std::flush;'''.lstrip('\n'))
    write_if_changed(path, text)
    # Observe the exact training-only dispatch, leaving the campaign overlay unchanged.
    movement = (TRAINING.parent / 'hardcore/Retreat.h').read_text()
    movement = change(movement, 'namespace BuddyHardcore\n{',
                      'namespace BuddyHardcore\n{\nvoid TrainingMove(Player*, Position const&, bool);')
    redirect = 'inline bool Redirect(Player* p, Trail& t, bool escape, float heading)'
    movement = change(movement, redirect,
                      'inline void TrainingExit(Player*, Trail&, Neighbors const&, Route&, float&);\n' + redirect)
    progress = '            if (proposed >= t.farthestExit + 2.f && !best.adds)'
    movement = change(movement, progress,
                      '            TrainingExit(p, t, near, best, proposed);\n' + progress)
    call = '    p->GetMotionMaster()->MoveSplinePath(&best.points);'
    tail = '\n    Record(p, escape ?'
    movement = change(movement, call + tail,
                      '    if (escape) TrainingMove(p, best.end, false);\n' + call +
                      '\n    if (escape) TrainingMove(p, best.end, true);' + tail)
    write_if_changed(output / 'Retreat.h', movement)
    path = output / 'Rotation.h'
    original = (TRAINING.parent / 'hardcore/Rotation.h').read_text()
    text = change(original, '        if (AccountMgr::GetCharactersCount(account) < 10)', '''        auto usedBySlot = [account](Member const& member) {
            return sCharacterCache->GetCharacterAccountIdByGuid(ObjectGuid::Create<HighGuid::Player>(member.guid.load())) == account
                || (member.pending && sCharacterCache->GetCharacterAccountIdByGuid(ObjectGuid::Create<HighGuid::Player>(member.pending)) == account);
        };
        auto slots = Cohort().slots;
        if (std::none_of(slots.begin(), slots.end(), usedBySlot) && AccountMgr::GetCharactersCount(account) < 10)''')
    text = change(text, '    std::string path =', (TRAINING / 'PlaceAttempt.inc').read_text() + '\n    std::string path =')
    text = change(text, '    slot.retired = false;', '''    slot.retired = false;
    slot.roundEnded = false;
    slot.rotationFailures = 0;
    slot.pendingUntil = 0;''')
    write_if_changed(path, text)


def factory(text):
    for name in ('InitClassSpells()', 'InitAvailableSpells()'):
        start = 'void PlayerbotFactory::' + name + '\n{\n'
        text = change(text, start + MEMBER_GUARD, start)
    return text


def player_script(text):
    text = change(text, '#include "Workshop.h"', '''#include "Training.h"
#include "UnitScript.h"

namespace BuddyHardcore
{
bool TrainingSuppressFlee(Player* player)
{
    return player && (player->getClass() == CLASS_MAGE ? DuelSuppressFlee(player) : MassSuppressFlee(player));
}

#include "BHealingAudit.h"

class TrainingDeaths final : public UnitScript
{
public:
    TrainingDeaths() : UnitScript("buddylab_training_deaths", true, {UNITHOOK_ON_UNIT_DEATH, UNITHOOK_ON_DAMAGE, UNITHOOK_ON_HEAL, UNITHOOK_MODIFY_HEAL_RECEIVED, UNITHOOK_MODIFY_SPELL_DAMAGE_TAKEN}) { }

    void OnDamage(Unit* attacker, Unit* victim, uint32& damage) override
    {
        TraceV2::Damage(attacker, victim, damage);
    }

    void ModifySpellDamageTaken(Unit* target, Unit* attacker, int32& damage, SpellInfo const* info) override
    {
        BPosition::NaturalHit(target, attacker, damage, info);
    }

    void ModifyHealReceived(Unit* target, Unit* healer, uint32& health, SpellInfo const* spell) override
    {
        if (!BHealing::Self(target, healer) || !BattleMode::Enabled()) return;
        if (auto* p = healer->ToPlayer())
            if (auto* m = Find(p))
            {
                auto& trial = Local<PairedTrial::Opening>(*m);
                trial.healSource = spell ? spell->Id : 0;
                trial.rawHealth = health;
            }
    }

    void OnHeal(Unit* healer, Unit* receiver, uint32& gain) override
    {
        if (BHealing::Self(receiver, healer))
            if (auto* p = healer->ToPlayer())
                if (auto* m = Find(p))
                    PairedTrial::Healing(p, *m, gain);
    }

    void OnUnitDeath(Unit* victim, Unit* killer) override
    {
        auto* player = victim->ToPlayer();
        auto* member = Find(player);
        if (!member)
            return;
        auto* creature = killer ? killer->ToCreature() : nullptr;
        if (player->getClass() == CLASS_MAGE)
        {
            if (creature)
                DuelKiller(player, *member, creature);
            DuelDeath(player, *member);
        }
        else
            MassDeath(player, *member, creature);
    }
};
}''')
    text = change(text, 'void AddPlayerbotsScripts()\n{',
                  '''void AddPlayerbotsScripts()
{
    new BuddyHardcore::PracticeSpells();
    new BuddyHardcore::BHealingCosts();
    new BuddyHardcore::TrainingDeaths();''')
    text = change(text, 'BuddyHardcore::Tick(player, botAI, *member, diff)',
                  'BuddyHardcore::TrainingTick(player, botAI, *member, diff)')
    text = change(text, '        if (auto* member = BuddyHardcore::Find(player))\n            BuddyHardcore::Retire(player, *member);',
                  '''        if (auto* member = BuddyHardcore::Find(player))
        {
            if (player->getClass() != CLASS_MAGE)
                BuddyHardcore::EndPracticeControl(player, *member, BuddyHardcore::ControlOutcome::Death);
            BuddyHardcore::Retire(player, *member);
        }''')
    marker = '    void OnPlayerBeforeLogout(Player* player) override\n    {'
    text = change(text, marker, marker + '''
        if (auto* member = BuddyHardcore::Find(player))
        {
            if (player->getClass() == CLASS_MAGE)
                BuddyHardcore::DuelLogout(player, *member);
            else
            {
                BuddyHardcore::MassLogout(player, *member);
                BuddyHardcore::EndPracticeControl(player, *member, BuddyHardcore::ControlOutcome::Interrupted);
            }
        }''')
    marker = '    void OnPlayerGiveXP(Player* player, uint32& amount, Unit* /*victim*/, uint8 /*xpSource*/) override\n    {'
    text = change(text, marker, marker + '''
        if (BuddyHardcore::Find(player))
        {
            amount = 0;
            return;
        }''')
    return change(text, '        if (killed && BuddyHardcore::Find(player))\n            BuddyHardcore::Record(player, "kill", killed->GetEntry());',
                  '''        if (auto* slot = BuddyHardcore::Find(player); killed && slot)
        {
            BuddyHardcore::Record(player, "kill", killed->GetEntry());
            if (player->getClass() == CLASS_MAGE)
                BuddyHardcore::DuelKill(player, *slot, killed);
            else
            {
                BuddyHardcore::MassKill(player, *slot, killed);
                BuddyHardcore::CountPracticeKill(*slot, killed);
            }
        }''')


def maintenance(text):
    return change(text, '    AutoPickTalents();\n    if (BuddyHardcore::Find(bot)) return true;',
                  '    if (BuddyHardcore::Find(bot)) return true;\n    AutoPickTalents();')


def scheduler(text):
    text = change(text, 'slot->retired || slot->completed', 'slot->retired || slot->completed || slot->roundEnded || slot->setupFailed || slot->rotationFailed')
    before = '    // Called on the world thread before RandomPlayerbotMgr copies currentBots.\n'
    start = text.index(before)
    end = text.index('\n}', start)
    return text[:start] + (TRAINING / 'RotateTraining.inc').read_text().rstrip() + text[end:]


def duel_movement(text):
    signatures = ('bool MovementAction::Flee(Unit* target)', 'bool FleeAction::isUseful()',
                  'bool FleeAction::Execute(Event /*event*/)')
    for signature in signatures:
        marker = signature + '\n{\n'
        text = change(text, marker, marker + '    if (BuddyHardcore::TrainingSuppressFlee(bot))\n        return false;\n')
    return 'class Player;\nnamespace BuddyHardcore { bool TrainingSuppressFlee(Player*); }\n' + text


def specialize(units, module, output):
    write_training_headers(output)
    transforms = {FACTORY: factory, MAINTENANCE: maintenance, MANAGER: scheduler, SCRIPT: player_script}
    units = [(src, transforms.get(src.relative_to(module).as_posix(), str)(body))
             for src, body in units]
    src = module / 'Bot/Factory/RandomPlayerbotFactory.cpp'
    original = src.read_text()
    start = '        // skip disabled with config races'
    races = '''        if ((cls == CLASS_DRUID && race != RACE_TAUREN) || (duelMage && race != RACE_TROLL))
            continue;
'''
    text = change(original, start, races + start)
    # Upstream includes every historical replacement account in its count.
    # This lab has no AddClass pool and the rotating roster owns replacements.
    # Never auto-fill thousands of past slots during a replay.
    text = change(text, 'uint32 totalAccountCount = CalculateTotalAccountCount();',
                  '''uint32 totalAccountCount = CalculateTotalAccountCount();
    if (!sPlayerbotAIConfig.AddClassAccountPoolSize && sPlayerbotAIConfig.MaxRandomBots)
        totalAccountCount = std::min<uint32>(totalAccountCount, sPlayerbotAIConfig.MaxRandomBots);''')
    text = change(text, 'const bool alliance = static_cast<bool>(urand(0, 1));',
                  '''const bool duelMage = cls == CLASS_MAGE && BuddyHardcore::Training::DuelSlot(BuddyHardcore::Root, 4);
    const bool alliance = cls != CLASS_DRUID && !duelMage && static_cast<bool>(urand(0, 1));''')
    # Movement is already part of the campaign overlay. Do not append a
    # second translation unit or let loot detours change a controlled trial.
    units = [(path, duel_movement(path.read_text()) if path == module / MOVEMENT else body)
             for path, body in units]
    return [*units, (src, '#include "Hardcore.h"\n' + text)]
