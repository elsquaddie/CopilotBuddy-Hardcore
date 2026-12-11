"""Build the outdoor world quest catalog. Inputs and revisions are in docs/hardcore.md."""
import argparse
import csv
from collections import defaultdict
from contextlib import ExitStack
from pathlib import Path
from xml.etree import ElementTree as ET
from zipfile import ZipFile

from package import ROOT, SOURCE
from world_zones import WORLD_MAPS, WorldZones

PROFILE = ROOT / "Hardcore Profiles/Mulgore-catalog.xml"
def rows(directory, name):
    columns = []
    with (directory / (name + ".sql")).open(encoding="utf-8") as stream:
        for line in stream:
            if line.startswith("  " + chr(96)):
                columns.append(line.split(chr(96))[1])
            elif line.startswith("("):
                values = next(csv.reader([line.rstrip()[1:-2]], quotechar="'", escapechar=chr(92)))
                yield dict(zip(columns, values, strict=True))


def stock_nodes(archive):
    nodes = defaultdict(dict)
    for name in sorted(archive.namelist()):
        if not name.startswith(SOURCE + "Horde/") or not name.endswith(".xml"):
            continue
        root = ET.fromstring(archive.read(name))
        for node in root.findall("Quest"):
            if node.get("Id", "").isdigit():
                nodes[int(node.get("Id"))]["Quest"] = node
        for node in root.findall(".//QuestOrder//*"):
            if node.tag in {"PickUp", "TurnIn"} and node.get("QuestId", "").isdigit():
                nodes[int(node.get("QuestId"))].setdefault(node.tag, node)
    return nodes


def locations(directory, quests, terrain):
    points = defaultdict(list)
    for table, id_column, kind in [("creature", "id1", "Npc"), ("gameobject", "id", "Object")]:
        links = defaultdict(list)
        for relation, role in [("queststarter", "PickUp"), ("questender", "TurnIn")]:
            for row in rows(directory, table + "_" + relation):
                if int(row["quest"]) in quests:
                    links[row["id"]].append((int(row["quest"]), role))
        for row in rows(directory, table):
            entry, map_id = row[id_column], int(row["map"])
            if entry not in links or map_id not in WORLD_MAPS or not int(row["phaseMask"]) & 1:
                continue
            x, y, z = (row["position_" + axis] for axis in "xyz")
            zone = int(row["zoneId"]) or terrain.at(map_id, float(x), float(y), kind, entry)
            if zone:
                for key in links[entry]:
                    points[key].append((map_id, zone, kind, entry, x, y, z))
    return points


def endpoint(qid, title, role, stock, points, preferred):
    candidates = points.get((qid, role))
    if not candidates:
        return None
    prefix = "Giver" if role == "PickUp" else "TurnIn"
    known = stock.get(role)
    def rank(point):
        _, zone, kind, entry, x, y, z = point
        near = False
        if known is not None and known.get(prefix + "Id") == entry and all(known.get(a) for a in "XYZ"):
            near = sum((float(value) - float(known.get(axis)))**2 for axis, value in zip("XYZ", (x, y, z))) <= 120**2
        return near, zone == preferred
    map_id, zone, kind, entry, x, y, z = max(candidates, key=rank)
    return ET.Element(role, {"QuestId": str(qid), "QuestName": title, prefix + "Id": entry,
                      prefix + "Type": kind, "X": x, "Y": y, "Z": z}), map_id, zone


def objectives(quest, addon):
    # Event/cast credit and group quests need their own mechanics. Keep their
    # pickup and turn-in, and let the live completion flag enable the latter.
    if int(addon.get("SpecialFlags", 0)) & (2 | 32) or int(quest["SuggestedGroupNum"]) > 1 or int(quest["QuestInfoID"]) in (1, 41, 62, 81, 84, 85):
        return
    for i in range(1, 5):
        target = int(quest[f"RequiredNpcOrGo{i}"])
        if target:
            kind, key, count = ("KillMob", "MobId", "KillCount") if target > 0 else ("UseObject", "ObjectId", "UseCount")
            yield {"Type": kind, key: str(abs(target)), count: quest[f"RequiredNpcOrGoCount{i}"]}
    for i in range(1, 7):
        if int(quest[f"RequiredItemId{i}"]):
            yield {"Type": "CollectItem", "ItemId": quest[f"RequiredItemId{i}"], "CollectCount": quest[f"RequiredItemCount{i}"]}


def build(directory, data, library):
    with ZipFile(ROOT / "output.zip") as archive:
        stock = stock_nodes(archive)
    addons = {int(r["ID"]): r for r in rows(directory, "quest_template_addon")}
    quests = {}
    for q in rows(directory, "quest_template"):
        qid = int(q["ID"])
        races, classes = int(q["AllowableRaces"]), int(addons.get(qid, {}).get("AllowableClasses", 0))
        if (races and not races & 32) or (classes and not classes & 1024) or q["QuestType"] == "1" or int(q["MinLevel"]) > 80:
            continue
        quests[qid] = q
    with ExitStack() as files:
        points = locations(directory, quests, WorldZones(data, directory, library, files))
    root = ET.Element("HBProfile")
    for tag, value in [("Name", "Tauren Hardcore - World"), ("MinLevel", "1"), ("MaxLevel", "81"), ("ContinentID", "-1")]:
        ET.SubElement(root, tag).text = value
    order = ET.Element("QuestOrder", HardcoreCatalog="true")
    for qid, q in sorted(quests.items()):
        name = q["LogTitle"]
        start = endpoint(qid, name, "PickUp", stock[qid], points, int(q["QuestSortID"]))
        if start is None:
            continue
        pickup, map_id, zone = start
        end = endpoint(qid, name, "TurnIn", stock[qid], points, zone)
        if end is None:
            continue
        turnin, end_map, end_zone = end
        pickup.set("HardcoreMap", str(map_id))
        pickup.set("HardcoreZone", str(zone))
        pickup.set("HardcoreTurnInMap", str(end_map))
        pickup.set("HardcoreTurnInZone", str(end_zone))
        pickup.set("HardcoreRequiredLevel", str(max(1, int(q["MinLevel"]))))
        addon = addons.get(qid, {})
        previous = int(addon.get("PrevQuestID", 0))
        if previous > 0:
            pickup.set("HardcorePrevious", str(previous))
        pickup.set("HardcoreMinLevel", str(max(1, int(q["MinLevel"]), int(q["QuestLevel"]) - 2)))
        if "Quest" in stock[qid]:
            override = stock[qid]["Quest"]
            override.set("HardcoreMap", str(map_id))
            root.append(override)
        order.append(pickup)
        for attributes in objectives(q, addon):
            ET.SubElement(order, "Objective", QuestId=str(qid), QuestName=name, **attributes)
        order.append(turnin)
    root.append(order)
    ET.indent(root)
    PROFILE.parent.mkdir(parents=True, exist_ok=True)
    ET.ElementTree(root).write(PROFILE, encoding="utf-8", xml_declaration=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("client_data", type=Path)
    parser.add_argument("stormlib", type=Path)
    args = parser.parse_args()
    build(args.directory, args.client_data, args.stormlib)
