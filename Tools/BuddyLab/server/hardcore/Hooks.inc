    void OnPlayerKilledByCreature(Creature* killer, Player* player) override
    {
        if (killer && BuddyHardcore::Find(player))
            BuddyHardcore::Record(player, "killer", killer->GetEntry(), killer->GetLevel());
    }

    void OnPlayerJustDied(Player* player) override
    {
        if (auto* member = BuddyHardcore::Find(player))
            BuddyHardcore::Retire(player, *member);
    }

    bool OnPlayerCanResurrect(Player* player) override
    {
        if (!BuddyHardcore::Find(player))
            return true;
        BuddyHardcore::Record(player, "revive_blocked");
        return false;
    }

    void OnPlayerLevelChanged(Player* player, uint8 oldLevel) override
    {
        if (BuddyHardcore::Find(player))
            BuddyHardcore::Record(player, "level", 0, oldLevel, player->GetLevel());
    }

    void OnPlayerUpdateSkill(Player* player, uint32 id, uint32 value, uint32, uint32, uint32 next) override
    {
        if (next > value && IsProfessionSkill(id) && BuddyHardcore::Find(player))
            BuddyHardcore::Record(player, "skill", id, value, next);
    }

    void OnPlayerCreateItem(Player* player, Item* item, uint32 count) override
    {
        if (item && count && BuddyHardcore::Find(player))
            BuddyHardcore::Record(player, "created", item->GetEntry(), 0, count);
    }

    void OnPlayerLootItem(Player* player, Item* item, uint32 count, ObjectGuid source) override
    {
        if (item && count && BuddyHardcore::Find(player))
        {
            BuddyHardcore::Record(player, "loot", item->GetEntry(), source.GetEntry(), count);
            if (source.IsGameObject())
                BuddyHardcore::Record(player, "loot_object_item", source.GetEntry(), item->GetEntry(), count);
            else if (source.IsCreature())
                BuddyHardcore::Record(player, "loot_creature_item", source.GetEntry(), item->GetEntry(), count);
        }
    }

    void OnPlayerQuestAccept(Player* player, Quest const* quest) override
    {
        if (quest && BuddyHardcore::Find(player))
            BuddyHardcore::Record(player, "accepted", quest->GetQuestId());
    }

    void OnPlayerCompleteQuest(Player* player, Quest const* quest) override
    {
        if (quest && BuddyHardcore::Find(player))
            BuddyHardcore::Record(player, "rewarded", quest->GetQuestId());
    }
