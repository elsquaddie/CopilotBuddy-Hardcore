#pragma once
#include "Hardcore.h"
#include "StatsWeightCalculator.h"
#include <algorithm>
#include <array>

namespace BuddyHardcore
{
// Gear actions may move both weapons and may be rejected by the core.
// Only changed slots are reported, including a displaced off-hand item.
class EquipmentChange
{
public:
    explicit EquipmentChange(Player* player) : p(Find(player) ? player : nullptr)
    {
        if (!p)
            return;
        for (uint8 slot = EQUIPMENT_SLOT_START; slot < INVENTORY_SLOT_BAG_END; ++slot)
            previous[slot] = At(slot);
        free = p->GetFreeInventorySpace();
    }

    ~EquipmentChange()
    {
        if (!p)
            return;
        auto remaining = p->GetFreeInventorySpace();
        for (uint8 slot = INVENTORY_SLOT_BAG_START; slot < INVENTORY_SLOT_BAG_END; ++slot)
            if (auto bag = At(slot); bag.guid != previous[slot].guid && remaining > free)
                Record(p, "bag_equipped", bag.entry, free, remaining);
        for (uint8 slot = EQUIPMENT_SLOT_START; slot < EQUIPMENT_SLOT_END; ++slot)
        {
            auto after = At(slot);
            auto const& before = previous[slot];
            if (after.guid == before.guid)
                continue;
            Record(p, "equipment_changed", slot, before.entry, after.entry);
            StatsWeightCalculator calculator(p);
            calculator.SetItemSetBonus(false);
            calculator.SetOverflowPenalty(false);
            Record(p, "equipment_score_x100", slot, Score(calculator, before), Score(calculator, after));
        }
    }

private:
    struct Equipped
    {
        ObjectGuid guid;
        uint32 entry = 0;
        int32 property = 0;
    };

    Equipped At(uint8 slot) const
    {
        if (auto const* item = p->GetItemByPos(INVENTORY_SLOT_BAG_0, slot))
            return {item->GetGUID(), item->GetEntry(), item->GetItemRandomPropertyId()};
        return {};
    }

    static uint32 Score(StatsWeightCalculator& calculator, Equipped const& item)
    {
        if (!item.entry)
            return 0;
        return uint32(std::max(0.f, calculator.CalculateItem(item.entry, item.property)) * 100.f);
    }

    Player* p;
    std::array<Equipped, INVENTORY_SLOT_BAG_END> previous{};
    uint32 free = 0;
};
}
