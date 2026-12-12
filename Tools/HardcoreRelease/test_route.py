"""Check the quest catalog shipped in the Windows build."""
import unittest
import xml.etree.ElementTree as ET

from package import circle_pickup, circle_route
from pathlib import Path

PROFILE = Path(__file__).resolve().parents[2] / "Hardcore Profiles/Mulgore-catalog.xml"


class RouteTest(unittest.TestCase):
    def test_imported_tauren_route(self):
        root = ET.parse(PROFILE.with_name("Tauren-WRobot-1-30.xml")).getroot()
        order = root.find("QuestOrder")
        self.assertEqual(order.get("HardcoreCatalog"), "true")
        pickups = {p.get("QuestId"): p for p in order.findall("PickUp")}
        for quest_id, pickup_order, work_order in (("747", "2", "4"), ("844", "93", "94"), ("869", "87", "96")):
            self.assertEqual(pickup_order, pickups[quest_id].get("HardcorePickupOrder"))
            self.assertEqual(work_order, pickups[quest_id].get("HardcoreWorkOrder"))
        self.assertLess(int(pickups["747"].attrib["HardcoreWorkOrder"]), int(pickups["750"].attrib["HardcoreWorkOrder"]))
        self.assertLess(int(pickups["844"].attrib["HardcoreWorkOrder"]), int(pickups["869"].attrib["HardcoreWorkOrder"]))
        self.assertNotIn("2985", pickups)  # shaman-only branch
        self.assertEqual("3094", pickups["3094"].get("QuestId"))
        hunt = root.find("Quest[@Id='747']")
        self.assertEqual({"4739", "4740"}, {o.get("ItemId") for o in hunt.findall("Objective")})
        for objective in hunt.findall("Objective"):
            self.assertIsNotNone(objective.find("CollectFrom/Mob[@Id='2955']"))
            self.assertTrue(objective.findall("Hotspots/Hotspot"))
        rite = root.find("Quest[@Id='771']")
        self.assertIsNotNone(rite.find("Objective[@ItemId='4809']/CollectFrom/GameObject[@Id='2912']"))
        self.assertIsNotNone(rite.find("Objective[@ItemId='4808']/CollectFrom/GameObject[@Id='2910']"))
        self.assertTrue(root.findall("HardcoreGrindArea[@Zone='215'][@MaxLevel='12']/Point"))
        self.assertTrue(root.findall("HardcoreGrindArea[@Zone='400'][@MaxLevel='29']/Point"))
        self.assertFalse(any(n.tag in {"RunCode", "RunLuaCode", "While", "UseTransport"} for n in root.iter()))

    def test_imported_tauren_zone_level_floors(self):
        root = ET.parse(PROFILE.with_name("Tauren-WRobot-1-30.xml"))
        pickups = {p.get("QuestId"): p for p in root.findall("QuestOrder/PickUp")}
        self.assertEqual("1", pickups["747"].get("HardcoreRequiredLevel"))
        self.assertEqual("13", pickups["844"].get("HardcoreRequiredLevel"))
        self.assertEqual("25", pickups["4542"].get("HardcoreRequiredLevel"))
        self.assertEqual("28", pickups["1104"].get("HardcoreRequiredLevel"))
        for pickup in pickups.values():
            endpoints = {pickup.get("HardcoreZone"), pickup.get("HardcoreTurnInZone")}
            for zone, level in (("17", 13), ("400", 25)):
                if zone in endpoints:
                    self.assertGreaterEqual(int(pickup.get("HardcoreRequiredLevel")), level)
        for area in root.findall("HardcoreGrindArea"):
            self.assertGreaterEqual(int(area.get("MinLevel")), {"215": 1, "17": 13, "400": 25}[area.get("Zone")])

    def test_tauren_progression(self):
        order = ET.parse(PROFILE).getroot().find("QuestOrder")
        pickups = {p.get("QuestId"): p for p in order.findall("PickUp")}
        self.assertEqual(len(pickups), len(order.findall("PickUp")))
        self.assertEqual(set(pickups), {p.get("QuestId") for p in order.findall("TurnIn")})
        self.assertEqual("215", pickups["747"].get("HardcoreZone"))
        self.assertIn("3094", pickups)  # Druid's Verdant Note
        self.assertNotIn("3091", pickups)  # Warrior's Simple Note
        self.assertIn("854", pickups)  # Journey to the Crossroads
        self.assertEqual("17", pickups["844"].get("HardcoreZone"))
        self.assertEqual("17", pickups["860"].get("HardcoreTurnInZone"))
        self.assertEqual("493", pickups["5922"].get("HardcoreTurnInZone"))  # Moonglade
        self.assertEqual({"0", "1", "530", "571"}, {p.get("HardcoreMap") for p in pickups.values()})
        zones = {int(p.get("HardcoreZone")) for p in pickups.values()}
        self.assertTrue({14, 215, 17, 148, 331, 33, 130, 85, 3483, 3521, 3537, 495, 210, 4395} <= zones)
        self.assertTrue(all(1 <= int(p.get("HardcoreMinLevel")) <= 80 for p in pickups.values()))
        self.assertNotIn(0, zones)
        self.assertTrue(all(int(p.get("HardcoreTurnInZone")) > 0 for p in pickups.values()))
        self.assertTrue(any(p.get("HardcoreZone") == "400" for p in pickups.values()))
        self.assertEqual({"4808", "4809"}, {n.get("ItemId") for n in order.findall("Objective[@QuestId='771']")})
        self.assertFalse(any(n.tag in {"If", "RunCode", "CustomBehavior", "UseTransport"} for n in order.iter()))

    def test_world_catalog_has_solo_work_at_expansion_entry_and_late_levels(self):
        order = ET.parse(PROFILE).getroot().find("QuestOrder")
        pickups = {pickup.get("QuestId"): pickup for pickup in order.findall("PickUp")}
        for quest, game_map, zone, level in (
            ("747", "1", "215", 1),
            ("10450", "530", "3483", 58),
            ("11182", "571", "495", 69),
            ("12818", "571", "67", 77),
        ):
            with self.subTest(quest=quest):
                pickup = pickups[quest]
                self.assertEqual(game_map, pickup.get("HardcoreMap"))
                self.assertEqual(zone, pickup.get("HardcoreZone"))
                self.assertLessEqual(max(int(pickup.get("HardcoreRequiredLevel")), int(pickup.get("HardcoreMinLevel"))), level)
                self.assertIn(pickup.get("HardcorePrevious"), (None, "0"))
                self.assertTrue(order.findall(f"Objective[@QuestId='{quest}']"))


    def test_circle_pickup_stops_before_level_thirty(self):
        pickup = ET.Element("PickUp", {
            "HardcoreMap": "1", "HardcoreTurnInMap": "1", "HardcoreZone": "17",
            "HardcoreTurnInZone": "17", "HardcoreMinLevel": "29", "HardcoreRequiredLevel": "29",
        })
        self.assertTrue(circle_pickup(pickup))
        pickup.set("HardcoreMinLevel", "30")
        self.assertFalse(circle_pickup(pickup))
        pickup.set("HardcoreMinLevel", "29")
        pickup.set("HardcoreRequiredLevel", "30")
        self.assertFalse(circle_pickup(pickup))

    def test_circle_mulgore_barrens(self):
        profile = ET.fromstring(circle_route(PROFILE.read_bytes()))
        self.assertEqual("1", profile.findtext("ContinentID"))
        order = profile.find("QuestOrder")
        pickups = {p.get("QuestId"): p for p in order.findall("PickUp")}
        self.assertTrue({"747", "752", "3094", "844", "854"} <= set(pickups))
        self.assertEqual(set(pickups), {q.get("QuestId") for q in order.findall("TurnIn")})
        self.assertTrue(all(node.get("QuestId") in pickups for node in order))
        self.assertTrue(all(p.get("HardcorePrevious") in pickups or
                            p.get("HardcorePrevious") in (None, "0") for p in pickups.values()))
        for p in pickups.values():
            self.assertEqual("1", p.get("HardcoreMap"))
            self.assertEqual("1", p.get("HardcoreTurnInMap"))
            self.assertIn(p.get("HardcoreZone"), {"215", "17", "1638"})
            self.assertIn(p.get("HardcoreTurnInZone"), {"215", "17", "1638"})
            self.assertLess(max(int(p.get("HardcoreRequiredLevel")), int(p.get("HardcoreMinLevel"))), 30)
        self.assertTrue(any(p.get("HardcoreZone") == "17" and int(p.get("HardcoreMinLevel")) >= 25
                            for p in pickups.values()))
        self.assertEqual({"4739", "4740"}, {o.get("ItemId") for o in order.findall("Objective[@QuestId='747']")})
        self.assertFalse(any(node.tag == "LoadProfile" for node in profile.iter()))


if __name__ == "__main__":
    unittest.main()
