#pragma once
#include "Hardcore.h"
#include "AccountMgr.h"
#include "CharacterCache.h"
#include "DatabaseEnv.h"
#include "PlayerbotAIConfig.h"
#include "RandomPlayerbotFactory.h"
#include "WorldSession.h"
#include <cstdio>
#include <random>

namespace BuddyHardcore
{
// Use the core's ordinary character creation path. These accounts exist
// exclusively in the loopback Playerbots realm. Never reuse a dead GUID.
inline uint32 Nursery(bool* provisioning)
{
    static uint32 number = 0;
    for (;; ++number)
    {
        auto name = std::string("LABPBHC") + std::to_string(number);
        uint32 account = AccountMgr::GetId(name);
        if (!account)
        {
            std::random_device entropy;
            std::string secret;
            for (int i = 0; i < 16; ++i)
                secret += "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"[entropy() % 36];
            if (sAccountMgr->CreateAccount(name, secret) != AOR_OK)
                return 0;
            // AccountMgr queues part of its work. Check again next tick.
            if (provisioning)
                *provisioning = true;
            return 0;
        }
        if (AccountMgr::GetCharactersCount(account) < 10)
            return account;
    }
}

inline uint32 NewAttempt(uint8 cls, bool* provisioning = nullptr)
{
    uint32 account = Nursery(provisioning);
    if (!account || !cls || cls == CLASS_DEATH_KNIGHT)
        return 0;
    WorldSession session(account, "", 0x0, nullptr, SEC_PLAYER, EXPANSION_WRATH_OF_THE_LICH_KING,
                         time_t(0), LOCALE_enUS, 0, false, false, 0);
    std::unordered_map<RandomPlayerbotFactory::NameRaceAndGender, std::vector<std::string>> names;
    std::unique_ptr<Player> player(RandomPlayerbotFactory().CreateRandomBot(&session, cls, names));
    if (!player)
        return 0;
    uint32 id = player->GetGUID().GetCounter();
    player->SaveToDB(true, false);
    sCharacterCache->AddCharacterCacheEntry(player->GetGUID(), account, player->GetName(),
        player->getGender(), player->getRace(), player->getClass(), player->GetLevel());
    player->CleanupsBeforeDelete();
    return id;
}

inline bool ConfirmAttempt(Member& slot)
{
    // Do not log in or replace the roster until asynchronous creation committed.
    uint32 id = slot.pending;
    if (!id || !CharacterDatabase.Query(
        "SELECT guid FROM characters WHERE guid={} AND level=1 AND xp=0 AND totaltime=0 "
        "AND money=0 AND online=0 AND health>0 AND death_expire_time=0", id))
        return false;
    std::string path = std::string(Root) + "roster";
    std::ofstream output(path + ".next");
    for (auto const& member : Cohort().slots)
        output << (&member == &slot ? id : member.guid.load()) << '\n';
    output.close();
    if (!output || std::rename((path + ".next").c_str(), path.c_str()) != 0)
        return false;
    uint32 previous = slot.guid;
    slot.guid = id;
    slot.pending = 0;
    slot.retry = 0;
    slot.retired = false;
    std::ofstream(std::string(Root) + "attempts.tsv", std::ios::app)
        << std::time(nullptr) << '\t' << slot.index + 1 << '\t' << previous << '\t' << id << '\n';
    return true;
}
}
