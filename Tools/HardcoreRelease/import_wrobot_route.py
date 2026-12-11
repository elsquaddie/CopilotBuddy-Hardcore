"""Port declarative Tauren route data from EasyQuest XML to the Buddy catalog."""
import argparse
import math
import re
from pathlib import Path
import xml.etree.ElementTree as ET

from package import CIRCLE_ZONES, ROOT, circle_route


OUTPUT = ROOT / "Hardcore Profiles/Tauren-WRobot-1-30.xml"
PHASES = {"ObjectManager.Me.Level < 13", "ObjectManager.Me.Level >= 13 && ObjectManager.Me.Level < 30"}
ZONE_LEVEL_FLOORS = {"17": 13, "400": 25}
# EasyQuest grind records carry coordinates and levels but do not encode the zone.
GRIND_ZONES = {
    "Grind 6": 215, "Grind 7": 215, "Grind 11": 215, "Grind 12": 215,
    "grindto14": 17, "Grind1518": 17, "Grind1825": 17, "grind2530": 400,
}


def coordinates(node):
    point = {axis: node.attrib[axis] for axis in "XYZ"}
    if not all(math.isfinite(float(n)) for n in point.values()):
        raise ValueError(f"Invalid coordinates: {point}")
    return point


def route_steps(source):
    blocks = []
    for index, step in enumerate(source.findall("QuestsSorted/QuestsSorted"), 1):
        action, name = step.get("Action"), step.get("NameClass")
        if action in ("If", "While"):
            blocks.append((action, not blocks and action == "If" and name in PHASES))
        elif action in ("EndIf", "EndWhile"):
            if not blocks or blocks.pop()[0] != action[3:]:
                raise ValueError(f"Unbalanced EasyQuest block at step {index}")
        elif action == "Else":
            if not blocks or blocks[-1][0] != "If":
                raise ValueError(f"Unexpected Else at step {index}")
            blocks[-1] = ("If", False)
        elif action in ("PickUp", "Pulse", "TurnIn") and all(allowed for _, allowed in blocks):
            yield index, action, name
    if blocks:
        raise ValueError("Unclosed EasyQuest block")


def add_objective_points(quest, definition):
    mobs = {e.text for e in definition.findall("QuestClass/EntryTarget/int")}
    objects = {e.text for e in definition.findall("QuestClass/EntryIdObjects/int")}
    for objective in quest.findall("Objective"):
        sources = objective.find("CollectFrom")
        match = objective.get("MobId") in mobs or objective.get("ObjectId") in objects
        if sources is not None:
            match |= any(s.get("Id") in (mobs if s.tag == "Mob" else objects)
                         for s in sources if s.tag in ("Mob", "GameObject"))
        if not match:
            continue
        points = [coordinates(p) for p in definition.findall("QuestClass/HotSpots/Vector3")]
        if not points:
            continue
        hotspots = objective.find("Hotspots")
        if hotspots is None:
            hotspots = ET.SubElement(objective, "Hotspots")
        existing = {tuple(coordinates(p).values()) for p in hotspots.findall("Hotspot")}
        for point in points:
            if tuple(point.values()) not in existing:
                ET.SubElement(hotspots, "Hotspot", point)
                existing.add(tuple(point.values()))


def convert(source, catalog):
    if source.tag != "EasyQuestProfile":
        raise ValueError("Expected an EasyQuestProfile")
    root = ET.fromstring(circle_route(catalog, CIRCLE_ZONES | {"400"}))
    root.find("Name").text = "Tauren Hardcore - WRobot route (1-30)"
    definitions = {re.sub(r"[^a-zA-Z0-9]", "", q.findtext("Name", "")): q
                   for q in source.findall("EasyQuests/EasyQuest")}
    order = root.find("QuestOrder")
    pickups = {p.get("QuestId"): p for p in order.findall("PickUp")}
    for pickup in pickups.values():
        # Fallback catalog quests follow the same travel phases as ranked quests.
        required = max(int(pickup.attrib["HardcoreRequiredLevel"]),
                       ZONE_LEVEL_FLOORS.get(pickup.get("HardcoreZone"), 1),
                       ZONE_LEVEL_FLOORS.get(pickup.get("HardcoreTurnInZone"), 1))
        pickup.set("HardcoreRequiredLevel", str(required))
    returns = {p.get("QuestId"): p for p in order.findall("TurnIn")}
    quests = {q.get("Id"): q for q in root.findall("Quest")}
    routed = set()
    for index, action, name in route_steps(source):
        definition = definitions[name]
        if definition.findtext("WoWClass") not in ("None", "Druid"):
            continue
        quest_id = definition.findtext("QuestId/int")
        if action == "Pulse" and definition.findtext("QuestClass/IsGrinderNotQuest") == "true":
            zone = str(GRIND_ZONES[definition.findtext("Name")])
            area = ET.SubElement(root, "HardcoreGrindArea", Map="1", Zone=zone,
                                 MinLevel=str(max(ZONE_LEVEL_FLOORS.get(zone, 1), int(definition.findtext("MinLevel")))),
                                 MaxLevel=definition.findtext("MaxLevel"))
            for p in definition.findall("QuestClass/HotSpots/Vector3"):
                ET.SubElement(area, "Point", coordinates(p))
        if quest_id not in pickups:
            continue
        routed.add(quest_id)
        if action == "PickUp":
            pickups[quest_id].attrib.setdefault("HardcorePickupOrder", str(index))
        elif action == "Pulse" and quest_id in quests:
            pickups[quest_id].attrib.setdefault("HardcoreWorkOrder", str(index))
            add_objective_points(quests[quest_id], definition)
    for npc in source.findall("NpcQuest/NPCQuest"):
        kind = "GameObject" if npc.get("GameObject") == "true" else "Npc"
        for tag, nodes, prefix in (("PickUpQuests", pickups, "Giver"), ("TurnInQuests", returns, "TurnIn")):
            for link in npc.findall(f"{tag}/int"):
                node = nodes.get(link.text)
                if link.text in routed and node is not None and node.get(prefix + "Type") == kind and node.get(prefix + "Id") == npc.get("Id"):
                    node.attrib.update(coordinates(npc.find("Position")))
    ET.indent(root, space="  ")
    return ET.tostring(root, encoding="utf-8", xml_declaration=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("--output", type=Path, default=OUTPUT)
    args = parser.parse_args()
    catalog = (ROOT / "Hardcore Profiles/Mulgore-catalog.xml").read_bytes()
    args.output.write_bytes(convert(ET.parse(args.source).getroot(), catalog))
