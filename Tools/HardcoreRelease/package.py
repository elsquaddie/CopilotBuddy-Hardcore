"""Create a Windows test ZIP from dotnet publish output and existing repo data."""
import argparse
from copy import deepcopy
from pathlib import Path
import xml.etree.ElementTree as ET
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parents[2]
SOURCE = "Default Profiles/Questbot leveling/Profile v3/"
CIRCLE_PROFILE = "Hardcore Profiles/Tauren-Mulgore-Barrens-1-30.xml"
STARTERS = {
    "Tauren": ("Horde/Starter Guides (1-12)_Mulgore (1-12) [Tauren Starter].xml", {747, 750, 752, 753, 755, 757, 763, 780}),
    "NightElf": ("Alliance/Starter Guides (1-11)_Night Elf Starter (1-11).xml", {456, 457, 458, 4495}),
}


def starter(data: bytes, race: str, quest_ids: set[int]) -> bytes:
    original = ET.fromstring(data)
    profile = ET.Element("HBProfile")
    for tag, text in [("Name", f"Hardcore test - {race}"), ("MinLevel", "1"), ("MaxLevel", "31"), ("ContinentID", "1")]:
        ET.SubElement(profile, tag).text = text
    for quest in original.findall("Quest"):
        if int(quest.get("Id", "0")) in quest_ids:
            profile.append(deepcopy(quest))
    order = ET.SubElement(profile, "QuestOrder")
    for step in original.findall("QuestOrder/*"):
        if step.tag in {"PickUp", "TurnIn", "Objective"} and int(step.get("QuestId", "0")) in quest_ids:
            order.append(deepcopy(step))
    for quest_id in quest_ids:
        assert {"PickUp", "TurnIn"} <= {s.tag for s in order if s.get("QuestId") == str(quest_id)}, quest_id
    assert any(s.tag == "Objective" for s in order)
    ET.indent(profile, space="  ")
    return ET.tostring(profile, encoding="utf-8", xml_declaration=True)


CIRCLE_ZONES = frozenset({"215", "17", "1638"})


def circle_pickup(pickup: ET.Element, zones=CIRCLE_ZONES) -> bool:
    endpoint_maps = {pickup.get("HardcoreMap"), pickup.get("HardcoreTurnInMap")}
    endpoint_zones = {pickup.get("HardcoreZone"), pickup.get("HardcoreTurnInZone")}
    return endpoint_maps == {"1"} and endpoint_zones.issubset(zones) and max(
        int(pickup.attrib["HardcoreRequiredLevel"]), int(pickup.attrib["HardcoreMinLevel"])
    ) < 30


def circle_quest_ids(order: ET.Element, zones=CIRCLE_ZONES) -> set[str]:
    pickups = {p.attrib["QuestId"]: p for p in order.findall("PickUp") if circle_pickup(p, zones)}
    while missing := {
        quest_id for quest_id, p in pickups.items()
        if p.get("HardcorePrevious", "0") != "0" and p.get("HardcorePrevious") not in pickups
    }:
        for quest_id in missing:
            del pickups[quest_id]
    return set(pickups)


def circle_route(catalog: bytes, zones=CIRCLE_ZONES) -> bytes:
    profile = ET.fromstring(catalog)
    order = profile.find("QuestOrder")
    pickups = circle_quest_ids(order, zones)
    for quest in profile.findall("Quest"):
        if quest.get("Id") not in pickups:
            profile.remove(quest)
    for step in list(order):
        if step.get("QuestId") not in pickups:
            order.remove(step)

    profile.find("Name").text = "Tauren Hardcore - Mulgore and Barrens (1-30)"
    profile.find("ContinentID").text = "1"
    profile.find("MaxLevel").text = "31"
    ET.indent(profile, space="  ")
    return ET.tostring(profile, encoding="utf-8", xml_declaration=True)


def package(publish: Path, output: Path, navigation: Path = ROOT / "Lib/Navigation.dll") -> None:
    if not (publish / "CopilotBuddy.exe").is_file():
        raise SystemExit("Publish CopilotBuddy for win-x86 first; CopilotBuddy.exe not found.")
    output.parent.mkdir(parents=True, exist_ok=True)
    temporary = output.with_suffix(".tmp")
    with ZipFile(temporary, "w", ZIP_DEFLATED, compresslevel=5) as dst, ZipFile(ROOT / "output.zip") as stock:
        written = set()

        def add(name: str, content: bytes) -> None:
            if name not in written:
                dst.writestr(name, content)
                written.add(name)

        catalog = "Hardcore Profiles/Mulgore-catalog.xml"
        catalog_bytes = (ROOT / catalog).read_bytes()
        add(catalog, catalog_bytes)
        add(CIRCLE_PROFILE, circle_route(catalog_bytes))
        imported = "Hardcore Profiles/Tauren-WRobot-1-30.xml"
        add(imported, (ROOT / imported).read_bytes())
        add("Navigation.dll", navigation.read_bytes())
        for file in sorted(publish.rglob("*")):
            if file.is_file() and file.suffix != ".pdb":
                add(file.relative_to(publish).as_posix(), file.read_bytes())
        for file in [ROOT / "Spells.bin", ROOT / "data.bin"]:
            add(file.name, file.read_bytes())
        for info in stock.infolist():
            name = info.filename.replace("\\", "/")
            if not info.is_dir() and name.startswith("Data/") and ".." not in name.split("/"):
                add(name, stock.read(info))
        for race, (source, ids) in STARTERS.items():
            add(f"Hardcore Profiles/{race}-starter.xml", starter(stock.read(SOURCE + source), race, ids))
        add("START-HERE.ru.md", (ROOT / "HARDCORE-WINDOWS.md").read_bytes())
    with ZipFile(temporary) as z:
        assert z.testzip() is None
    temporary.replace(output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("publish", type=Path)
    parser.add_argument("zip", type=Path)
    parser.add_argument("--navigation", type=Path, default=ROOT / "Lib/Navigation.dll")
    args = parser.parse_args()
    package(args.publish, args.zip, args.navigation)
    print(args.zip)
